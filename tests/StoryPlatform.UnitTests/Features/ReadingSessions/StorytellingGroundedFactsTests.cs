using StoryPlatform.UnitTests.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class StorytellingGroundedFactsTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IChildMediaUrlSigner> _signer = new();
    private readonly StorytellingTurnGuard _turnGuard = new();
    private readonly StorytellingSessionMemory _sessionMemory = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly Mock<IStorytellingGroundedAnswerComposer> _composer = new();
    private readonly Mock<IStorytellingClaimVerifier> _verifier = new();
    private readonly Mock<IStorytellingAiDispatchLimiter> _limiter = new();
    private readonly Mock<IStorytellingAiConsent> _consent = new();
    private readonly Mock<ITtsProvider> _tts = new();
    private readonly Mock<IAudioQualityGate> _audioGate = new();

    public StorytellingGroundedFactsTests()
    {
        _signer.Setup(s => s.SignAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string?> paths, CancellationToken _) =>
            {
                var set = paths.Where(p => p != null).ToHashSet(StringComparer.Ordinal);
                return path => path != null && set.Contains(path) ? $"https://signed.test/{path.TrimStart('/')}" : path;
            });

        _composer.Setup(c => c.CanDispatch(It.IsAny<GroundedAnswerRequest>())).Returns(true);
        _verifier.Setup(v => v.CanDispatch(It.IsAny<ClaimVerificationRequest>())).Returns(true);
        _limiter.Setup(l => l.TryReserveAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StorytellingAiReservation.Reserved);
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([0x52, 0x49, 0x46, 0x46, 0x01, 0x02], "audio/wav", new Dictionary<string, string>()));
        _audioGate.Setup(g => g.Validate(It.IsAny<GeneratedMedia>(), It.IsAny<IReadOnlyList<TimingMark>>()))
            .Returns(AudioQualityGateResult.Pass());
    }

    private ChildStorytellingService BuildSut(bool includeVerifier = true, IStorytellingIntentClassifier? classifier = null, bool aiFirst = false, int? memoryTurns = null) => new(
        _h.UnitOfWork.Object,
        _recognizer.Object,
        _turnGuard,
        _signer.Object,
        new StorytellingConversationOptions { Enabled = true, AiFirst = aiFirst },
        _packages.Object,
        intentClassifier: classifier,
        aiDispatchLimiter: _limiter.Object,
        aiConsent: _consent.Object,
        mediaOptions: new MediaGenerationOptions { EnableAiIntentFallback = true },
        groundedAnswerComposer: _composer.Object,
        claimVerifier: includeVerifier ? _verifier.Object : null,
        ttsProvider: _tts.Object,
        audioQualityGate: _audioGate.Object,
        sessionMemory: _sessionMemory,
        settings: memoryTurns is { } turns ? new StubSystemSettings((SystemSettingKeys.TaleMemoryTurns, turns)) : null);

    private static IReadOnlyList<RecognizedWord> Words(string phrase, double? confidence = 0.94) =>
        phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new RecognizedWord(w, confidence))
            .ToArray();

    private (ReadingSession Session, StoryScene Scene1, StorySegment Seg1, StoryScene Scene2, StorySegment Seg2, StorytellingPackageState Package)
        SeedFriendshipPaintingStory()
    {
        var scene1 = _h.AddScene(0, "Miu và Bông cùng vẽ bức tranh tình bạn ở lớp học. Miu làm gãy cây bút màu vàng nên rất buồn.");
        var seg1 = _h.AddSegment(scene1, 0, scene1.SceneText);
        var scene2 = _h.AddScene(1, "Bông chia hộp bút màu cho Miu vẽ tiếp mặt trời rực rỡ. Cả hai hiểu rằng biết sẻ chia làm tình bạn thêm đẹp.");
        var seg2 = _h.AddSegment(scene2, 0, scene2.SceneText);

        var session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child,
            VoiceAnswersEnabled = true,
            VoiceConsentAt = DateTime.UtcNow,
            StorytellingSettings = "{\"conversationEnabled\":true,\"voiceInputMode\":\"WindowAndPushToTalk\",\"bedtimeMode\":false}"
        });

        var fChar = new StorytellingFactState(
            "f1", StorytellingFactCategories.Character, "Miu và Bông",
            "Miu và Bông là hai người bạn cùng vẽ bức tranh tình bạn ở lớp học.",
            ["Miu", "Bông", "bức tranh"],
            [seg1.Id],
            new Dictionary<int, string> { [seg1.Id] = StorytellingAudioCatalog.ComputeSourceTextHash(seg1.TextContent) },
            IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");
        var fCause = new StorytellingFactState(
            "f2", StorytellingFactCategories.Cause, "Vì sao Miu buồn",
            "Miu buồn vì Miu làm gãy cây bút màu vàng khi đang vẽ.",
            ["Miu", "buồn", "bút màu vàng", "gãy"],
            [seg1.Id],
            new Dictionary<int, string> { [seg1.Id] = StorytellingAudioCatalog.ComputeSourceTextHash(seg1.TextContent) },
            IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");
        var fLesson = new StorytellingFactState(
            "f3", StorytellingFactCategories.Lesson, "Bài học tình bạn",
            "Bài học của câu chuyện là biết sẻ chia sẽ làm tình bạn thêm đẹp.",
            ["bài học", "sẻ chia", "tình bạn"],
            [seg2.Id],
            new Dictionary<int, string> { [seg2.Id] = StorytellingAudioCatalog.ComputeSourceTextHash(seg2.TextContent) },
            IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");

        var items = new List<StorytellingPackageItemState>
        {
            MakeFallbackItem(scene1, StorytellingAudioCatalog.Fallback),
            MakeFallbackItem(scene1, StorytellingAudioCatalog.FallbackNoAnswer),
            MakeFallbackItem(scene1, StorytellingAudioCatalog.FallbackFuture),
            MakeFallbackItem(scene2, StorytellingAudioCatalog.Fallback),
            MakeFallbackItem(scene2, StorytellingAudioCatalog.FallbackNoAnswer),
            MakeFallbackItem(scene2, StorytellingAudioCatalog.FallbackFuture),
        };

        var pack = new StorytellingPackageState(
            StorytellingAudioCatalog.SchemaVersion, ReadingHarness.Story, ReadingHarness.Version,
            PackageRevision: 3, IsConfirmed: true, ConfirmedByUserId: 1, ConfirmedAt: DateTime.UtcNow,
            items, [fChar, fCause, fLesson]);

        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pack);

        return (session, scene1, seg1, scene2, seg2, pack);
    }

    private static StorytellingPackageItemState MakeFallbackItem(StoryScene scene, string partKey) =>
        new(StorytellingAudioCatalog.BuildItemId(scene.SceneIndex, partKey),
            scene.Id, scene.SceneIndex, null, partKey, StorytellingAudioCatalog.KindResponse,
            partKey == StorytellingAudioCatalog.FallbackFuture ? StorytellingIntents.FutureSpoiler : StorytellingIntents.Unknown,
            null, StorytellingAudioCatalog.FallbackText(partKey), null, null,
            StorytellingAudioCatalog.ComputeSourceTextHash(scene.SceneText),
            "Ready", $"storytelling/{scene.SceneIndex}-{partKey}.wav", "audio/wav", null);

    private void MarkSegmentListened(ReadingSession session, StoryScene scene, StorySegment segment, bool playedFull = true)
    {
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id,
            EventType = TelemetryEventType.TtsCompleted,
            EventPayload = JsonSerializer.Serialize(new
            {
                sceneIndex = scene.SceneIndex,
                segmentOrder = segment.SegmentOrder,
                playedFullSegment = playedFull
            }),
            OccurredAt = DateTime.UtcNow
        });
    }

    private Task<StorytellingInteractResponseDto> AskAiFirst(
        ReadingSession session, StoryScene scene, StorySegment segment, string said, int revision, string turn = "ai-first", bool includeVerifier = true)
    {
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(Words(said));
        return BuildSut(includeVerifier, aiFirst: true).InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt-{turn}", TurnId = $"turn-{turn}", Initiator = StorytellingInitiators.Child, PackageRevision = revision,
            SceneId = scene.Id, SegmentId = segment.Id, PlaybackTimeMs = 4000, Audio = [1, 2, 3]
        });
    }

    private List<GroundedAnswerRequest> AiReplies(string status, string text, params string[] citations)
    {
        var sent = new List<GroundedAnswerRequest>();
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback((GroundedAnswerRequest request, CancellationToken _) => sent.Add(request))
            .ReturnsAsync(new GroundedAnswerDraft(status, [new GroundedAnswerClaim(text, citations)]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));
        return sent;
    }

    [Fact]
    public async Task AiFirst_AnswersAStoryThatNeverHadAPreparedConversation()
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync((StorytellingPackageState?)null);
        MarkSegmentListened(session, scene, segment);
        AiReplies(GroundedAnswerStatuses.Answered, "Miu buồn vì làm gãy cây bút màu vàng.", "s2");

        var reply = await AskAiFirst(session, scene, segment, "Vì sao Miu buồn", revision: 0);

        Assert.Equal(("grounded_ai", false), (reply.AnswerSource, reply.IsFallback));
        await Assert.ThrowsAsync<ForbiddenException>(() => BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-off", TurnId = "turn-off", Initiator = StorytellingInitiators.Child, PackageRevision = 0,
                SceneId = scene.Id, SegmentId = segment.Id, PlaybackTimeMs = 4000, Audio = [1, 2, 3]
            }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AiFirst_PreparedRecapIsOnlyTheBackup(bool aiAnswers)
    {
        var (session, scene, segment, _, _, package) = SeedFriendshipPaintingStory();
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(package with { Items = [.. package.Items, MakeFallbackItem(scene, StorytellingAudioCatalog.Recap) with { Text = "Câu tóm tắt soạn sẵn." }] });
        MarkSegmentListened(session, scene, segment);
        AiReplies(aiAnswers ? GroundedAnswerStatuses.Answered : GroundedAnswerStatuses.InsufficientEvidence,
            "Miu và Bông cùng vẽ bức tranh tình bạn ở lớp học.", "s1");

        var reply = await AskAiFirst(session, scene, segment, "Nội dung đoạn một là gì", revision: 3);

        Assert.False(reply.IsFallback);
        Assert.Equal(aiAnswers ? "grounded_ai" : null, reply.AnswerSource == "grounded_ai" ? reply.AnswerSource : null);
        if (!aiAnswers) Assert.Equal("Câu tóm tắt soạn sẵn.", reply.ResponseText);
    }

    [Theory]
    [InlineData("Nội dung của truyện này là gì", true)]
    [InlineData("Nội dung đoạn một là gì", true)]
    [InlineData("Nội dung đoạn một là gì", false)]
    public async Task AiFirst_SummaryWithACause_IsJudgedByTheIndependentReviewer(string said, bool supported)
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene, segment);
        AiReplies(GroundedAnswerStatuses.Answered, "Miu và Bông cùng vẽ bức tranh tình bạn nên thân thiết.", "s1");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(supported, supported ? "supported" : "added cause"));

        var reply = await AskAiFirst(session, scene, segment, said, revision: 3);

        // Lời AI bị bác thì không bao giờ được đọc; thay bằng nguyên văn câu truyện đã nghe.
        Assert.Equal(supported ? "grounded_ai" : "story_data", reply.AnswerSource);
        Assert.Equal(supported, reply.ResponseText!.Contains("nên thân thiết"));
        _verifier.Verify(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AiFirst_ChatsAboutTheStory_AsksOneQuestion_ThenLetsTheStoryGoOn()
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene, segment);
        var sent = AiReplies(GroundedAnswerStatuses.Chat, "Mình cũng quý Miu lắm. Em thích điều gì ở Miu?");

        var first = await AskAiFirst(session, scene, segment, "Em thấy bạn Miu dễ thương", 3, "chat-1");
        var second = await AskAiFirst(session, scene, segment, "Em thích Miu vẽ tranh đẹp", 3, "chat-2");

        Assert.Equal(("grounded_ai", true, "Mình cũng quý Miu lắm. Em thích điều gì ở Miu?"), (first.AnswerSource, first.ListenAgain, first.ResponseText));
        Assert.True(sent[0].AllowChat && sent[0].MayAskBack);
        Assert.False(sent[1].MayAskBack);
        Assert.Equal((false, "Mình cũng quý Miu lắm."), (second.ListenAgain, second.ResponseText));
        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(r => r.ConversationFor != null), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AiFirst_SharedJoyKeepsItsPreparedReply_WhenTheAiCannotAnswer()
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene, segment);
        AiReplies(GroundedAnswerStatuses.OutOfStory, "Không dùng.");

        var reply = await AskAiFirst(session, scene, segment, "Em thích Miu vẽ tranh đẹp", 3);

        Assert.Equal(("feel-happy", false), (reply.ReplyKey, reply.IsFallback));
    }

    [Fact]
    public async Task AiFirst_ChatNeedsTheIndependentReviewer()
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene, segment);
        var sent = AiReplies(GroundedAnswerStatuses.Chat, "Mình cũng quý Miu lắm.");

        Assert.True((await AskAiFirst(session, scene, segment, "Em thấy bạn Miu dễ thương", 3, includeVerifier: false)).IsFallback);
        Assert.False(sent[0].AllowChat);

        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "unsafe"));
        Assert.True((await AskAiFirst(session, scene, segment, "Em thấy bạn Miu dễ thương", 3, "refused")).IsFallback);
    }

    [Theory]
    [InlineData("Dừng lại")]
    [InlineData("Có người đánh con")]
    [InlineData("Tự tử là gì")]
    public async Task AiFirst_CommandsAndSafetyNeverReachTheAi(string said)
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene, segment);
        var sent = AiReplies(GroundedAnswerStatuses.Chat, "Mình cũng quý Miu lắm.");

        await AskAiFirst(session, scene, segment, said, 3);

        Assert.Empty(sent);
    }

    /// <summary>Gặp thật: lời giải nghĩa "đèn lồng" dài hơn mức một chút thì cả lời bị bỏ.</summary>
    [Fact]
    public void ALongChatReply_KeepsItsFirstSentence()
    {
        var meaning = "Bức tranh là hình vẽ trên giấy" + string.Concat(Enumerable.Repeat(" có nhiều màu sắc", 7)) + ".";
        var draft = new GroundedAnswerDraft(GroundedAnswerStatuses.Chat, [new GroundedAnswerClaim(meaning, []), new GroundedAnswerClaim(meaning, [])]);

        Assert.Equal(meaning, StorytellingGroundedAnswerVerifier.VerifyChat(draft, [new("s1", 0, "Miu vẽ bức tranh.")], mayAskBack: true).VerifiedText);
    }

    [Theory]
    [InlineData("Mình cũng quý Miu lắm.", true)]
    [InlineData("Em tên là gì vậy?", false)]
    [InlineData("Đây là bí mật của mình nhé.", false)]
    [InlineData("Bạn Thỏ Trắng cũng thích Miu đấy.", false)]
    [InlineData("Thỏ Trắng cũng thích Miu đấy.", false)]
    [InlineData("Mình kể em nghe chuyện đánh chết nhé.", false)]
    [InlineData("Em thích Miu không?", true)]
    [InlineData("Kiêu hãnh là tin chắc rằng mình là người giỏi nhất.", true)]
    [InlineData("Mình là người giống em đấy.", false)]
    [InlineData("Miu tin rằng mình là người thật.", false)]
    public void ChatReply_IsCheckedBeforeItIsSpoken(string text, bool allowed)
    {
        GroundedSentenceInput[] heard = [new("s1", 0, "Miu và Bông cùng vẽ bức tranh.")];
        var draft = new GroundedAnswerDraft(GroundedAnswerStatuses.Chat, [new GroundedAnswerClaim(text, [])]);

        Assert.Equal(allowed, StorytellingGroundedAnswerVerifier.VerifyChat(draft, heard, mayAskBack: true).IsValid);
    }

    [Theory]
    [InlineData(0.95, true)]
    [InlineData(0.30, false)]
    public async Task SpokenSectionQuestion_UsesOnlyEvidenceFromAReliablyRecognizedScene(double pageConfidence, bool reliable)
    {
        var (session, first, seg1, second, seg2, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, first, seg1);
        MarkSegmentListened(session, second, seg2);
        const string question = "Ở đoạn một vì sao Miu buồn";
        var words = question.Split(' ').Select(word => new { word, confidence = word == "một" ? pageConfidence : 0.95 });
        var json = JsonSerializer.Serialize(new { results = new[] { new { alternatives = new[] { new { transcript = question, words } } } } });
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StoryPlatform.Infrastructure.AI.GoogleSpeechToTextRecognizer.ParseWords(json));
        GroundedAnswerRequest? sent = null;
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback((GroundedAnswerRequest request, CancellationToken _) => sent = request)
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        var response = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-scope", TurnId = "turn-scope", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = second.Id, SegmentId = seg2.Id, PlaybackTimeMs = 4250, Audio = [1, 2]
        });
        Assert.Equal(new StorytellingResumePointDto(second.Id, seg2.Id, 4250), response.Resume);
        if (!reliable)
        {
            Assert.Null(sent);
            Assert.True(response.IsFallback);
            return;
        }

        Assert.Equal(question, sent!.Utterance);
        Assert.Equal(first.SceneIndex, sent.CurrentSceneIndex);
        Assert.True(sent.IsSceneScoped);
        Assert.NotEmpty(sent.HeardSentences!);
        Assert.All(sent.HeardSentences!, sentence => Assert.Equal(first.SceneIndex, sentence.SceneIndex));
        Assert.Contains(sent.Facts, fact => fact.FactId == "f2");
        Assert.DoesNotContain(sent.Facts, fact => fact.FactId == "f3");
    }

    [Fact]
    public async Task NovelQuestion_AnswersWithGroundedFactsAndSynthesizedAudio_AndPreservesResumePoint()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn Miu lại thấy buồn"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng khi đang vẽ nhé.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-novel-1",
            TurnId = "turn-novel-1",
            Initiator = StorytellingInitiators.Child,
            PackageRevision = 3,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 4250,
            Audio = [1, 2, 3, 4]
        });

        Assert.Equal(StorytellingActions.PlayApprovedResponse, res.Action);
        Assert.False(res.IsFallback);
        Assert.Equal("grounded_ai", res.AnswerSource);
        Assert.Equal(["f2"], res.CitedFactIds);
        Assert.Contains("bút màu vàng", res.ResponseText);
        Assert.StartsWith("data:audio/wav;base64,", res.ResponseAudioUrl);
        Assert.Equal(new StorytellingResumePointDto(scene1.Id, seg1.Id, 4250), res.Resume);
        _tts.Verify(t => t.GenerateAsync(It.Is<string>(s => s.Contains("bút màu vàng")), It.IsAny<CancellationToken>()), Times.Once);

        var turnLog = Assert.Single(_h.Telemetry, t => t.EventType == TelemetryEventType.StorytellingTurn);
        Assert.Contains("\"intentSource\":\"grounded_ai\"", turnLog.EventPayload);
        Assert.Contains("\"citedFactIds\":[\"f2\"]", turnLog.EventPayload);
        Assert.DoesNotContain("bút màu vàng", turnLog.EventPayload);
    }

    [Fact]
    public async Task FactFromUnfinishedSegment_OpensOnceItsSentencesWereHeard_WithoutOpeningTheRest()
    {
        var (session, scene1, seg1, _, _, pack) = SeedFriendshipPaintingStory();
        GroundedAnswerRequest? sent = null;
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Miu và Bông cùng vẽ gì thế"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback((GroundedAnswerRequest request, CancellationToken _) => sent = request)
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu và Bông cùng vẽ bức tranh tình bạn ở lớp học.", ["f1"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-partial-fact", TurnId = "turn-partial-fact", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 4000,
            HeardTextRatio = 0.6, Audio = [1, 2, 3]
        });

        Assert.Equal("grounded_ai", res.AnswerSource);
        // Câu Miu làm gãy bút (f2) chưa kể xong nên không được gửi đi.
        Assert.Equal("f1", Assert.Single(sent!.Facts).FactId);
    }

    [Theory]
    [InlineData(GroundedAnswerStatuses.InsufficientEvidence, true)]
    [InlineData(GroundedAnswerStatuses.OutOfStory, true)]
    [InlineData(GroundedAnswerStatuses.InsufficientEvidence, false)]
    public async Task GroundedStepWithoutAnswer_FallsThroughToApprovedBank(string status, bool classifierFinds)
    {
        var (session, scene1, seg1, _, _, pack) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1);
        var qa = new StorytellingPackageItemState("s0-qa1", scene1.Id, 0, null, "st:qa1", "Response",
            StorytellingIntents.Explain, null, "Miu và Bông vẽ ở lớp học.", null, null, "source-hash", "Ready",
            "storytelling/qa1.wav", "audio/wav", null, ["Hai bạn vẽ ở đâu?"], "ai");
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pack with { Items = [.. pack.Items, qa] });
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("chỗ các bạn tô màu là nơi nào"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(status, []));
        var classifier = new Mock<IStorytellingIntentClassifier>();
        classifier.Setup(c => c.CanDispatch(It.IsAny<IntentClassificationRequest>())).Returns(true);
        classifier.Setup(c => c.ClassifyAsync(It.IsAny<IntentClassificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IntentClassificationRequest request, CancellationToken _) => classifierFinds
                ? new IntentClassification(StorytellingIntents.Explain, Assert.Single(request.Candidates, c => c.Kind == "qa").Id)
                : new IntentClassification("NONE", null));

        var res = await BuildSut(classifier: classifier.Object).InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-through", TurnId = "turn-through", Initiator = StorytellingInitiators.Child,
                PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 4000, Audio = [1, 2, 3]
            });

        Assert.Equal(!classifierFinds, res.IsFallback);
        if (classifierFinds) Assert.Equal("s0-qa1", res.ApprovedItemId);
        // Cả lượt chỉ giữ một chỗ gọi AI; giữ hai lần sẽ bị từ chối vì trùng lượt.
        _limiter.Verify(l => l.TryReserveAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        var log = Assert.Single(_h.Telemetry, t => t.EventType == TelemetryEventType.StorytellingTurn);
        Assert.Contains(classifierFinds ? "\"intentSource\":\"ai\"" : "\"intentSource\":\"grounded_insufficient\"", log.EventPayload);
    }

    [Fact]
    public async Task QuestionAboutUnheardFact_NeverReachesBankClassifier()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("bài học của câu chuyện này là gì"));
        var classifier = new Mock<IStorytellingIntentClassifier>(MockBehavior.Strict);

        var res = await BuildSut(classifier: classifier.Object).InteractVoiceAsync(ReadingHarness.Child, session.Id,
            new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-unheard", TurnId = "turn-unheard", Initiator = StorytellingInitiators.Child,
                PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 4000, Audio = [1, 2, 3]
            });

        Assert.Equal(StorytellingIntents.FutureSpoiler, res.ResolvedIntent);
    }

    [Fact]
    public async Task SameLessonQuestion_TwoMoments_BlocksBeforeFinalSceneAndAfterScrub_AnswersAfterFullListen()
    {
        var (session, scene1, seg1, scene2, seg2, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        // Kéo thanh phát qua cảnh 2 (playedFullSegment = false) CHƯA ĐỦ để mở dữ kiện bài học của cảnh 2.
        MarkSegmentListened(session, scene2, seg2, playedFull: false);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("bài học của câu chuyện này là gì"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Bài học của câu chuyện là biết sẻ chia sẽ làm tình bạn thêm đẹp.", ["f3"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var sut = BuildSut();

        // Thời điểm 1: chưa nghe trọn cảnh 2 -> nhận lời mời nghe tiếp, không gọi Gemini/TTS.
        var before = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-lesson-before",
            TurnId = "turn-lesson-before",
            Initiator = StorytellingInitiators.Child,
            PackageRevision = 3,
            SceneId = scene2.Id,
            SegmentId = seg2.Id,
            PlaybackTimeMs = 1000,
            Audio = [1, 2, 3]
        });

        Assert.True(before.IsFallback);
        Assert.Equal(StorytellingIntents.FutureSpoiler, before.ResolvedIntent);
        Assert.Equal(StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackFuture), before.ResponseText);
        _composer.Verify(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // Thời điểm 2: sau khi thực sự nghe trọn cảnh 2 -> mở dữ kiện bài học và trả lời có căn cứ + audio.
        MarkSegmentListened(session, scene2, seg2, playedFull: true);
        var after = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-lesson-after",
            TurnId = "turn-lesson-after",
            Initiator = StorytellingInitiators.Child,
            PackageRevision = 3,
            SceneId = scene2.Id,
            SegmentId = seg2.Id,
            PlaybackTimeMs = 5000,
            Audio = [1, 2, 3]
        });

        Assert.False(after.IsFallback);
        Assert.Equal(StorytellingActions.PlayApprovedResponse, after.Action);
        Assert.Equal("grounded_ai", after.AnswerSource);
        Assert.Equal(["f3"], after.CitedFactIds);
        Assert.StartsWith("data:audio/wav;base64,", after.ResponseAudioUrl);
    }

    [Fact]
    public async Task ValidFactId_WithExtraCharacterOrCauseOrLesson_IsBlockedBeforeTts()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("ai vẽ tranh cùng Miu"));

        // Gemini dẫn đúng mã f1 nhưng tự thêm nhân vật Sóc Nâu và nguyên nhân bịa đặt!
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu, Bông và Sóc Nâu cùng vẽ bức tranh vì muốn giành giải nhất.", ["f1"])]));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-hallucination-1",
            TurnId = "turn-hallucination-1",
            Initiator = StorytellingInitiators.Child,
            PackageRevision = 3,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 2000,
            Audio = [1, 2, 3]
        });

        Assert.True(res.IsFallback);
        Assert.Equal(StorytellingActions.Fallback, res.Action);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Verifier_BlocksValidFactId_WhenAnswerAddsUnsupportedLessonOrCauseOrCharacter()
    {
        var fEvent = new StorytellingFactState(
            "f1", StorytellingFactCategories.Event, "Miu và Bông vẽ tranh",
            "Miu và Bông cùng vẽ bức tranh mặt trời ở lớp học.",
            ["Miu", "Bông", "vẽ tranh"], [10],
            new Dictionary<int, string> { [10] = "H1" }, true, 1, DateTime.UtcNow);
        var fUnheard = new StorytellingFactState(
            "f2", StorytellingFactCategories.Event, "Cô giáo khen",
            "Cô giáo khen bức tranh có cầu vồng lung linh.",
            ["cô giáo", "cầu vồng"], [11],
            new Dictionary<int, string> { [11] = "H2" }, true, 1, DateTime.UtcNow);

        // 1. Tự thêm bài học với mã Event hợp lệ
        var addedLesson = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu và Bông vẽ tranh, bài học là chúng ta phải chăm chỉ học tập.", ["f1"])]),
            [fEvent], [fUnheard], "cô giáo khen bức tranh có cầu vồng lung linh", "Miu làm gì?");
        Assert.False(addedLesson.IsValid);
        Assert.Equal("UNSUPPORTED_LESSON", addedLesson.FailureReason);

        // 2. Tự thêm nhân vật không có trong dữ kiện
        var addedChar = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu, Bông và Thỏ Trắng cùng vẽ bức tranh mặt trời.", ["f1"])]),
            [fEvent], [fUnheard], "", "Ai vẽ tranh?");
        Assert.False(addedChar.IsValid);
        Assert.Equal("UNSUPPORTED_CHARACTER_OR_ENTITY", addedChar.FailureReason);

        // 3. Tự thêm nguyên nhân không có trong dữ kiện Event
        var addedCause = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu và Bông vẽ bức tranh mặt trời vì trời sắp mưa to.", ["f1"])]),
            [fEvent], [fUnheard], "", "Vì sao vẽ tranh?");
        Assert.False(addedCause.IsValid);
        Assert.Equal("UNSUPPORTED_CAUSE", addedCause.FailureReason);

        // 4. Rò rỉ chi tiết từ phần chưa nghe
        var leaked = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu và Bông vẽ bức tranh mặt trời có cầu vồng.", ["f1"])]),
            [fEvent], [fUnheard], "cô giáo khen bức tranh có cầu vồng lung linh", "Bức tranh có gì?");
        Assert.False(leaked.IsValid);
        Assert.Equal("UNHEARD_STORY_LEAKAGE", leaked.FailureReason);

        // 5. Đáp án trung thực bám đúng dữ kiện
        var valid = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu và Bông cùng vẽ bức tranh mặt trời ở lớp học nhé.", ["f1"])]),
            [fEvent], [fUnheard], "cô giáo khen bức tranh có cầu vồng lung linh", "Miu làm gì?");
        Assert.True(valid.IsValid);
        Assert.Equal(["f1"], valid.CitedFactIds);

        // 6. Chặn đảo ngược phủ định ("không" không có trong dữ kiện gốc)
        var negated = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu và Bông không cùng vẽ bức tranh mặt trời ở lớp học.", ["f1"])]),
            [fEvent], [fUnheard], "", "Miu có vẽ tranh không?");
        Assert.False(negated.IsValid);
        Assert.Equal("UNSUPPORTED_NEGATION", negated.FailureReason);

        // 7. Chặn thay nhân vật bịa đặt ngay ở đầu câu
        var replacedSubject = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Minh cùng vẽ bức tranh mặt trời ở lớp học.", ["f1"])]),
            [fEvent], [fUnheard], "", "Ai vẽ tranh?");
        Assert.False(replacedSubject.IsValid);
        Assert.Equal("UNSUPPORTED_CHARACTER_OR_ENTITY", replacedSubject.FailureReason);

        // 8. Chặn tự nối thêm chi tiết bịa đặt trên dữ kiện Cause
        var fCause = new StorytellingFactState(
            "f3", StorytellingFactCategories.Cause, "Vì sao Miu buồn",
            "Miu buồn vì làm gãy cây bút màu vàng.",
            ["Miu", "buồn", "bút màu vàng"], [10],
            new Dictionary<int, string> { [10] = "H1" }, true, 1, DateTime.UtcNow);
        var addedCauseDetail = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Miu buồn vì làm gãy cây bút màu vàng và bị mắng.", ["f3"])]),
            [fCause], [fUnheard], "", "Vì sao Miu buồn?");
        Assert.False(addedCauseDetail.IsValid);

        // 9. Diễn đạt lại tự nhiên tiếng Việt (viết hoa đầu câu "Bức...", khung "Bài học..." với dữ kiện Lesson) được chấp nhận
        var fEffect = new StorytellingFactState(
            "f8", StorytellingFactCategories.Effect, "Bức tranh lem luốc",
            "Hành động cố chấp gạch mạnh của Bút Chì Nhỏ để che giấu lỗi đã khiến trang giấy bị lem luốc, rối rắm và bức tranh trở thành một mớ hỗn độn.",
            ["lem luốc", "rối rắm"], [10],
            new Dictionary<int, string> { [10] = "H1" }, true, 1, DateTime.UtcNow);
        var naturalCause = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Bức tranh ngôi nhà trên trang vở bị lem luốc và rối rắm vì Bút Chì Nhỏ cố chấp gạch mạnh để che giấu lỗi.", ["f8"])]),
            [fEffect], [fUnheard], "cô bé tô màu ngôi nhà dưới nắng chiều có cầu vồng", "Vì sao bức tranh ngôi nhà bị lem luốc?",
            normalizedHeardStoryText: "bài tập vẽ ngôi nhà mơ ước trên trang vở ô ly");
        Assert.True(naturalCause.IsValid, naturalCause.FailureReason);

        var fLesson = new StorytellingFactState(
            "f15", StorytellingFactCategories.Lesson, "Giá trị của sự hợp tác",
            "Câu chuyện dạy chúng ta rằng mỗi người đều có giá trị riêng và tài năng chỉ thực sự tỏa sáng khi biết sẻ chia, khiêm nhường và hợp tác cùng bạn bè.",
            ["hợp tác", "khiêm nhường", "sẻ chia"], [12],
            new Dictionary<int, string> { [12] = "H3" }, true, 1, DateTime.UtcNow);
        var naturalLesson = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft("ANSWERED", [new("Bài học của câu chuyện là mỗi người đều có giá trị riêng và tài năng chỉ thực sự tỏa sáng khi biết sẻ chia, khiêm nhường và hợp tác cùng bạn bè nhé.", ["f15"])]),
            [fLesson], [], "", "Bài học là gì?");
        Assert.True(naturalLesson.IsValid, naturalLesson.FailureReason);
    }

    [Fact]
    public async Task UncertainClaimVerifier_FallsBack_AndTheSpeechStartedEarlyIsDropped()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn Miu buồn"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng.", ["f2"])]));
        // Giọng được tạo cùng lúc với bước kiểm tra để bé đỡ chờ; câu không qua kiểm tra thì phải huỷ và không tới bé.
        var speech = CancellationToken.None;
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken token) => { speech = token; return new TaskCompletionSource<GeneratedMedia>().Task; });
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClaimVerificationResult?)null); // Không chắc chắn -> fail closed!

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-uncertain",
            TurnId = "turn-uncertain",
            Initiator = StorytellingInitiators.Child,
            PackageRevision = 3,
            SceneId = scene1.Id,
            SegmentId = seg1.Id,
            PlaybackTimeMs = 1500,
            Audio = [1, 2, 3]
        });

        Assert.True(res.IsFallback);
        Assert.DoesNotContain("gãy cây bút", res.ResponseText);
        Assert.DoesNotContain("data:", res.ResponseAudioUrl ?? "");
        Assert.True(speech.IsCancellationRequested);
    }

    [Fact]
    public async Task OutOfStoryQuestion_AndTtsTimeout_AndRevisionChangeMidTurn_UseApprovedFallback()
    {
        var (session, scene1, seg1, _, _, pack) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("hôm nay ăn món gì ngon"));

        // 1. Out of story
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []));
        var sut = BuildSut();
        var outOfStory = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-oos", TurnId = "turn-oos", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        });
        Assert.True(outOfStory.IsFallback);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // 2. TTS failure -> approved fallback
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "ok"));
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TransientMediaGenerationException("TTS_TIMEOUT"));
        var ttsFail = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-tts-fail", TurnId = "turn-tts-fail", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        });
        Assert.True(ttsFail.IsFallback);
        Assert.Equal(StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackNoAnswer), ttsFail.ResponseText);

        // 3. Revision changes before TTS -> throws STALE_STORYTELLING_PACKAGE without calling TTS or returning old fallback audio
        _tts.Invocations.Clear();
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([0x52, 0x49, 0x46, 0x46, 0x01, 0x02], "audio/wav", new Dictionary<string, string>()));
        var calls = 0;
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 1 ? pack : pack with { PackageRevision = 4 });
        var revChangedErr = await Assert.ThrowsAsync<ConflictException>(() => sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-rev", TurnId = "turn-rev", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        }));
        Assert.Equal("STALE_STORYTELLING_PACKAGE", revChangedErr.Message);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // 3b. Revision changes during TTS -> throws STALE_STORYTELLING_PACKAGE and drops synthesized + old fallback audio
        var postTtsCalls = 0;
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++postTtsCalls <= 2 ? pack : pack with { PackageRevision = 4 });
        var postTtsRevErr = await Assert.ThrowsAsync<ConflictException>(() => sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-rev-post-tts", TurnId = "turn-rev-post-tts", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        }));
        Assert.Equal("STALE_STORYTELLING_PACKAGE", postTtsRevErr.Message);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);

        // 4. Package becomes unapproved/invalidated mid-turn -> throws STALE_STORYTELLING_PACKAGE and drops stale audio
        var invalidCalls = 0;
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++invalidCalls == 1 ? pack : null);
        var staleErr = await Assert.ThrowsAsync<ConflictException>(() => sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-invalid", TurnId = "turn-invalid", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        }));
        Assert.Equal("STALE_STORYTELLING_PACKAGE", staleErr.Message);
    }

    [Fact]
    public async Task GroundedSpeechSynthesizer_IsPreferredOverGeneralTtsProvider()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn Miu lại thấy buồn"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng khi đang vẽ nhé.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var directSynth = new Mock<IStorytellingSpeechSynthesizer>();
        directSynth.Setup(s => s.SynthesizeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([0x49, 0x44, 0x33, 0x03], "audio/mpeg", new Dictionary<string, string>()));

        var sut = new ChildStorytellingService(
            _h.UnitOfWork.Object, _recognizer.Object, _turnGuard, _signer.Object,
            new StorytellingConversationOptions { Enabled = true },
            _packages.Object, null, _limiter.Object, _consent.Object,
            new MediaGenerationOptions { EnableAiIntentFallback = true },
            _composer.Object, _verifier.Object, _tts.Object, _audioGate.Object, directSynth.Object);

        var res = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-direct-tts", TurnId = "turn-direct-tts", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        });

        Assert.Equal("grounded_ai", res.AnswerSource);
        Assert.StartsWith("data:audio/mpeg;base64,", res.ResponseAudioUrl);
        directSynth.Verify(s => s.SynthesizeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PermissionRevokedDuringTts_ThrowsForbiddenAndDropsAudio()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn Miu buồn"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "ok"));
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((_, _) =>
            {
                // Phụ huynh tắt quyền giọng nói trong lúc TTS đang chạy.
                _h.Policies[0].VoiceAnswersEnabled = false;
                return Task.FromResult(new GeneratedMedia([0x52, 0x49, 0x46, 0x46, 0x01, 0x02], "audio/wav", new Dictionary<string, string>()));
            });

        await Assert.ThrowsAsync<ForbiddenException>(() => BuildSut().InteractVoiceAsync(
            ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt-revoke", TurnId = "turn-revoke", Initiator = StorytellingInitiators.Child,
                PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
            }));
    }

    [Fact]
    public async Task FastCommand_RepeatAndSlowDown_StayFastWithoutCallingGeminiOrTts()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("kể chậm lại"));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-slow", TurnId = "turn-slow", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500,
            CurrentPlaybackRate = 1.0, Audio = [1, 2]
        });

        Assert.Equal(StorytellingActions.SetPlaybackRate, res.Action);
        Assert.Equal(0.85, res.PlaybackRate);
        _composer.Verify(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _tts.Verify(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PackageService_FactSuggestApproveStalenessAndConfirmFlow()
    {
        const int creatorId = 7;
        const int storyId = 70;
        const int versionId = 700;

        var users = new List<UserAccount>
        {
            new() { Id = creatorId, Role = UserRole.ContentCreator, Status = AccountStatus.Active, Email = "creator@test.local" }
        };
        var stories = new List<Story>
        {
            new() { Id = storyId, AuthorUserId = creatorId, Scope = StoryScope.Creator, Status = StoryStatus.MediaReview, Title = "Bức Tranh Tình Bạn" }
        };
        var versions = new List<StoryVersion>
        {
            new() { Id = versionId, StoryId = storyId, IsCurrent = true, Title = "Bức Tranh Tình Bạn", Lesson = "Biết sẻ chia làm tình bạn thêm đẹp." }
        };
        var scenes = new List<StoryScene>
        {
            new() { Id = 1, StoryVersionId = versionId, SceneIndex = 0, SceneText = "Miu làm gãy cây bút màu vàng nên rất buồn." },
            new() { Id = 2, StoryVersionId = versionId, SceneIndex = 1, SceneText = "Bông chia hộp bút màu cho Miu để cùng vẽ mặt trời." }
        };
        var segments = new List<StorySegment>
        {
            new() { Id = 101, StorySceneId = 1, SegmentOrder = 0, TextContent = scenes[0].SceneText },
            new() { Id = 102, StorySceneId = 2, SegmentOrder = 0, TextContent = scenes[1].SceneText }
        };
        var ops = new List<StoryAuthoringOperation>();
        var interactions = new List<ListeningInteraction>();
        var modItems = new List<ModerationItem>();

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.Repository<UserAccount>()).Returns(RepoFor(users));
        uow.Setup(u => u.Repository<Story>()).Returns(RepoFor(stories));
        uow.Setup(u => u.Repository<StoryVersion>()).Returns(RepoFor(versions));
        uow.Setup(u => u.Repository<StoryScene>()).Returns(RepoFor(scenes));
        uow.Setup(u => u.Repository<StorySegment>()).Returns(RepoFor(segments));
        uow.Setup(u => u.Repository<StoryAuthoringOperation>()).Returns(RepoFor(ops));
        uow.Setup(u => u.Repository<ListeningInteraction>()).Returns(RepoFor(interactions));
        uow.Setup(u => u.Repository<ModerationItem>()).Returns(RepoFor(modItems));

        var storage = new Mock<IMediaStorage>();
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, Stream _, string _, CancellationToken _) => path);
        storage.Setup(s => s.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, TimeSpan _, CancellationToken _) => $"https://signed.test/{path}");

        var factAuthor = new Mock<IStorytellingFactAuthor>();
        factAuthor.Setup(a => a.SuggestAsync(It.IsAny<StorytellingFactExtractionBrief>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new AuthoredStorytellingFact("Cause", "Vì sao Miu buồn", "Miu buồn vì làm gãy cây bút màu vàng.", ["Miu", "buồn"], [101]),
                new AuthoredStorytellingFact("Lesson", "Bài học sẻ chia", "Biết sẻ chia hộp bút màu giúp tình bạn thêm đẹp.", ["sẻ chia", "bài học"], [102]),
                new AuthoredStorytellingFact("Event", "Đoạn không tồn tại", "Dữ kiện giả", ["giả"], [9999])
            ]);

        var svc = new StorytellingPackageService(
            uow.Object, _tts.Object, _audioGate.Object,
            new MediaGenerationOptions { EnableStorytellingAudio = true },
            storage.Object, NullLogger<StorytellingPackageService>.Instance,
            factAuthor: factAuthor.Object);

        // 1. Tạo gói lời thoại trước
        var generated = await svc.GenerateAsync(creatorId, storyId);
        Assert.True(generated.CanConfirm);

        // 2. Gemini đề xuất dữ kiện: lọc bỏ segmentId không hợp lệ, các dữ kiện hợp lệ ở trạng thái chưa duyệt -> chưa cho xác nhận gói
        var suggested = await svc.SuggestFactsAsync(creatorId, storyId);
        Assert.Equal(2, suggested.Facts!.Count);
        Assert.All(suggested.Facts!, f => Assert.False(f.IsApproved));
        Assert.False(suggested.CanConfirm);

        // 3. Duyệt từng dữ kiện
        var afterFirst = await svc.SetFactApprovalAsync(creatorId, storyId, suggested.Facts[0].FactId, new(true));
        Assert.False(afterFirst.CanConfirm);
        var afterSecond = await svc.SetFactApprovalAsync(creatorId, storyId, suggested.Facts[1].FactId, new(true));
        Assert.True(afterSecond.CanConfirm);

        // 4. Đổi nội dung đoạn truyện làm căn cứ -> dữ kiện bị ảnh hưởng mất SourceMatches, không duyệt/xác nhận được
        segments[0].TextContent = "Miu làm rơi hộp màu xuống sân nên lo lắng.";
        var afterStoryEdit = await svc.GetAsync(creatorId, storyId);
        Assert.False(afterStoryEdit.Facts![0].SourceMatches);
        Assert.False(afterStoryEdit.Facts[0].IsApproved);
        Assert.True(afterStoryEdit.Facts[1].SourceMatches);
        Assert.False(afterStoryEdit.CanConfirm);

        await Assert.ThrowsAsync<ConflictException>(() =>
            svc.SetFactApprovalAsync(creatorId, storyId, afterStoryEdit.Facts[0].FactId, new(true)));

        // 5. Cập nhật lại dữ kiện theo nội dung mới rồi duyệt lại và xác nhận gói
        var updated = await svc.UpdateFactAsync(creatorId, storyId, afterStoryEdit.Facts[0].FactId,
            new("Cause", "Vì sao Miu lo lắng", "Miu lo lắng vì làm rơi hộp màu xuống sân.", ["Miu", "lo lắng"], [101]));
        Assert.True(updated.Facts![0].SourceMatches);
        Assert.False(updated.Facts[0].IsApproved);

        var reapproved = await svc.SetFactApprovalAsync(creatorId, storyId, updated.Facts[0].FactId, new(true));
        Assert.True(reapproved.CanConfirm);

        var confirmed = await svc.ConfirmAsync(creatorId, storyId, new(versionId, reapproved.PackageRevision));
        Assert.True(confirmed.IsConfirmed);

        var loaded = await svc.LoadApprovedForVersionAsync(storyId, versionId);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Facts!.Count);

        // 6. Nếu đoạn truyện đổi sau khi đã xác nhận -> LoadApprovedForVersionAsync từ chối dùng bản cũ
        //    VÀ gói tự mở lại trạng thái nháp để Creator sửa dữ kiện, duyệt lại và xác nhận lại (không bị khóa chết).
        segments[1].TextContent = "Bông tặng hộp bút màu mới để cùng Miu hoàn thiện bức tranh tình bạn.";
        Assert.Null(await svc.LoadApprovedForVersionAsync(storyId, versionId));

        var reopened = await svc.GetAsync(creatorId, storyId);
        Assert.False(reopened.IsConfirmed);
        Assert.False(reopened.CanConfirm);
        Assert.False(reopened.Facts![1].SourceMatches);
        Assert.False(reopened.Facts[1].IsApproved);

        var fixedFact = await svc.UpdateFactAsync(creatorId, storyId, reopened.Facts[1].FactId,
            new("Lesson", "Bài học tặng màu", "Bông tặng hộp bút màu mới để cùng Miu hoàn thiện bức tranh tình bạn.", ["tặng màu", "tình bạn"], [102]));
        Assert.True(fixedFact.Facts![1].SourceMatches);

        var reapprovedAfterConfirm = await svc.SetFactApprovalAsync(creatorId, storyId, fixedFact.Facts[1].FactId, new(true));
        Assert.True(reapprovedAfterConfirm.CanConfirm);

        var reconfirmed = await svc.ConfirmAsync(creatorId, storyId, new(versionId, reapprovedAfterConfirm.PackageRevision));
        Assert.True(reconfirmed.IsConfirmed);
        Assert.True(reconfirmed.PackageRevision > confirmed.PackageRevision);

        var reloaded = await svc.LoadApprovedForVersionAsync(storyId, versionId);
        Assert.NotNull(reloaded);
        Assert.Equal(reconfirmed.PackageRevision, reloaded!.PackageRevision);
    }

    [Fact]
    public async Task CausalAndLessonQuestionsContainingHeardVocab_AreNotHijackedByDictionaryDefinition()
    {
        var (session, scene1, seg1, scene2, seg2, _) = SeedFriendshipPaintingStory();
        _h.Vocabulary.Add(new StoryVocabulary
        {
            Id = 701,
            StoryVersionId = ReadingHarness.Version,
            Term = "buồn",
            Definition = "Cảm giác không vui khi có chuyện đáng tiếc."
        });
        _h.Vocabulary.Add(new StoryVocabulary
        {
            Id = 702,
            StoryVersionId = ReadingHarness.Version,
            Term = "sẻ chia",
            Definition = "Cùng chia sẻ với người khác."
        });
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        // 1. Causal question containing a heard vocab term ("buồn") must route to grounded AI, NOT return dictionary definition.
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn Miu lại buồn"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì Miu làm gãy cây bút màu vàng khi đang vẽ.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var sut = BuildSut();
        var causal = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-causal-vocab", TurnId = "turn-causal-vocab", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 2000, Audio = [1, 2]
        });
        Assert.Equal("grounded_ai", causal.AnswerSource);
        Assert.Equal(["f2"], causal.CitedFactIds);
        Assert.DoesNotContain("Cảm giác không vui", causal.ResponseText);

        // 2. Direct vocabulary question ("từ buồn có nghĩa là gì") STILL returns the vocabulary definition.
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("từ buồn có nghĩa là gì"));
        var directVocab = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-direct-vocab", TurnId = "turn-direct-vocab", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 2000, Audio = [1, 2]
        });
        Assert.False(directVocab.IsFallback);
        Assert.Contains("buồn: Cảm giác không vui", directVocab.ResponseText);

        // 3. Lesson question containing a heard vocab term ("bài học về sự sẻ chia là gì") after listening routes to Lesson fact.
        MarkSegmentListened(session, scene2, seg2, playedFull: true);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("bài học về sự sẻ chia là gì"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Bài học của câu chuyện là biết sẻ chia sẽ làm tình bạn thêm đẹp.", ["f3"])]));
        var lessonWithVocab = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-lesson-vocab", TurnId = "turn-lesson-vocab", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene2.Id, SegmentId = seg2.Id, PlaybackTimeMs = 3000, Audio = [1, 2]
        });
        Assert.Equal("grounded_ai", lessonWithVocab.AnswerSource);
        Assert.Equal(["f3"], lessonWithVocab.CitedFactIds);
    }

    [Fact]
    public async Task NaturalLessonPhrasing_DayChungTaDieuGi_BlocksBeforeFinalSceneAndBoostsAfter()
    {
        var (session, scene1, seg1, scene2, seg2, pack) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        // Before listening to scene 2: "Câu chuyện này dạy chúng ta điều gì?" must be blocked as FUTURE_SPOILER without calling Gemini.
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("câu chuyện này dạy chúng ta điều gì"));

        var sut = BuildSut();
        var before = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-teach-before", TurnId = "turn-teach-before", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500, Audio = [1, 2]
        });
        Assert.True(before.IsFallback);
        Assert.Equal(StorytellingIntents.FutureSpoiler, before.ResolvedIntent);
        _composer.Verify(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()), Times.Never);

        // After listening to scene 2: selector must rank Lesson fact first.
        var selAfter = StorytellingFactSelector.Select(
            pack.Facts, new HashSet<int> { seg1.Id, seg2.Id }, "câu chuyện này dạy chúng ta điều gì", StorytellingIntents.Unknown);
        Assert.False(selAfter.TargetsUnheardFact);
        Assert.Equal("f3", selAfter.SelectedHeardFacts[0].FactId);
    }

    [Fact]
    public async Task MidTurnRevisionChangeOrPermissionRevocation_DuringFallbackOrTtsTimeout_NeverReturnsOldFallbackAudio()
    {
        var (session, scene1, seg1, _, _, pack) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("hôm nay ăn món gì"));

        var sut = BuildSut();

        // 1. Package revision changes while Composer runs and Composer returns OUT_OF_STORY -> must throw 409, not return old rev=3 fallback audio.
        var calls = 0;
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 1 ? pack : pack with { PackageRevision = 4 });
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []));

        var revErr = await Assert.ThrowsAsync<ConflictException>(() => sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-rev-oos", TurnId = "turn-rev-oos", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        }));
        Assert.Equal("STALE_STORYTELLING_PACKAGE", revErr.Message);

        // 2. Voice permission revoked while TTS times out -> must throw 403 ForbiddenException, not return fallback audio.
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pack);
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "ok"));
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((_, _) =>
            {
                _h.Policies[0].VoiceAnswersEnabled = false;
                throw new OperationCanceledException("tts timeout");
            });

        await Assert.ThrowsAsync<ForbiddenException>(() => sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-revoke-tts-timeout", TurnId = "turn-revoke-tts-timeout", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        }));
    }

    [Fact]
    public async Task TrueStoryDetailThatAnswersADifferentQuestion_IsNotDelivered()
    {
        var (session, scene, segment, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene, segment);
        const string question = "Miu và Bông vẽ ở đâu?";
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words(question));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu làm gãy cây bút màu vàng.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(request => request.Question == question),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "wrong question"));

        var reply = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-wrong-question", TurnId = "turn-wrong-question", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene.Id, SegmentId = segment.Id, Audio = [1, 2]
        });

        Assert.True(reply.IsFallback);
        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(request => request.Question == question),
            It.IsAny<CancellationToken>()), Times.Once);
        var log = Assert.Single(_h.Telemetry, t => t.EventType == TelemetryEventType.StorytellingTurn);
        Assert.Contains("rejected:wrong question", log.EventPayload);
        Assert.DoesNotContain(question, log.EventPayload);
    }

    [Fact]
    public async Task Verifier_StripsInlineCitationTagsBeforeClaimVerifierAndTts()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn Miu lại buồn"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu buồn vì làm gãy cây bút màu vàng [f2].", ["f2"])]));

        ClaimVerificationRequest? capturedVerify = null;
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ClaimVerificationRequest, CancellationToken>((req, _) => capturedVerify = req)
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-inline-tag", TurnId = "turn-inline-tag", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500, Audio = [1, 2]
        });

        Assert.Equal("grounded_ai", res.AnswerSource);
        Assert.DoesNotContain("f2", res.ResponseText, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(capturedVerify);
        Assert.Equal("vì sao bạn Miu lại buồn", capturedVerify!.Question);
        Assert.DoesNotContain("[f2]", capturedVerify!.Claims[0].Text, StringComparison.OrdinalIgnoreCase);
        _tts.Verify(t => t.GenerateAsync(It.Is<string>(s => !s.Contains("f2", StringComparison.OrdinalIgnoreCase)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void FactSelector_CharacterActionKhuyenNhacNho_DoesNotFalseTriggerLessonSpoiler()
    {
        var (_, _, seg1, _, seg2, pack) = SeedFriendshipPaintingStory();
        var heardIds = new HashSet<int> { seg1.Id };
        var facts = new[]
        {
            pack.Facts![0], // seg1 character
            pack.Facts![2]  // seg2 lesson
        };

        var sel1 = StorytellingFactSelector.Select(facts, heardIds, "Tẩy Trắng khuyên Bút Chì điều gì?", StorytellingIntents.Unknown);
        var sel2 = StorytellingFactSelector.Select(facts, heardIds, "Bút Chì có nhắc nhở bạn câu nào không?", StorytellingIntents.Unknown);

        Assert.False(sel1.TargetsUnheardFact);
        Assert.False(sel2.TargetsUnheardFact);
    }

    [Fact]
    public void FactSelector_HeardStoryTextMatch_DoesNotFalseTriggerUnheardSpoiler()
    {
        var heardFact = new StorytellingFactState(
            "f1", StorytellingFactCategories.Event, "Giờ chơi ngoài sân",
            "Trong lớp giờ chơi rộn rã vừa bắt đầu.",
            ["giờ chơi", "rộn rã"], [1],
            new Dictionary<int, string>(), IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");
        var futureFact = new StorytellingFactState(
            "f2", StorytellingFactCategories.Event, "Cô bé vẽ tiếp",
            "Cô bé mang bức tranh lên bàn học.",
            ["cô bé", "bức tranh", "bàn học"], [2],
            new Dictionary<int, string>(), IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");

        var heardText = StorytellingIntentResolver.NormalizeText("Cô bé đang vui chơi ở ngoài sân trong giờ chơi rộn rã.");
        var futureText = StorytellingIntentResolver.NormalizeText("Bức tranh cuối cùng được đặt lên bàn học.");

        var sel = StorytellingFactSelector.Select(
            [heardFact, futureFact],
            new HashSet<int> { 1 },
            "Cô bé đang làm gì ở ngoài sân trước khi vào?",
            StorytellingIntents.Unknown,
            normalizedHeardStory: heardText,
            normalizedFutureStory: futureText);

        Assert.False(sel.TargetsUnheardFact);
    }

    [Fact]
    public void FactSelector_UnheardActionWithHeardCharacters_DetectsFutureSpoiler()
    {
        var heardFact = new StorytellingFactState(
            "f1", StorytellingFactCategories.Character, "Bút Chì Nhỏ và Quyển Vở",
            "Bút Chì Nhỏ và Quyển Vở là hai người bạn.",
            ["bút chì nhỏ", "quyển vở"], [1],
            new Dictionary<int, string>(), IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");
        var futureFact = new StorytellingFactState(
            "f2", StorytellingFactCategories.Event, "Thước Kẻ Vàng xuất hiện",
            "Thước Kẻ Vàng khuyên cả nhóm đoàn kết. Bức tranh cuối cùng rất đẹp.",
            ["thước kẻ vàng", "bức tranh cuối cùng", "đoàn kết"], [2],
            new Dictionary<int, string>(), IsApproved: true, ApprovedByUserId: 1, ApprovedAt: DateTime.UtcNow, Origin: "ai");

        var heardText = StorytellingIntentResolver.NormalizeText("Bút Chì Nhỏ và Quyển Vở cãi nhau trên bàn.");
        var futureText = StorytellingIntentResolver.NormalizeText("Thước Kẻ Vàng đến hòa giải và bức tranh cuối cùng hoàn thành rất đẹp.");

        var selEnd = StorytellingFactSelector.Select(
            [heardFact, futureFact], new HashSet<int> { 1 },
            "Bức tranh cuối cùng có đẹp không?", StorytellingIntents.Unknown,
            normalizedHeardStory: heardText, normalizedFutureStory: futureText);
        var selFutureEntity = StorytellingFactSelector.Select(
            [heardFact, futureFact], new HashSet<int> { 1 },
            "Bút Chì Nhỏ có nói chuyện với Thước Kẻ Vàng không?", StorytellingIntents.Unknown,
            normalizedHeardStory: heardText, normalizedFutureStory: futureText);

        Assert.True(selEnd.TargetsUnheardFact);
        Assert.True(selFutureEntity.TargetsUnheardFact);
    }

    [Fact]
    public async Task GroundedAnswer_VerbatimHeardSentencesOnly_AnswersAndPassesVerifier()
    {
        var (session, scene1, seg1, _, _, pack) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pack with { Facts = [] });

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Miu và Bông làm gì ở lớp học"));

        GroundedAnswerRequest? capturedReq = null;
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GroundedAnswerRequest, CancellationToken>((req, _) => capturedReq = req)
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu và Bông cùng vẽ bức tranh tình bạn ở lớp học.", ["s1"])]));

        ClaimVerificationRequest? capturedVerify = null;
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ClaimVerificationRequest, CancellationToken>((req, _) => capturedVerify = req)
            .ReturnsAsync(new ClaimVerificationResult(true, "supported by s1"));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-verbatim-only", TurnId = "turn-verbatim-only", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500, Audio = [1, 2]
        });

        Assert.Equal("grounded_ai", res.AnswerSource);
        Assert.Contains("Miu và Bông", res.ResponseText);
        Assert.NotNull(capturedReq);
        Assert.NotNull(capturedReq!.HeardSentences);
        Assert.Contains(capturedReq.HeardSentences!, s => s.SentenceId == "s1");
        Assert.NotNull(capturedVerify);
        Assert.NotNull(capturedVerify!.HeardSentences);
        Assert.Contains(capturedVerify.HeardSentences!, s => s.SentenceId == "s1");
    }

    [Fact]
    public void Verifier_UsesHeardAntecedentOnlyWhenIndependentVerificationIsAvailable()
    {
        var draft = new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
            [new GroundedAnswerClaim("Tẩy Trắng giúp Bút Chì.", ["s2"])]);
        GroundedSentenceInput[] heard = [new("s1", 0, "Tẩy Trắng chạy đến."), new("s2", 0, "Cậu giúp Bút Chì.")];

        var withoutVerifier = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            draft, [], [], "", "", heardSentences: heard);
        Assert.Equal("UNSUPPORTED_CHARACTER_OR_ENTITY", withoutVerifier.FailureReason);

        var forIndependentVerification = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            draft, [], [], "", "", heardSentences: heard, allowAntecedentContext: true);
        Assert.True(forIndependentVerification.IsValid);
        Assert.Contains("s1", forIndependentVerification.VerifiedClaims!.Single().FactIds);
    }

    [Fact]
    public void Verifier_FindsTheNameSeveralSentencesBack_AndHandsOverEverythingInBetween()
    {
        GroundedSentenceInput[] heard =
        [
            new("s1", 0, "Bút Chì mở cửa."), new("s2", 0, "Cậu nhìn ra vườn."), new("s3", 0, "Trời đầy sao."), new("s4", 0, "Cậu mỉm cười rạng rỡ."),
            new("s5", 2, "Cậu ngủ say.")
        ];
        GroundedVerificationResult Verify(string text, string cited) => StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim(text, [cited])]),
            [], [], "", "", heardSentences: heard, allowAntecedentContext: true);

        var named = Verify("Bút Chì mỉm cười rạng rỡ.", "s4");
        Assert.True(named.IsValid);
        Assert.Equal(["s1", "s2", "s3", "s4"], named.VerifiedClaims!.Single().FactIds.Order());

        Assert.Equal("UNSUPPORTED_CHARACTER_OR_ENTITY", Verify("Tẩy Trắng mỉm cười rạng rỡ.", "s4").FailureReason);
        // Chữ không có trong cả đoạn thì không được nhận.
        Assert.Equal("INSUFFICIENT_CLAIM_GROUNDING", Verify("Bút Chì mỉm cười rồi nướng bánh quy thơm.", "s4").FailureReason);
        // Tên chỉ có ở cảnh xa phía trước thì không đoán.
        Assert.Equal("UNSUPPORTED_CHARACTER_OR_ENTITY", Verify("Bút Chì ngủ say.", "s5").FailureReason);
    }

    [Fact]
    public void Verifier_DropsOnlyALaterClaimWithAnUnsureCause_AndNeverALeadingOne()
    {
        GroundedSentenceInput[] heard = [new("s1", 0, "Hiệp Sĩ phun bọt trắng."), new("s2", 0, "Lũ sâu trượt ngã.")];
        GroundedVerificationResult Verify(params GroundedAnswerClaim[] claims) => StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, claims), [], [], "", "hiệp sĩ đánh lũ sâu thế nào",
            heardSentences: heard, allowAntecedentContext: true);
        var sure = new GroundedAnswerClaim("Hiệp Sĩ phun bọt trắng.", ["s1"]);
        var unsure = new GroundedAnswerClaim("Bọt trắng khiến lũ sâu trượt ngã.", ["s2"]);

        Assert.Equal("Hiệp Sĩ phun bọt trắng.", Verify(sure, unsure).VerifiedText);
        Assert.Equal("UNSUPPORTED_CAUSE", Verify(unsure).FailureReason);
    }

    [Fact]
    public void Verifier_LeavesTheCauseToTheIndependentCheck_OnlyWhenTheChildAsksWhy()
    {
        var draft = new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
            [new GroundedAnswerClaim("Đuôi Đom Đóm sáng trở lại vì cậu chạm khẽ giọt sương.", ["s1", "s2"])]);
        GroundedSentenceInput[] heard = [new("s1", 0, "Đom Đóm chạm khẽ vào giọt nước."), new("s2", 0, "Chiếc đuôi bừng sáng trở lại.")];

        Assert.Equal("UNSUPPORTED_CAUSE", StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            draft, [], [], "", "", heardSentences: heard, allowAntecedentContext: true).FailureReason);
        Assert.True(StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            draft, [], [], "", "", heardSentences: heard, allowAntecedentContext: true, causeIsCheckedLater: true).IsValid);
    }

    [Fact]
    public async Task GroundedAnswer_VerbatimSentence_StillBlocksAddedHallucinatedEntityAndNegation()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Miu vẽ với ai"));

        // 1. Hallucinated entity not in verbatim s1
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu và Thỏ Trắng cùng vẽ bức tranh tình bạn ở lớp học.", ["s1"])]));

        var resEntity = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-verbatim-entity", TurnId = "turn-verbatim-entity", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500, Audio = [1, 2]
        });
        Assert.NotEqual("grounded_ai", resEntity.AnswerSource);

        // 2. Negation contradicting verbatim s2 ("làm gãy" vs "không làm gãy")
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(
                GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu không làm gãy cây bút màu vàng.", ["s2"])]));

        var resNeg = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-verbatim-neg", TurnId = "turn-verbatim-neg", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1600, Audio = [1, 2]
        });
        Assert.NotEqual("grounded_ai", resNeg.AnswerSource);
    }

    [Fact]
    public async Task GroundedFallback_AfterInsufficientFacts_DoesNotPickGenericSceneExplain()
    {
        var (session, scene1, seg1, _, _, pack) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        var explainItem = new StorytellingPackageItemState(
            "s1-explain", scene1.Id, scene1.SceneIndex, null, StorytellingAudioCatalog.Explain,
            StorytellingAudioCatalog.KindResponse, StorytellingIntents.Explain, null,
            "Đoạn này kể Miu và Bông bắt đầu vẽ tranh.", null, null,
            StorytellingAudioCatalog.ComputeSourceTextHash(scene1.SceneText),
            "Ready", "storytelling/0-explain.wav", "audio/wav", null);
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pack with { Items = pack.Items.Append(explainItem).ToList() });

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("hôm đó ngoài trời có tuyết rơi không"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []));

        var res = await BuildSut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-no-generic-explain", TurnId = "turn-no-generic-explain", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500, Audio = [1, 2]
        });

        Assert.True(res.IsFallback);
        Assert.DoesNotContain("Đoạn này kể", res.ResponseText);
    }

    [Fact]
    public async Task FollowUpQuestion_PassesSanitizedPreviousTurnsToComposer_NotToClaimVerifier_AndNeverLogsUtterance()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);

        var composerRequests = new List<GroundedAnswerRequest>();
        var verifierRequests = new List<ClaimVerificationRequest>();
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GroundedAnswerRequest, CancellationToken>((req, _) => composerRequests.Add(req))
            .ReturnsAsync(() => composerRequests.Count == 1
                ? new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                    [new GroundedAnswerClaim("Miu và Bông cùng vẽ bức tranh tình bạn ở lớp học.", ["f1"])])
                : new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                    [new GroundedAnswerClaim("Miu làm gãy cây bút màu vàng nên rất buồn.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ClaimVerificationRequest, CancellationToken>((req, _) => verifierRequests.Add(req))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        var sut = BuildSut();

        // Lượt 1
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Miu và Bông làm gì"));
        var res1 = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-fu-1", TurnId = "turn-fu-1", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        });
        Assert.Equal("grounded_ai", res1.AnswerSource);

        // Lượt 2 (nối tiếp bằng đại từ)
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Vì sao bạn ấy lại buồn"));
        var res2 = await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-fu-2", TurnId = "turn-fu-2", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1200, Audio = [1, 2]
        });
        Assert.Equal("grounded_ai", res2.AnswerSource);

        Assert.Equal(2, composerRequests.Count);
        Assert.Null(composerRequests[0].RecentTurns);
        Assert.NotNull(composerRequests[1].RecentTurns);
        var turn = Assert.Single(composerRequests[1].RecentTurns!);
        Assert.Equal("Miu và Bông làm gì", turn.ChildUtterance);
        Assert.Equal("Miu và Bông cùng vẽ bức tranh tình bạn ở lớp học.", turn.NarratorReply);

        Assert.Null(typeof(ClaimVerificationRequest).GetProperty("RecentTurns"));
        Assert.Equal(2, verifierRequests.Count);

        // Tuyệt đối không ghi transcript hoặc câu trả lời vào TelemetryLog.
        var logs = _h.Telemetry.Where(t => t.EventType == TelemetryEventType.StorytellingTurn).ToList();
        Assert.Equal(2, logs.Count);
        foreach (var log in logs)
        {
            Assert.DoesNotContain("Miu và Bông", log.EventPayload);
            Assert.DoesNotContain("bạn ấy", log.EventPayload);
            Assert.DoesNotContain("cây bút màu vàng", log.EventPayload);
        }
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData(2, 2)]
    [InlineData(10, 10)]
    public async Task FollowUpMemory_UsesTheNumberOfTurnsTheAdminSet(int? setting, int expected)
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        for (var turn = 1; turn <= 10; turn++)
            _sessionMemory.RecordTurn(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3, $"Miu làm gì {turn}", $"Miu vẽ tranh {turn}.");
        GroundedAnswerRequest? sent = null;
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GroundedAnswerRequest, CancellationToken>((request, _) => sent ??= request)
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu làm gãy cây bút màu vàng nên rất buồn.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Vì sao bạn ấy lại buồn"));

        await BuildSut(memoryTurns: setting).InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-size", TurnId = "turn-mem-size", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1200, Audio = [1, 2]
        });

        Assert.Equal(expected, sent!.RecentTurns!.Count);
        Assert.Equal("Miu làm gì 10", sent.RecentTurns[^1].ChildUtterance);
        // Lượt vừa xong cũng được ghi theo cùng giới hạn.
        Assert.Equal(expected, _sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3).Count);
    }

    [Fact]
    public async Task FollowUpMemory_DoesNotRecordFallbackCommandsOrSelfDisclosure_AndClearsOnStopOrConsentRevocation()
    {
        var (session, scene1, seg1, _, _, _) = SeedFriendshipPaintingStory();
        MarkSegmentListened(session, scene1, seg1, playedFull: true);
        var sut = BuildSut();

        // 1. Lượt hợp lệ được ghi vào bộ nhớ
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Miu làm gì"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu làm gãy cây bút màu vàng.", ["f2"])]));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "ok"));

        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-ok", TurnId = "turn-mem-ok", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1000, Audio = [1, 2]
        });
        Assert.Single(_sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3));

        // 2. Tự khai PII không được ghi
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("con tên là An và sống ở Hà Nội"));
        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-pii", TurnId = "turn-mem-pii", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1100, Audio = [1, 2]
        });
        Assert.Single(_sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3));

        // 3. Fallback / OUT_OF_STORY và lệnh Pause không được ghi
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("hôm nay ăn gì"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []));
        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-oos", TurnId = "turn-mem-oos", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1200, Audio = [1, 2]
        });
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("tạm dừng"));
        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-pause", TurnId = "turn-mem-pause", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1300, Audio = [1, 2]
        });
        Assert.Single(_sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3));

        // 4. Thu hồi AI consent làm sạch bộ nhớ ngay trong lượt kế tiếp
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("vì sao bạn ấy buồn"));
        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-noconsent", TurnId = "turn-mem-noconsent", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1400, Audio = [1, 2]
        });
        Assert.Empty(_sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3));

        // 5. Cấp lại quyền -> ghi lượt mới -> lệnh Stop xóa sạch
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("Miu làm gì"));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
                [new GroundedAnswerClaim("Miu làm gãy cây bút màu vàng.", ["f2"])]));
        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-ok2", TurnId = "turn-mem-ok2", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1500, Audio = [1, 2]
        });
        Assert.Single(_sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3));

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Words("con không muốn nghe nữa"));
        await sut.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt-mem-stop", TurnId = "turn-mem-stop", Initiator = StorytellingInitiators.Child,
            PackageRevision = 3, SceneId = scene1.Id, SegmentId = seg1.Id, PlaybackTimeMs = 1600, Audio = [1, 2]
        });
        Assert.Empty(_sessionMemory.GetRecentTurns(session.Id, ReadingHarness.Child, ReadingHarness.Version, 3));
    }

    private static IGenericRepository<T> RepoFor<T>(List<T> list) where T : BaseEntity
    {
        var repo = new Mock<IGenericRepository<T>>();
        repo.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object id, CancellationToken _) => list.FirstOrDefault(x => x.Id == Convert.ToInt32(id)));
        repo.Setup(r => r.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((System.Linq.Expressions.Expression<Func<T, bool>> predicate, string? _, CancellationToken _) =>
                list.Where(predicate.Compile()).ToList());
        repo.Setup(r => r.FirstOrDefaultAsync(It.IsAny<System.Linq.Expressions.Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((System.Linq.Expressions.Expression<Func<T, bool>> predicate, string? _, CancellationToken _) =>
                list.FirstOrDefault(predicate.Compile()));
        repo.Setup(r => r.ExistsAsync(It.IsAny<System.Linq.Expressions.Expression<Func<T, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((System.Linq.Expressions.Expression<Func<T, bool>> predicate, CancellationToken _) =>
                list.Any(predicate.Compile()));
        repo.Setup(r => r.AddAsync(It.IsAny<T>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((T entity, CancellationToken _) =>
            {
                if (entity.Id == 0) entity.Id = list.Count == 0 ? 1 : list.Max(x => x.Id) + 1;
                list.Add(entity);
                return entity;
            });
        repo.Setup(r => r.Update(It.IsAny<T>()));
        return repo.Object;
    }

    [Fact]
    public void ATooLongAnswer_KeepsTheFirstClaimAndItsEvidence()
    {
        var first = "Thỏ Trắng " + string.Join(' ', Enumerable.Repeat("ngắm trăng sáng", 12)) + ".";
        var second = "Thỏ Trắng " + string.Join(' ', Enumerable.Repeat("cầm đèn lồng", 13)) + ".";
        var draft = new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new(first, ["s1"]), new(second, ["s2"])]);
        GroundedSentenceInput[] heard = [new("s1", 0, first), new("s2", 0, second)];

        var checkedAnswer = StorytellingGroundedAnswerVerifier.VerifyDeterministic(draft, [], [], "", "thỏ trắng làm gì", "", heard, allowAntecedentContext: true);

        Assert.True(checkedAnswer.IsValid, checkedAnswer.FailureReason);
        Assert.Equal(first, checkedAnswer.VerifiedText);
        Assert.Equal(["s1"], checkedAnswer.CitedFactIds);
    }
}
