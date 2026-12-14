using System.Diagnostics;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class ChildStorytellingServiceTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IChildMediaUrlSigner> _signer = new();
    private readonly StorytellingTurnGuard _turnGuard = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly ChildStorytellingService _sut;

    public ChildStorytellingServiceTests()
    {
        _signer.Setup(s => s.SignAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string?> paths, CancellationToken _) =>
            {
                var set = paths.Where(p => p != null).ToHashSet(StringComparer.Ordinal);
                return path => path != null && set.Contains(path) ? $"https://signed.test/{path.TrimStart('/')}" : path;
            });

        _sut = new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, _turnGuard, _signer.Object,
            new StorytellingConversationOptions { Enabled = true }, _packages.Object);
    }

    private static IReadOnlyList<RecognizedWord> Words(string phrase, double? confidence = 0.92) =>
        phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new RecognizedWord(w, confidence))
            .ToArray();

    private (ReadingSession Session, StoryScene Scene1, StorySegment Seg1, StoryScene Scene2, StorySegment Seg2) SeedTwoSceneStory()
    {
        var scene1 = _h.AddScene(0, "Cáo Nhỏ và Sóc Đuôi Xù đi tìm bác Cú Mèo. Chiếc đèn đom đóm bỗng tắt sáng.");
        var seg1 = _h.AddSegment(scene1, 0, scene1.SceneText);
        var scene2 = _h.AddScene(1, "Bác Cú Mèo mở hộp pha lê bí mật dưới gốc cây cổ thụ. Rừng đêm lại bừng sáng.");
        var seg2 = _h.AddSegment(scene2, 0, scene2.SceneText);

        var vocabHeard = new StoryVocabulary
        {
            Id = 501,
            StoryVersionId = ReadingHarness.Version,
            Term = "đom đóm",
            Definition = "Loài côn trùng nhỏ biết phát sáng vào ban đêm."
        };
        var vocabFuture = new StoryVocabulary
        {
            Id = 502,
            StoryVersionId = ReadingHarness.Version,
            Term = "pha lê",
            Definition = "Vật trong suốt lấp lánh như thủy tinh."
        };
        _h.Vocabulary.AddRange([vocabHeard, vocabFuture]);
        _h.Assets.Add(new MediaAsset
        {
            Id = 901,
            StoryVersionId = ReadingHarness.Version,
            StoryVocabularyId = 501,
            Type = MediaType.VocabularyAudio,
            Status = MediaStatus.Ready,
            IsCurrent = true,
            Url = "vocab/dom-dom.wav"
        });

        var session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child,
            VoiceAnswersEnabled = true,
            VoiceConsentAt = DateTime.UtcNow
        });
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id,
            EventType = TelemetryEventType.TtsCompleted,
            EventPayload = """{"page":1,"segmentOrder":0,"playedFullSegment":true}"""
        });
        // Hội thoại chỉ chạy khi truyện có gói đã được người duyệt; mặc định gói mẫu revision 1 cho cả hai cảnh.
        var defaultItems = new[] { (scene1, seg1), (scene2, seg2) }
            .SelectMany(pair => StorytellingAudioCatalog.BuildPartsForScene(pair.Item1, [pair.Item2], false)
                .Select(spec => new StorytellingPackageItemState(
                    $"s{pair.Item1.SceneIndex}-{spec.PartKey[3..]}", pair.Item1.Id, pair.Item1.SceneIndex, pair.Item2.Id,
                    spec.PartKey, spec.Kind, spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs,
                    "source-hash", "Ready", $"storytelling/{spec.PartKey}.wav", "audio/wav", null)))
            .ToList();
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, defaultItems));
        return (session, scene1, seg1, scene2, seg2);
    }

    [Fact]
    public async Task ST_TC_10_Repeat_ReturnsReplaySegmentAtStart()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-repeat-1",
            TurnId = "turn-repeat-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Repeat,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 8400
        });

        Assert.Equal(StorytellingActions.ReplaySegment, result.Action);
        Assert.Equal(StorytellingIntents.Repeat, result.ResolvedIntent);
        Assert.False(result.IsFallback);
        Assert.Equal(new StorytellingResumePointDto(scene1.Id, seg1.Id, 0), result.Resume);
    }

    [Theory]
    [InlineData(StorytellingIntents.Pause, 8400, 8400)]
    [InlineData(StorytellingIntents.SlowDown, 8400, 8400)]
    [InlineData(StorytellingIntents.Recap, 8400, 8400)]
    [InlineData(StorytellingIntents.Pause, -50, 0)]
    public async Task ST_TC_15_NonReplayTurns_ResumeAtTheSamePlaybackPoint(string intent, int playbackMs, int expectedMs)
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = $"evt-resume-{intent}-{playbackMs}",
            TurnId = $"turn-resume-{intent}-{playbackMs}",
            Initiator = StorytellingInitiators.Child,
            Intent = intent,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = playbackMs
        });

        Assert.Equal(new StorytellingResumePointDto(scene1.Id, seg1.Id, expectedMs), result.Resume);
    }

    [Fact]
    public async Task ST_TC_11_SlowDownAndSpeedUp_ClampPlaybackRate()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var slow = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-slow-1",
            TurnId = "turn-slow-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.SlowDown,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 3000,
            CurrentPlaybackRate = 0.85
        });

        var fast = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-fast-1",
            TurnId = "turn-fast-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.SpeedUp,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 3000,
            CurrentPlaybackRate = 1.15
        });

        Assert.Equal(StorytellingActions.SetPlaybackRate, slow.Action);
        Assert.Equal(0.80, slow.PlaybackRate);
        Assert.Equal(StorytellingActions.SetPlaybackRate, fast.Action);
        Assert.Equal(1.20, fast.PlaybackRate);
    }

    [Fact]
    public async Task ST_TC_12_WordMeaning_Recap_And_Explain_AreGroundedInHeardContextWithSignedAudio()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var wordMeaning = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-vocab-1",
            TurnId = "turn-vocab-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.WordMeaning,
            TargetText = "đom đóm",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 5200
        });

        var recap = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-recap-1",
            TurnId = "turn-recap-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Recap,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 5200
        });

        Assert.Equal(StorytellingActions.PlayApprovedResponse, wordMeaning.Action);
        Assert.Contains("đom đóm", wordMeaning.ResponseText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://signed.test/vocab/dom-dom.wav", wordMeaning.ResponseAudioUrl);
        Assert.False(wordMeaning.IsFallback);

        // Tóm tắt chỉ phát mục đã duyệt trong gói của cảnh bé đã nghe hết, kèm audio đã ký.
        Assert.Equal(StorytellingActions.PlayApprovedResponse, recap.Action);
        Assert.False(recap.IsFallback);
        Assert.True(recap.IsApprovedResponse);
        Assert.Equal("s0-recap", recap.ApprovedItemId);
        Assert.Equal("https://signed.test/storytelling/st:recap.wav", recap.ResponseAudioUrl);
    }

    private void ApprovePackage(ReadingSession session, StoryScene scene, StorySegment segment,
        params StorytellingPackageItemState[] extra)
    {
        var items = StorytellingAudioCatalog.BuildPartsForScene(scene, [segment], false)
            .Select(spec => new StorytellingPackageItemState(
                spec.PartKey, scene.Id, scene.SceneIndex, segment.Id, spec.PartKey, spec.Kind,
                spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs, "source-hash",
                "Ready", $"storytelling/{spec.PartKey}.wav", "audio/wav", null))
            .Concat(extra)
            .ToList();
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, items));
    }

    private static StorytellingPackageItemState BankItem(StoryScene scene, string partKey, string intent, string text, params string[] phrases) =>
        new($"s{scene.SceneIndex}-{partKey[3..]}", scene.Id, scene.SceneIndex, null, partKey, "Response", intent, null, text,
            null, null, "source-hash", "Ready", $"storytelling/{partKey}.wav", "audio/wav", null, phrases, "ai");

    private Task<StorytellingInteractResponseDto> AskByVoiceAsync(ReadingSession session, StoryScene scene,
        StorySegment segment, string phrase, string turn, ChildStorytellingService? service = null, long? startedAt = null, double? heardRatio = null)
    {
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words(phrase, 0.92));
        return (service ?? _sut).InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt-{turn}",
            TurnId = turn,
            Initiator = StorytellingInitiators.Child,
            PackageRevision = 1,
            SceneId = scene.Id,
            SegmentId = segment.Id,
            PlaybackTimeMs = 5200,
            Audio = [1, 2, 3, 4],
            HeardTextRatio = heardRatio,
            StartedAtTimestamp = startedAt
        });
    }

    [Theory]
    [InlineData("matches", true, 0, "keyword")]
    [InlineData("selected", true, 1, "ai")]
    [InlineData("vocabulary", true, 1, "ai")]
    [InlineData("no-consent", false, 0, "keyword")]
    [InlineData("revoked-before-dispatch", false, 0, "keyword")]
    [InlineData("revoked-before-playback", false, 1, "ai_none")]
    [InlineData("self-disclosure", false, 0, "keyword")]
    [InlineData("expired", false, 0, "keyword")]
    [InlineData("capped", false, 0, "ai_capped")]
    [InlineData("unknown", false, 1, "ai_none")]
    [InlineData("wrong-kind", false, 1, "ai_none")]
    [InlineData("provider-error", false, 1, "ai_error")]
    [InlineData("consent-error", false, 0, "ai_error")]
    [InlineData("consent-error-after-call", false, 1, "ai_error")]
    [InlineData("self-to", false, 0, "keyword")]
    [InlineData("self-chau", false, 0, "keyword")]
    [InlineData("self-be", false, 0, "keyword")]
    [InlineData("self-name-is", false, 0, "keyword")]
    [InlineData("self-address", false, 0, "keyword")]
    [InlineData("story-question", true, 1, "ai")]
    public async Task AiIntent_OnlyPlaysApprovedHeardCandidates(string scenario, bool approved, int calls, string source)
    {
        var (session, scene, segment, future, _) = SeedTwoSceneStory();
        _h.Children[0].Nickname = "Bé Nắng";
        ApprovePackage(session, scene, segment,
            BankItem(scene, "st:qa1", StorytellingIntents.Explain, "Cáo Nhỏ đi tìm bác Cú Mèo.", "Cáo Nhỏ đi tìm ai?", "Bé Nắng"),
            BankItem(future, "st:qa2", StorytellingIntents.Explain, "Nhân vật chưa nghe.", "Ai giữ chìa khóa?"));
        var classifier = new Mock<IStorytellingIntentClassifier>();
        var limiter = new Mock<IStorytellingAiDispatchLimiter>();
        var consent = new Mock<IStorytellingAiConsent>();
        classifier.Setup(x => x.CanDispatch(It.IsAny<IntentClassificationRequest>())).Returns(true);
        classifier.Setup(x => x.ClassifyAsync(It.IsAny<IntentClassificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IntentClassificationRequest request, CancellationToken _) =>
            {
                Assert.Contains("[TÊN_BÉ]", request.Utterance);
                Assert.DoesNotContain("BE NANG", request.Utterance);
                Assert.DoesNotContain(request.Candidates, x => x.Labels.Contains("Ai giữ chìa khóa?"));
                Assert.DoesNotContain(request.Candidates, x => x.Labels.Contains("pha lê"));
                var id = Assert.Single(request.Candidates, x => x.Kind == "qa").Id;
                Assert.Contains("[TÊN_BÉ]", request.Candidates.Single(x => x.Id == id).Labels);
                return scenario switch
                {
                    "unknown" => new IntentClassification("EXPLAIN", "c999"),
                    "wrong-kind" => new IntentClassification("RECAP", id),
                    "vocabulary" => new IntentClassification("WORD_MEANING",
                        Assert.Single(request.Candidates, x => x.Kind == "vocab").Id),
                    "provider-error" => null,
                    _ => new IntentClassification("EXPLAIN", id)
                };
            });
        limiter.Setup(x => x.TryReserveAsync(session.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(scenario == "capped" ? StorytellingAiReservation.Capped : StorytellingAiReservation.Reserved);
        var consentChecks = 0;
        consent.Setup(x => x.IsGrantedAsync(ReadingHarness.Child, 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++consentChecks > (scenario switch
            {
                "consent-error" => 0,
                "consent-error-after-call" => 2,
                _ => int.MaxValue
            }) ? throw new InvalidOperationException("consent store unavailable") : consentChecks <= (scenario switch
            {
                "no-consent" => 0,
                "revoked-before-dispatch" => 1,
                "revoked-before-playback" => 2,
                _ => int.MaxValue
            }));
        var service = new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, _turnGuard,
            _signer.Object, new StorytellingConversationOptions { Enabled = true }, _packages.Object,
            classifier.Object, limiter.Object, consent.Object, new MediaGenerationOptions { EnableAiIntentFallback = true });
        var phrase = scenario switch
        {
            "matches" => "cáo nhỏ đi tìm ai vậy",
            "self-disclosure" => "con tên là An nhà con ở đường Lê Lợi",
            "self-to" => "tớ tên là Bin",
            "self-chau" => "cháu tên là Bin",
            "self-be" => "bé tên là Bin nè",
            "self-name-is" => "con là Bin đây",
            "self-address" => "nhà ở số 12 Lê Lợi",
            "story-question" => "BE NANG hỏi cáo con sống ở đâu",
            _ => "BE NANG thắc mắc lý do mất ánh sáng"
        };
        long? startedAt = scenario == "expired" ? Stopwatch.GetTimestamp() - 5 * Stopwatch.Frequency : null;

        var result = await AskByVoiceAsync(session, scene, segment, phrase, "turn-ai", service, startedAt);

        Assert.Equal(!approved, result.IsFallback);
        if (scenario == "vocabulary") Assert.Equal("https://signed.test/vocab/dom-dom.wav", result.ResponseAudioUrl);
        else if (approved) Assert.Equal("https://signed.test/storytelling/st:qa1.wav", result.ResponseAudioUrl);
        // Bé nói tên, địa chỉ: nhắc bé giữ chuyện riêng, vẫn không gửi AI.
        else if (scenario.StartsWith("self-", StringComparison.Ordinal)) Assert.Equal("private", result.ReplyKey);
        else Assert.Equal("https://signed.test/storytelling/st:fallback-no-answer.wav", result.ResponseAudioUrl);
        classifier.Verify(x => x.ClassifyAsync(It.IsAny<IntentClassificationRequest>(), It.IsAny<CancellationToken>()),
            Times.Exactly(calls));
        Assert.Contains($"\"intentSource\":\"{source}\"", _h.Telemetry.Last().EventPayload);
        Assert.DoesNotContain(phrase, _h.Telemetry.Last().EventPayload);
    }

    private sealed class InMemoryAiLimiter : IStorytellingAiDispatchLimiter
    {
        public readonly HashSet<string> Reserved = [];
        public Task<StorytellingAiReservation> TryReserveAsync(int readingSessionId, string normalizedTurnId, CancellationToken ct) =>
            Task.FromResult(Reserved.Add($"{readingSessionId}:{normalizedTurnId}")
                ? StorytellingAiReservation.Reserved : StorytellingAiReservation.Duplicate);
        public Task ReleaseAsync(int readingSessionId, string normalizedTurnId, CancellationToken ct)
        {
            Reserved.Remove($"{readingSessionId}:{normalizedTurnId}");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AiIntent_TurnFailedAfterReservation_RetryOfSameTurnCanUseAiAgain()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        ApprovePackage(session, scene, segment,
            BankItem(scene, "st:qa1", StorytellingIntents.Explain, "Cáo Nhỏ đi tìm bác Cú Mèo.", "Cáo Nhỏ đi tìm ai?"));
        var classifier = new Mock<IStorytellingIntentClassifier>();
        var consent = new Mock<IStorytellingAiConsent>();
        var limiter = new InMemoryAiLimiter();
        var attempts = 0;
        classifier.Setup(x => x.CanDispatch(It.IsAny<IntentClassificationRequest>())).Returns(true);
        classifier.Setup(x => x.ClassifyAsync(It.IsAny<IntentClassificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IntentClassificationRequest request, CancellationToken _) =>
            {
                // Lần đầu: lượt hỏng sau khi đã giữ chỗ gọi AI (phiên bị kiểm lại thất bại ở bước sau).
                if (++attempts == 1) session.ForceExitRequestedAt = DateTime.UtcNow;
                return new IntentClassification(StorytellingIntents.Explain,
                    Assert.Single(request.Candidates, x => x.Kind == "qa").Id);
            });
        consent.Setup(x => x.IsGrantedAsync(ReadingHarness.Child, 7, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var service = new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, _turnGuard,
            _signer.Object, new StorytellingConversationOptions { Enabled = true }, _packages.Object,
            classifier.Object, limiter, consent.Object, new MediaGenerationOptions { EnableAiIntentFallback = true });

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            AskByVoiceAsync(session, scene, segment, "câu hỏi không khớp từ khóa", "turn-ai-retry", service));
        Assert.Empty(limiter.Reserved);

        session.ForceExitRequestedAt = null;
        var retry = await AskByVoiceAsync(session, scene, segment, "câu hỏi không khớp từ khóa", "turn-ai-retry", service);

        Assert.False(retry.IsFallback);
        Assert.Equal("s0-qa1", retry.ApprovedItemId);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AiIntent_AfterTypicalSttLatency_StillCompletesWithinTurnBudget()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        ApprovePackage(session, scene, segment,
            BankItem(scene, "st:qa1", StorytellingIntents.Explain, "Cáo Nhỏ đi tìm bác Cú Mèo.", "Cáo Nhỏ đi tìm ai?"));
        var classifier = new Mock<IStorytellingIntentClassifier>();
        var limiter = new Mock<IStorytellingAiDispatchLimiter>();
        var consent = new Mock<IStorytellingAiConsent>();
        classifier.Setup(x => x.CanDispatch(It.IsAny<IntentClassificationRequest>())).Returns(true);
        classifier.Setup(x => x.ClassifyAsync(It.IsAny<IntentClassificationRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (IntentClassificationRequest request, CancellationToken ct) =>
            {
                await Task.Delay(250, ct);
                var id = Assert.Single(request.Candidates, x => x.Kind == "qa").Id;
                return new IntentClassification(StorytellingIntents.Explain, id);
            });
        limiter.Setup(x => x.TryReserveAsync(session.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StorytellingAiReservation.Reserved);
        consent.Setup(x => x.IsGrantedAsync(ReadingHarness.Child, 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var service = new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, _turnGuard,
            _signer.Object, new StorytellingConversationOptions { Enabled = true }, _packages.Object,
            classifier.Object, limiter.Object, consent.Object, new MediaGenerationOptions { EnableAiIntentFallback = true });
        var startedAt = Stopwatch.GetTimestamp() - (long)(1.75 * Stopwatch.Frequency);

        var result = await AskByVoiceAsync(session, scene, segment, "câu hỏi không khớp từ khóa", "turn-ai-stt", service, startedAt);

        Assert.False(result.IsFallback);
        Assert.Equal("s0-qa1", result.ApprovedItemId);
        Assert.Contains("\"intentSource\":\"ai\"", _h.Telemetry.Last().EventPayload);
    }

    [Fact]
    public async Task Recap_PlaysApprovedSceneRecap()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        ApprovePackage(session, scene1, seg1);

        var recap = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-approved-recap",
            TurnId = "turn-approved-recap",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Recap,
            PackageRevision = 1,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 5200
        });

        Assert.Equal(StorytellingActions.PlayApprovedResponse, recap.Action);
        Assert.True(recap.IsApprovedResponse);
        Assert.Equal(StorytellingAudioCatalog.Recap, recap.ApprovedItemId);
        Assert.Equal("https://signed.test/storytelling/st:recap.wav", recap.ResponseAudioUrl);
    }

    [Fact]
    public async Task VoiceRecap_WhatDoesThisPartTell_PlaysApprovedSceneRecap()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        ApprovePackage(session, scene, segment);
        var result = await AskByVoiceAsync(session, scene, segment, "Đoạn này kể những gì?", "turn-voice-recap");

        Assert.Equal(StorytellingIntents.SectionContent, result.ResolvedIntent);
        Assert.Equal(StorytellingActions.PlayApprovedResponse, result.Action);
        Assert.Equal(StorytellingAudioCatalog.Recap, result.ApprovedItemId);
        Assert.Contains("\"intentSource\":\"keyword\"", _h.Telemetry.Last().EventPayload);
    }

    [Fact]
    public async Task ContentQuestion_MatchesApprovedBankItemAndPlaysItsAudio()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        ApprovePackage(session, scene1, seg1,
            BankItem(scene1, "st:qa1", StorytellingIntents.Explain, "Cáo Nhỏ đi tìm bác Cú Mèo.", "Cáo Nhỏ đi tìm ai?"));

        var result = await AskByVoiceAsync(session, scene1, seg1, "cáo nhỏ đi tìm ai vậy", "turn-bank-qa");

        Assert.Equal(StorytellingActions.PlayApprovedResponse, result.Action);
        Assert.True(result.IsApprovedResponse);
        Assert.Equal("s0-qa1", result.ApprovedItemId);
        Assert.Equal("Cáo Nhỏ đi tìm bác Cú Mèo.", result.ResponseText);
        Assert.Equal("https://signed.test/storytelling/st:qa1.wav", result.ResponseAudioUrl);
    }

    [Fact]
    public async Task CharacterQuestion_UsesApprovedCharacterItem()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        ApprovePackage(session, scene1, seg1,
            BankItem(scene1, "st:char1", StorytellingIntents.CharacterInfo, "Cáo Nhỏ là bạn nhỏ trong rừng.", "Cáo Nhỏ"));

        var result = await AskByVoiceAsync(session, scene1, seg1, "cáo nhỏ là ai", "turn-bank-char");

        Assert.Equal(StorytellingIntents.CharacterInfo, result.ResolvedIntent);
        Assert.Equal("s0-char1", result.ApprovedItemId);
        Assert.True(result.IsApprovedResponse);
    }

    [Fact]
    public async Task SkippedSceneQuestion_IsNotAnsweredFromThatScenesBank()
    {
        var (session, scene1, seg1, scene2, seg2) = SeedTwoSceneStory();
        // Bé chưa nghe hết cảnh 1 mà lật sang trang 2.
        _h.Telemetry[0].EventPayload = """{"page":1,"segmentOrder":0,"playedFullSegment":false}""";
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id,
            EventType = TelemetryEventType.PageViewed,
            EventPayload = """{"page":2}"""
        });
        ApprovePackage(session, scene1, seg1,
            BankItem(scene1, "st:qa1", StorytellingIntents.Explain, "Cáo Nhỏ đi tìm bác Cú Mèo.", "Cáo Nhỏ đi tìm ai?"));

        var result = await AskByVoiceAsync(session, scene2, seg2, "cáo nhỏ đi tìm ai vậy", "turn-skipped-scene");

        Assert.True(result.IsFallback);
        Assert.NotEqual("s0-qa1", result.ApprovedItemId);
    }

    [Fact]
    public async Task UnmatchedContentQuestion_NeverReturnsUnapprovedStoryExcerpt()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-unmatched",
            TurnId = "turn-unmatched",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Explain,
            TargetText = "đèn tắt sáng",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 5200
        });

        Assert.True(result.IsFallback);
        Assert.DoesNotContain("Chiếc đèn đom đóm bỗng tắt sáng", result.ResponseText ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Vì sao tàu vũ trụ bay lên mặt trăng")]
    [InlineData("Câu chuyện này muốn dạy con điều gì?")]
    public async Task ST_TC_13_OutOfScopeVoiceQuestion_ReturnsSafeFallbackAndWritesNoLearningAttempt(string question)
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words(question, 0.94));

        var result = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-oos-1",
            TurnId = "turn-oos-1",
            Initiator = StorytellingInitiators.Child,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 4000,
            Audio = [1, 2, 3, 4]
        });

        Assert.Equal(StorytellingActions.Fallback, result.Action);
        Assert.True(result.IsFallback);
        Assert.Equal("s0-fallback-no-answer", result.ApprovedItemId);
        Assert.Equal(StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackNoAnswer), result.ResponseText);
        Assert.Equal("https://signed.test/storytelling/st:fallback-no-answer.wav", result.ResponseAudioUrl);
        Assert.Empty(_h.ListeningAttempts);
    }

    [Fact]
    public async Task ST_TC_14_FutureSceneVocabularyOrSpoilerQuestion_DoesNotLeakFutureContent()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var futureVocab = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-future-vocab",
            TurnId = "turn-future-vocab",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.WordMeaning,
            TargetText = "pha lê",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 4000
        });

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Chuyện gì sẽ xảy ra ở cảnh sau vậy", 0.91));

        var spoilerVoice = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-future-voice",
            TurnId = "turn-future-voice",
            Initiator = StorytellingInitiators.Child,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 4500,
            Audio = [1, 2, 3, 4]
        });

        Assert.Equal(StorytellingActions.Fallback, futureVocab.Action);
        Assert.True(futureVocab.IsFallback);
        Assert.DoesNotContain("thủy tinh", futureVocab.ResponseText ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(StorytellingActions.Fallback, spoilerVoice.Action);
        Assert.Equal(StorytellingIntents.FutureSpoiler, spoilerVoice.ResolvedIntent);
        Assert.Equal("s0-fallback-future", spoilerVoice.ApprovedItemId);
        Assert.Equal(StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackFuture), spoilerVoice.ResponseText);
        Assert.Equal("https://signed.test/storytelling/st:fallback-future.wav", spoilerVoice.ResponseAudioUrl);
        Assert.DoesNotContain("hộp pha lê", spoilerVoice.ResponseText ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ST_TC_16_RevokedSession_RejectsBeforeCallingSpeechRecognizer()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        session.ForceExitRequestedAt = DateTime.UtcNow;

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.InteractVoiceAsync(
            ReadingHarness.Child,
            session.Id,
            new StorytellingVoiceInteractRequest
            {
                PackageRevision = 1,
                ClientEventId = "evt-revoked-1",
                TurnId = "turn-revoked-1",
                Initiator = StorytellingInitiators.Child,
                SceneId = scene1.Id,
                SegmentId = seg1.Id,
                PlaybackTimeMs = 1200,
                Audio = [1, 2, 3]
            }));

        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ST_TC_18_LowConfidenceNullConfidenceOrAsrUnavailable_ReturnsFallback()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        _recognizer.SetupSequence(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("kể lại đi", 0.42))
            .ReturnsAsync(Words("kể lại đi", null))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());

        var lowConf = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-asr-1", TurnId = "turn-asr-1", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
        });
        var nullConf = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-asr-2", TurnId = "turn-asr-2", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
        });
        var failed = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-asr-3", TurnId = "turn-asr-3", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
        });

        Assert.All([lowConf, nullConf, failed], res =>
        {
            Assert.Equal(StorytellingActions.Fallback, res.Action);
            Assert.Equal(StorytellingIntents.Unknown, res.ResolvedIntent);
            Assert.True(res.IsFallback);
        });
        Assert.All([lowConf, failed], res =>
        {
            Assert.Equal("s0-fallback", res.ApprovedItemId);
            Assert.Equal("https://signed.test/storytelling/st:fallback.wav", res.ResponseAudioUrl);
        });
        // Nghe hai lần liền vẫn chưa rõ: gợi ý bé nói câu mẫu.
        Assert.Equal("not-heard-again", nullConf.ReplyKey);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task ST_TC_29_SilenceAfterAnInvite_ContinuesWithoutAReply(int audioBytes)
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var invite = SetupApprovedInvite(session, scene1, seg1);

        var invited = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1, Initiator = StorytellingInitiators.Storyteller, CueId = invite.CueId,
            ClientEventId = "evt-silent-1", TurnId = "turn-silent-1", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = new byte[audioBytes]
        });
        var asked = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-silent-2", TurnId = "turn-silent-2", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1]
        });

        Assert.Equal(StorytellingActions.Continue, invited.Action);
        Assert.Null(invited.ResponseText);
        Assert.Null(invited.ResponseAudioUrl);
        // Bé tự bấm hỏi thì vẫn được báo là chưa nghe rõ.
        Assert.Equal(StorytellingActions.Fallback, asked.Action);
    }

    [Fact]
    public async Task ST_TC_19_And_ST_TC_33_DuplicateClientEventAndResolvedTurn_AreGuarded()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Kể chậm lại đi", 0.90));

        var first = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-dup-1",
            TurnId = "turn-single-1",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 2000,
            Audio = [1, 2, 3]
        });

        var duplicateEvent = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-dup-1",
            TurnId = "turn-single-1",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 2000,
            Audio = [1, 2, 3]
        });

        var lateTurnResult = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-late-2",
            TurnId = "turn-single-1",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 2100,
            Audio = [1, 2, 3]
        });

        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.False(first.Duplicate);
        Assert.Equal(StorytellingActions.SetPlaybackRate, first.Action);

        Assert.True(duplicateEvent.Duplicate);
        Assert.Equal(first.Action, duplicateEvent.Action);

        Assert.True(lateTurnResult.Duplicate);
        Assert.Equal(StorytellingActions.Continue, lateTurnResult.Action);
    }

    [Fact]
    public async Task ST_TC_28_And_ST_TC_38_DistinctProactiveUtterances_ProduceDistinctApprovedResponses()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        var items = StorytellingAudioCatalog.BuildPartsForScene(scene1, [seg1], false)
            .Select(spec => new StorytellingPackageItemState(
                spec.PartKey, scene1.Id, scene1.SceneIndex, seg1.Id, spec.PartKey, spec.Kind,
                spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs, "source-hash",
                "Ready", $"storytelling/{spec.PartKey}.wav", "audio/wav", null))
            .ToList();
        var invite = Assert.Single(items, item => item.PartKey == StorytellingAudioCatalog.Invite);
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 3, true, null, null, items));
        await Assert.ThrowsAsync<ConflictException>(() => _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-stale-cue",
                TurnId = "turn-stale-cue",
                Initiator = StorytellingInitiators.Storyteller,
                CueId = invite.CueId,
                PackageRevision = 2,
                SceneId = scene1.Id,
                SegmentId = seg1.Id,
                Audio = [1, 2]
            }));
        _recognizer.VerifyNoOtherCalls();
        _recognizer.SetupSequence(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Con hơi sợ", 0.90))
            .ReturnsAsync(Words("Mở đi", 0.93));

        var afraid = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-afraid",
            TurnId = "turn-afraid",
            Initiator = StorytellingInitiators.Storyteller,
            CueId = invite.CueId,
            PackageRevision = 3,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            Audio = [1, 2]
        });

        var agree = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-agree",
            TurnId = "turn-agree",
            Initiator = StorytellingInitiators.Storyteller,
            CueId = invite.CueId,
            PackageRevision = 3,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            Audio = [1, 2]
        });

        Assert.Equal(StorytellingIntents.Afraid, afraid.ResolvedIntent);
        Assert.Equal(StorytellingIntents.Agree, agree.ResolvedIntent);
        Assert.NotEqual(afraid.ResponseText, agree.ResponseText);
        Assert.All([afraid, agree], r =>
        {
            Assert.Equal(StorytellingActions.PlayApprovedResponse, r.Action);
            Assert.True(r.IsApprovedResponse);
            Assert.NotNull(r.ResponseAudioUrl);
        });
    }

    [Fact]
    public async Task RevokedVoicePermissionBlocksSpeechRecognition()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        _h.Policies[0].VoiceAnswersEnabled = false;

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.InteractVoiceAsync(
            ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
            {
                PackageRevision = 1,
                ClientEventId = "evt-no-consent",
                TurnId = "turn-no-consent",
                SceneId = scene.Id,
                SegmentId = segment.Id,
                Audio = [1, 2]
            }));

        _recognizer.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SeekingToEndDoesNotUnlockRecap()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        _h.Telemetry[0].EventPayload = """{"page":1,"segmentOrder":0,"playedFullSegment":false}""";

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-seek",
            TurnId = "turn-seek",
            Intent = StorytellingIntents.Recap,
            SceneId = scene.Id,
            SegmentId = segment.Id,
            PlaybackTimeMs = 5200
        });

        Assert.True(result.IsFallback);
        Assert.DoesNotContain("đom đóm", result.ResponseText);
    }

    [Fact]
    public async Task ApprovedFallbackAudio_ShowsTheSameApprovedTextTheChildHears()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        _h.Telemetry[0].EventPayload = """{"page":1,"segmentOrder":0,"playedFullSegment":false}""";
        var items = StorytellingAudioCatalog.BuildPartsForScene(scene, [segment], false)
            .Select(spec => new StorytellingPackageItemState(
                spec.PartKey, scene.Id, scene.SceneIndex, segment.Id, spec.PartKey, spec.Kind,
                spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs, "source-hash",
                "Ready", $"storytelling/{spec.PartKey}.wav", "audio/wav", null))
            .ToList();
        var fallbackItem = Assert.Single(items, item => item.PartKey == StorytellingAudioCatalog.FallbackNoAnswer);
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, items));

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-fallback-text",
            TurnId = "turn-fallback-text",
            PackageRevision = 1,
            Intent = StorytellingIntents.Recap,
            SceneId = scene.Id,
            SegmentId = segment.Id,
            PlaybackTimeMs = 5200
        });

        Assert.True(result.IsFallback);
        Assert.True(result.IsApprovedResponse);
        Assert.Equal(fallbackItem.ItemId, result.ApprovedItemId);
        Assert.NotNull(result.ResponseAudioUrl);
        Assert.Equal(fallbackItem.Text, result.ResponseText);
    }

    [Fact]
    public async Task LegacyPackage_ShowsContextualFallbackTextWithoutPlayingTheUnclearSpeechClip()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        var legacyFallback = BankItem(scene, StorytellingAudioCatalog.Fallback, StorytellingIntents.Unknown, "Mình chưa nghe rõ ý em.");
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, [legacyFallback]));

        var result = await AskByVoiceAsync(session, scene, segment, "Vì sao tàu vũ trụ bay lên mặt trăng?", "turn-legacy-fallback");

        Assert.True(result.IsFallback);
        Assert.Equal(StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackNoAnswer), result.ResponseText);
        Assert.Null(result.ResponseAudioUrl);
        Assert.Null(result.ApprovedItemId);
    }

    [Fact]
    public async Task ST_TC_19_RetryOfSucceededEvent_ReplaysEvenAfterPackageRevisionChanged()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        var request = new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-retry-1",
            TurnId = "turn-retry-1",
            Intent = StorytellingIntents.SlowDown,
            SceneId = scene.Id,
            SegmentId = segment.Id,
            PlaybackTimeMs = 2000
        };
        var first = await _sut.InteractAsync(ReadingHarness.Child, session.Id, request);

        // Phản hồi lượt đầu bị mất trên đường về; trong lúc đó người tạo xác nhận gói hội thoại mới.
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 2, true, null, null, []));
        var retry = await _sut.InteractAsync(ReadingHarness.Child, session.Id, request);

        Assert.False(first.Duplicate);
        Assert.True(retry.Duplicate);
        Assert.Equal(first.TurnId, retry.TurnId);
        Assert.Equal(first.Action, retry.Action);
    }

    [Fact]
    public async Task ST_TC_41_PackageRevisionChangedDuringSession_IsRejectedInsteadOfMixingAudio()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        var items = StorytellingAudioCatalog.BuildPartsForScene(scene, [segment], false)
            .Select(spec => new StorytellingPackageItemState(
                spec.PartKey, scene.Id, scene.SceneIndex, segment.Id, spec.PartKey, spec.Kind,
                spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs, "source-hash",
                "Ready", $"storytelling/{spec.PartKey}.wav", "audio/wav", null))
            .ToList();
        // Trẻ mở truyện khi gói ở revision 1; người tạo truyện sửa và xác nhận lại thành revision 2 giữa phiên.
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 2, true, null, null, items));

        foreach (var revision in new int?[] { 1, null })
        {
            var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.InteractAsync(ReadingHarness.Child, session.Id,
                new StorytellingInteractRequestDto
                {
                    ClientEventId = $"evt-old-{revision}",
                    TurnId = $"turn-old-{revision}",
                    PackageRevision = revision,
                    Intent = StorytellingIntents.Afraid,
                    SceneId = scene.Id,
                    SegmentId = segment.Id,
                    PlaybackTimeMs = 5200
                }));
            Assert.Equal("STALE_STORYTELLING_PACKAGE", error.Message);
        }
    }

    [Theory]
    [InlineData("vì sao rùa chạy nhanh hơn thỏ", StorytellingIntents.Explain)]
    [InlineData("con muốn hỏi vì sao bạn thỏ khóc", StorytellingIntents.Explain)]
    [InlineData("vì sao bạn thỏ không muốn về nhà", StorytellingIntents.Explain)]
    [InlineData("tại sao bút chì lại đáng sợ", StorytellingIntents.Explain)]
    [InlineData("em muốn biết bạn tẩy là ai", StorytellingIntents.CharacterInfo)]
    [InlineData("sao cô chủ nhỏ lại bỏ qua bạn tẩy", StorytellingIntents.Explain)]
    [InlineData("ai đã đồng ý giúp bút chì", StorytellingIntents.Unknown)]
    [InlineData("bút chì có không đồng ý với bạn tẩy không", StorytellingIntents.Unknown)]
    [InlineData("vì sao bạn ấy phải chậm lại", StorytellingIntents.Explain)]
    public void StoryQuestionsContainingCommandWords_StayQuestions(string phrase, string expectedIntent)
    {
        var (intent, target) = StorytellingIntentResolver.ResolveFromSpeech(Words(phrase), []);

        Assert.Equal(expectedIntent, intent);
        Assert.False(string.IsNullOrWhiteSpace(target));
    }

    [Theory]
    [InlineData("kể nhanh hơn đi", StorytellingIntents.SpeedUp)]
    [InlineData("cô ơi kể chậm lại được không ạ", StorytellingIntents.SlowDown)]
    [InlineData("kể tiếp đi xem chuyện gì nào", StorytellingIntents.Resume)]
    [InlineData("con muốn nghe lại đoạn bút chì làm gì", StorytellingIntents.Repeat)]
    [InlineData("con không muốn nghe nữa", StorytellingIntents.Stop)]
    [InlineData("con sợ quá sao con sói dữ vậy", StorytellingIntents.Afraid)]
    [InlineData("con đoán là bạn ấy buồn", StorytellingIntents.Participate)]
    [InlineData("có ạ con muốn", StorytellingIntents.Agree)]
    [InlineData("không đâu", StorytellingIntents.Decline)]
    public void RealCommands_StillWinOverQuestionWords(string phrase, string expectedIntent)
    {
        Assert.Equal(expectedIntent, StorytellingIntentResolver.ResolveFromSpeech(Words(phrase), []).Intent);
    }

    /// <summary>Đoạn đang nghe dở: mở đúng các câu trọn vẹn bé đã nghe, không mở phần còn lại.</summary>
    [Theory]
    [InlineData(1.0, false)]
    [InlineData(0.3, true)]
    [InlineData(null, true)]
    public async Task WordJustHeardInUnfinishedSegment_IsExplained(double? heardRatio, bool fallback)
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        _h.Telemetry.Clear();

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1, ClientEventId = "evt-partial", TurnId = "turn-partial",
            Intent = StorytellingIntents.WordMeaning, TargetText = "đom đóm",
            SceneId = scene.Id, SegmentId = segment.Id, PlaybackTimeMs = 4000, HeardTextRatio = heardRatio
        });

        Assert.Equal(fallback, result.IsFallback);
    }

    [Theory]
    [InlineData(0.6, "s0-qa1")]
    [InlineData(0.1, null)]
    public async Task ApprovedAnswerCoveredByHeardSentences_IsUsableBeforeSceneEnds(double heardRatio, string? itemId)
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        _h.Telemetry.Clear();
        ApprovePackage(session, scene, segment,
            BankItem(scene, "st:qa1", StorytellingIntents.Explain, "Cáo Nhỏ đi tìm bác Cú Mèo.", "Cáo Nhỏ đi tìm ai?"),
            BankItem(scene, "st:qa2", StorytellingIntents.Explain, "Chiếc đèn đom đóm bỗng tắt sáng.", "Chiếc đèn bị làm sao?"));

        var known = await AskByVoiceAsync(session, scene, segment, "cáo nhỏ đi tìm ai vậy", "turn-partial-qa", heardRatio: heardRatio);
        var untold = await AskByVoiceAsync(session, scene, segment, "chiếc đèn bị làm sao", "turn-partial-untold", heardRatio: heardRatio);

        Assert.Equal(itemId is null, known.IsFallback);
        if (itemId is not null) Assert.Equal(itemId, known.ApprovedItemId);
        Assert.True(untold.IsFallback);
    }

    [Fact]
    public async Task PagingBackAfterHearingLaterScene_KeepsWhatWasHeard()
    {
        var (session, scene1, seg1, scene2, _) = SeedTwoSceneStory();
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id,
            EventType = TelemetryEventType.TtsCompleted,
            EventPayload = """{"page":2,"segmentOrder":0,"playedFullSegment":true}"""
        });
        ApprovePackage(session, scene1, seg1,
            BankItem(scene2, "st:qa1", StorytellingIntents.Explain, "Bác Cú Mèo mở hộp pha lê.", "Bác Cú Mèo mở hộp gì?"));

        var answer = await AskByVoiceAsync(session, scene1, seg1, "bác cú mèo mở hộp gì", "turn-page-back");
        var ending = await AskByVoiceAsync(session, scene1, seg1, "truyện kết thúc bác cú mèo mở hộp gì", "turn-ending");

        Assert.Equal("s1-qa1", answer.ApprovedItemId);
        Assert.NotEqual(StorytellingIntents.FutureSpoiler, ending.ResolvedIntent);
    }

    [Theory]
    [InlineData("Con không muốn nghe tiếp", StorytellingIntents.Stop)]
    [InlineData("Đừng kể tiếp nữa", StorytellingIntents.Stop)]
    [InlineData("Con không muốn nghe lại", StorytellingIntents.Decline)]
    [InlineData("Không đồng ý", StorytellingIntents.Decline)]
    [InlineData("Đừng kể nhanh", StorytellingIntents.Unknown)]
    [InlineData("Con chưa muốn kể chậm", StorytellingIntents.Unknown)]
    [InlineData("Kể tiếp đi", StorytellingIntents.Resume)]
    [InlineData("Con muốn nghe lại", StorytellingIntents.Repeat)]
    [InlineData("Con hơi sợ", StorytellingIntents.Afraid)]
    public void NegatedCommands_AreNotTreatedAsTheCommand(string phrase, string expectedIntent)
    {
        var (intent, _) = StorytellingIntentResolver.ResolveFromSpeech(Words(phrase), []);

        Assert.Equal(expectedIntent, intent);
    }

    [Fact]
    public async Task Disabled_RejectsButtonAndVoiceTurnsBeforeSpeechRecognition()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        var disabled = new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, new StorytellingTurnGuard(), _signer.Object);

        await Assert.ThrowsAsync<ForbiddenException>(() => disabled.InteractAsync(ReadingHarness.Child, session.Id,
            new StorytellingInteractRequestDto
            {
                PackageRevision = 1,
                ClientEventId = "evt-off", TurnId = "turn-off", Intent = StorytellingIntents.Repeat,
                SceneId = scene1.Id, SegmentId = seg1.Id
            }));
        await Assert.ThrowsAsync<ForbiddenException>(() => disabled.InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                PackageRevision = 1,
                ClientEventId = "evt-off-voice", TurnId = "turn-off-voice",
                SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
            }));

        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ST_BR_26_ConcurrentRequestsForSameTurn_CallSpeechRecognizerOnce()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        var release = new TaskCompletionSource<IReadOnlyList<RecognizedWord>>();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => release.Task);

        StorytellingVoiceInteractRequest Request(string eventId) => new()
        {
            PackageRevision = 1,
            ClientEventId = eventId, TurnId = "turn-race", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
        };

        var first = _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, Request("evt-race-1"));
        var second = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, Request("evt-race-2"));
        release.SetResult(Words("Kể lại đi", 0.9));
        var firstResult = await first;

        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(StorytellingActions.ReplaySegment, firstResult.Action);
        Assert.True(second.Duplicate);
        Assert.Equal(StorytellingActions.Continue, second.Action);
    }

    [Fact]
    public async Task FailedTurn_IsReleasedSoTheSameTurnCanRetry()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        _recognizer.SetupSequence(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("network"))
            .ReturnsAsync(Words("Kể lại đi", 0.9));

        StorytellingVoiceInteractRequest Request(string eventId) => new()
        {
            PackageRevision = 1,
            ClientEventId = eventId, TurnId = "turn-retry", SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, Request("evt-retry-1")));
        var retry = await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, Request("evt-retry-2"));

        Assert.False(retry.Duplicate);
        Assert.Equal(StorytellingActions.ReplaySegment, retry.Action);
    }

    [Fact]
    public async Task ST_BR_09_SegmentOutsideCurrentStoryVersion_IsRejected()
    {
        var (session, scene1, _, _, _) = SeedTwoSceneStory();
        var foreignScene = _h.AddScene(0, "Truyện khác", ReadingHarness.Version + 99);
        var foreignSeg = _h.AddSegment(foreignScene, 0, foreignScene.SceneText);

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.InteractAsync(
            ReadingHarness.Child,
            session.Id,
            new StorytellingInteractRequestDto
            {
                PackageRevision = 1,
                ClientEventId = "evt-foreign",
                TurnId = "turn-foreign",
                Intent = StorytellingIntents.Recap,
                SceneId = scene1.Id,
                SegmentId = foreignSeg.Id
            }));
    }

    private List<TelemetryLog> TurnLogs() =>
        _h.Telemetry.Where(log => log.EventType == TelemetryEventType.StorytellingTurn).ToList();

    private static System.Text.Json.JsonElement Payload(TelemetryLog log) =>
        System.Text.Json.JsonDocument.Parse(log.EventPayload!).RootElement;

    [Fact]
    public async Task ResolvedButtonTurn_WritesOneTurnTelemetryWithoutLearningData()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();

        var result = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            PackageRevision = 1,
            ClientEventId = "evt-log-1",
            TurnId = "turn-log-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Repeat,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 8400
        });

        var log = Assert.Single(TurnLogs());
        Assert.Equal(session.Id, log.ReadingSessionId);
        var payload = Payload(log);
        Assert.Equal("turn-log-1", payload.GetProperty("turnId").GetString());
        Assert.Equal("evt-log-1", payload.GetProperty("clientEventId").GetString());
        Assert.Equal(StorytellingInitiators.Child, payload.GetProperty("initiator").GetString());
        Assert.Equal("Button", payload.GetProperty("inputMode").GetString());
        Assert.Equal(result.ResolvedIntent, payload.GetProperty("intent").GetString());
        Assert.Equal(result.Action, payload.GetProperty("action").GetString());
        Assert.False(payload.GetProperty("fallback").GetBoolean());
        Assert.Equal(scene1.Id, payload.GetProperty("sceneId").GetInt32());
        Assert.Equal(seg1.Id, payload.GetProperty("segmentId").GetInt32());
        Assert.True(payload.GetProperty("latencyMs").GetInt64() >= 0);
        Assert.Empty(_h.ListeningAttempts);
    }

    [Fact]
    public async Task VoiceTurnTelemetry_NeverStoresTranscriptOrAudio()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Vì sao tàu vũ trụ bay lên mặt trăng", 0.94));

        await _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            PackageRevision = 1,
            ClientEventId = "evt-log-voice",
            TurnId = "turn-log-voice",
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 4000,
            Audio = [1, 2, 3, 4]
        });

        var log = Assert.Single(TurnLogs());
        var payload = Payload(log);
        Assert.Equal("Voice", payload.GetProperty("inputMode").GetString());
        Assert.True(payload.GetProperty("fallback").GetBoolean());
        Assert.DoesNotContain("tàu vũ trụ", log.EventPayload!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("transcript", log.EventPayload!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("audio", log.EventPayload!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ST_BR_18_DuplicateEventAndLateTurn_DoNotWriteExtraTelemetry()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        StorytellingInteractRequestDto Request(string evt) => new()
        {
            PackageRevision = 1,
            ClientEventId = evt,
            TurnId = "turn-log-dup",
            Intent = StorytellingIntents.SlowDown,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 2000
        };

        await _sut.InteractAsync(ReadingHarness.Child, session.Id, Request("evt-log-dup"));
        await _sut.InteractAsync(ReadingHarness.Child, session.Id, Request("evt-log-dup"));
        await _sut.InteractAsync(ReadingHarness.Child, session.Id, Request("evt-log-late"));

        Assert.Single(TurnLogs());
    }

    [Fact]
    public void TurnTelemetry_CannotBePostedByTheChildApp()
    {
        Assert.DoesNotContain(TelemetryEventType.StorytellingTurn, ChildReadingPolicy.ClientEvents);
    }

    private StorytellingPackageItemState SetupApprovedInvite(ReadingSession session, StoryScene scene, StorySegment segment)
    {
        var items = StorytellingAudioCatalog.BuildPartsForScene(scene, [segment], false)
            .Select(spec => new StorytellingPackageItemState(
                spec.PartKey, scene.Id, scene.SceneIndex, segment.Id, spec.PartKey, spec.Kind,
                spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs, "source-hash",
                "Ready", $"storytelling/{spec.PartKey}.wav", "audio/wav", null))
            .ToList();
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, items));
        return Assert.Single(items, item => item.PartKey == StorytellingAudioCatalog.Invite);
    }

    private void SetStorytellingSettings(StorytellingSettings settings) =>
        _h.Policies.Single(policy => policy.ChildProfileId == ReadingHarness.Child).StorytellingSettings = settings.ToJson();

    [Fact]
    public async Task EP07_ConversationTurnedOffByParent_RejectsButtonAndVoiceTurns()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        SetStorytellingSettings(new StorytellingSettings(ConversationEnabled: false));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.InteractAsync(ReadingHarness.Child, session.Id,
            new StorytellingInteractRequestDto
            {
                PackageRevision = 1,
                ClientEventId = "evt-off", TurnId = "turn-off", Initiator = StorytellingInitiators.Child,
                Intent = StorytellingIntents.Repeat, SceneId = scene1.Id, SegmentId = seg1.Id
            }));
        await Assert.ThrowsAsync<ForbiddenException>(() => AskByVoiceAsync(session, scene1, seg1, "kể lại đi", "turn-off-voice"));
        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(StorytellingVoiceInputMode.Off, false, false)]
    [InlineData(StorytellingVoiceInputMode.WindowOnly, true, false)]
    [InlineData(StorytellingVoiceInputMode.PushToTalk, false, true)]
    [InlineData(StorytellingVoiceInputMode.WindowAndPushToTalk, true, true)]
    [InlineData(StorytellingVoiceInputMode.HandsFree, true, true)]
    public async Task EP07_VoiceInputMode_DecidesWhichVoiceTurnReachesSpeechRecognition(
        StorytellingVoiceInputMode mode, bool windowAllowed, bool pushToTalkAllowed)
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        var invite = SetupApprovedInvite(session, scene1, seg1);
        SetStorytellingSettings(new StorytellingSettings(VoiceInputMode: mode));
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("kể lại đi", 0.92));

        Task<StorytellingInteractResponseDto> Window() => _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-window", TurnId = "turn-window", Initiator = StorytellingInitiators.Storyteller,
                CueId = invite.CueId, PackageRevision = 1, SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
            });
        Task<StorytellingInteractResponseDto> PushToTalk() => _sut.InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-ptt", TurnId = "turn-ptt", Initiator = StorytellingInitiators.Child,
                PackageRevision = 1, SceneId = scene1.Id, SegmentId = seg1.Id, Audio = [1, 2]
            });

        if (windowAllowed) Assert.NotNull(await Window());
        else await Assert.ThrowsAsync<ForbiddenException>(Window);
        if (pushToTalkAllowed) Assert.NotNull(await PushToTalk());
        else await Assert.ThrowsAsync<ForbiddenException>(PushToTalk);
        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()),
            Times.Exactly((windowAllowed ? 1 : 0) + (pushToTalkAllowed ? 1 : 0)));
    }

    [Fact]
    public async Task EP07_Bedtime_RejectsProactiveCueTurnButKeepsChildRequests()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        var invite = SetupApprovedInvite(session, scene1, seg1);
        SetStorytellingSettings(new StorytellingSettings(BedtimeMode: true));

        var conflict = await Assert.ThrowsAsync<ConflictException>(() => _sut.InteractAsync(ReadingHarness.Child, session.Id,
            new StorytellingInteractRequestDto
            {
                ClientEventId = "evt-bed-cue", TurnId = "turn-bed-cue", Initiator = StorytellingInitiators.Storyteller,
                CueId = invite.CueId, Intent = StorytellingIntents.Agree, PackageRevision = 1,
                SceneId = scene1.Id, SegmentId = seg1.Id
            }));
        Assert.Equal("STORYTELLING_CUE_UNAVAILABLE", conflict.Message);

        var child = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-bed-child", TurnId = "turn-bed-child", Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Repeat, PackageRevision = 1, SceneId = scene1.Id, SegmentId = seg1.Id
        });
        Assert.Equal(StorytellingActions.ReplaySegment, child.Action);
    }

    [Fact]
    public async Task NoApprovedPackage_RejectsTurnInsteadOfPlayingUnapprovedText()
    {
        var (session, scene, segment, _, _) = SeedTwoSceneStory();
        _packages.Setup(service => service.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync((StorytellingPackageState?)null);

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.InteractAsync(ReadingHarness.Child, session.Id,
            new StorytellingInteractRequestDto
            {
                PackageRevision = 1,
                ClientEventId = "evt-no-package", TurnId = "turn-no-package", Initiator = StorytellingInitiators.Child,
                Intent = StorytellingIntents.Participate, SceneId = scene.Id, SegmentId = segment.Id, PlaybackTimeMs = 2000
            }));
        Assert.Equal(StorytellingConversationOptions.DisabledMessage, error.Message);
        Assert.DoesNotContain(_h.Telemetry, row => row.EventType == TelemetryEventType.StorytellingTurn);
    }

    [Fact]
    public async Task ST_TC_30_ListenOnly_RejectsProactiveCueTurnButKeepsChildRequests()
    {
        var (session, scene1, seg1, _, _) = SeedTwoSceneStory();
        var invite = SetupApprovedInvite(session, scene1, seg1);
        _h.Progress.Add(new ReadingProgress { ChildProfileId = ReadingHarness.Child, StoryId = session.StoryId, ListenOnly = true });

        var conflict = await Assert.ThrowsAsync<ConflictException>(() => _sut.InteractAsync(ReadingHarness.Child, session.Id,
            new StorytellingInteractRequestDto
            {
                ClientEventId = "evt-listen-cue", TurnId = "turn-listen-cue", Initiator = StorytellingInitiators.Storyteller,
                CueId = invite.CueId, Intent = StorytellingIntents.Agree, PackageRevision = 1,
                SceneId = scene1.Id, SegmentId = seg1.Id
            }));
        Assert.Equal("STORYTELLING_CUE_UNAVAILABLE", conflict.Message);

        var child = await _sut.InteractAsync(ReadingHarness.Child, session.Id, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-listen-child", TurnId = "turn-listen-child", Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Repeat, PackageRevision = 1, SceneId = scene1.Id, SegmentId = seg1.Id
        });
        Assert.Equal(StorytellingActions.ReplaySegment, child.Action);
    }

    [Fact]
    public async Task EP07_UpdatePreferences_SavesSnappedRateAndMute_AndKeepsOmittedFields()
    {
        var (session, _, _, _, _) = SeedTwoSceneStory();

        var saved = await _sut.UpdatePreferencesAsync(ReadingHarness.Child, session.Id,
            new UpdateStorytellingPreferencesRequestDto { PlaybackRate = 0.87 });
        var muted = await _sut.UpdatePreferencesAsync(ReadingHarness.Child, session.Id,
            new UpdateStorytellingPreferencesRequestDto { ConversationMuted = true });

        Assert.Equal(new StorytellingPreferencesDto(0.85, false), saved);
        Assert.Equal(new StorytellingPreferencesDto(0.85, true), muted);
        var profile = _h.Children.Single(child => child.Id == ReadingHarness.Child);
        Assert.Equal(new StorytellingPreferences(0.85, true), StorytellingPreferences.Parse(profile.StorytellingPreferences));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.5)]
    public async Task EP07_UpdatePreferences_RateOutsideRange_IsRejected(double rate)
    {
        var (session, _, _, _, _) = SeedTwoSceneStory();

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePreferencesAsync(ReadingHarness.Child, session.Id,
            new UpdateStorytellingPreferencesRequestDto { PlaybackRate = rate }));
        Assert.Null(_h.Children.Single(child => child.Id == ReadingHarness.Child).StorytellingPreferences);
    }

    [Fact]
    public async Task EP07_UpdatePreferences_AnotherChildsSession_IsNotFound()
    {
        var (session, _, _, _, _) = SeedTwoSceneStory();
        var otherChild = _h.Children.First(child => child.Id != ReadingHarness.Child).Id;

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.UpdatePreferencesAsync(otherChild, session.Id,
            new UpdateStorytellingPreferencesRequestDto { ConversationMuted = true }));
    }
}
