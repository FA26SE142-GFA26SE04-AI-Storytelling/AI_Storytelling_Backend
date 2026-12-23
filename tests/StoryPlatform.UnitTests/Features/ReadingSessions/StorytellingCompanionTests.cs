using System.Text.Json;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>Tale đồng hành cả câu chuyện: nghe bé kể lại rồi khen theo mức, đáp lời bé kể, trả lời cả sau khi truyện hết.</summary>
public class StorytellingCompanionTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly Mock<IStorytellingRetellAssessor> _assessor = new();
    private readonly Mock<IStorytellingGroundedAnswerComposer> _composer = new();
    private readonly Mock<IStorytellingAiDispatchLimiter> _limiter = new();
    private readonly Mock<IStorytellingAiConsent> _consent = new();
    private readonly Mock<ITtsProvider> _tts = new();
    private readonly SafetyPolicy _policy = new()
    {
        ChildProfileId = ReadingHarness.Child, VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
        StorytellingSettings = "{\"conversationEnabled\":true,\"voiceInputMode\":\"WindowAndPushToTalk\",\"bedtimeMode\":false}"
    };

    private static readonly string[] SceneTexts =
    [
        "Miu làm gãy cây bút màu vàng nên rất buồn.",
        "Bông mở hộp quà rồi tặng Miu chiếc thước gỗ.",
        "Hai bạn dán bức tranh mặt trời lên tường lớp học."
    ];

    public StorytellingCompanionTests()
    {
        _h.Policies.Add(_policy);
        _assessor.Setup(a => a.CanDispatch(It.IsAny<RetellAssessmentRequest>())).Returns(true);
        _composer.Setup(c => c.CanDispatch(It.IsAny<GroundedAnswerRequest>())).Returns(true);
        _limiter.Setup(l => l.TryReserveAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StorytellingAiReservation.Reserved);
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([0x52, 0x49, 0x46, 0x46, 1, 2], "audio/wav", new Dictionary<string, string>()));
    }

    private ChildStorytellingService Sut() => new(
        _h.UnitOfWork.Object, _recognizer.Object, new StorytellingTurnGuard(),
        options: new StorytellingConversationOptions { Enabled = true }, storytellingPackages: _packages.Object,
        aiDispatchLimiter: _limiter.Object, aiConsent: _consent.Object,
        mediaOptions: new MediaGenerationOptions { EnableAiIntentFallback = true },
        groundedAnswerComposer: _composer.Object, ttsProvider: _tts.Object, retellAssessor: _assessor.Object);

    private ReadingSession Seed(SessionStatus status = SessionStatus.Completed, DateTime? completedAt = null)
    {
        var items = new List<StorytellingPackageItemState>();
        for (var i = 0; i < SceneTexts.Length; i++)
        {
            var scene = _h.AddScene(i, SceneTexts[i]);
            _h.AddSegment(scene, 0, SceneTexts[i]);
            items.Add(Item(scene, StorytellingAudioCatalog.Recap, $"Tóm tắt đoạn {i + 1}. Câu sau."));
            items.Add(Item(scene, StorytellingAudioCatalog.FallbackNoAnswer,
                StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackNoAnswer)));
            items.Add(Item(scene, StorytellingAudioCatalog.FallbackFuture,
                StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackFuture)));
        }
        items.Add(Item(_h.Scenes[0], "st:char1", "Miu là một bạn mèo.") with { MatchPhrases = ["Miu"] });
        items.Add(Item(_h.Scenes[1], "st:char1", "Bông là bạn của Miu.") with { MatchPhrases = ["Bông"] });
        _packages.Setup(p => p.LoadApprovedForVersionAsync(ReadingHarness.Story, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(StorytellingAudioCatalog.SchemaVersion, ReadingHarness.Story,
                ReadingHarness.Version, 3, true, 1, DateTime.UtcNow, items, []));

        var session = _h.AddSession(status);
        if (status == SessionStatus.Completed) session.CompletedAt = completedAt ?? DateTime.UtcNow.AddMinutes(-1);
        return session;
    }

    private static StorytellingPackageItemState Item(StoryScene scene, string partKey, string text) =>
        new(StorytellingAudioCatalog.BuildItemId(scene.SceneIndex, partKey), scene.Id, scene.SceneIndex, null, partKey,
            StorytellingAudioCatalog.KindResponse, StorytellingIntents.Recap, null, text, null, null,
            StorytellingAudioCatalog.ComputeSourceTextHash(scene.SceneText), "Ready", $"storytelling/{scene.SceneIndex}-{partKey}.wav",
            "audio/wav", null);

    private void Say(string text, double confidence = 0.95) =>
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => new RecognizedWord(word, confidence)).ToArray());

    private void Assess(params int[] told) =>
        _assessor.Setup(a => a.AssessAsync(It.IsAny<RetellAssessmentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(told);

    private Task<StorytellingRetellDto> Retell(ReadingSession session, IReadOnlyList<int>? before = null, byte[]? audio = null) =>
        Sut().HearRetellAsync(ReadingHarness.Child, session.Id,
            new StorytellingRetellRequest { Audio = audio ?? [1, 2, 3], ContentType = "audio/wav", ToldSceneIds = before ?? [] });

    private Task<StorytellingInteractResponseDto> Ask(ReadingSession session, StoryScene scene, string turn = "t1") =>
        Sut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = turn, TurnId = turn, Initiator = StorytellingInitiators.Child, PackageRevision = 3,
            SceneId = scene.Id, SegmentId = _h.Segments.First(s => s.StorySceneId == scene.Id).Id, Audio = [1, 2]
        });

    // ---------- Bé kể lại ----------

    [Fact]
    public async Task Retell_WholeStory_IsPraisedAsGreat_NamesTheCharacters_AndIsSpoken()
    {
        var session = Seed();
        Say("Miu gãy bút rồi Bông tặng thước hai bạn dán tranh");
        Assess(0, 1, 2);

        var result = await Retell(session);

        Assert.Equal(StorytellingRetellLevels.Great, result.Level);
        Assert.Equal(_h.Scenes.Select(s => s.Id), result.ToldSceneIds);
        Assert.Equal(3, result.SceneCount);
        Assert.Contains("Miu và Bông", result.Text);
        Assert.DoesNotContain("Tóm tắt đoạn", result.Text);
        Assert.StartsWith("data:audio/wav;base64,", result.AudioUrl);
    }

    [Fact]
    public async Task Retell_PartOfTheStory_HintsTheFirstMissingSceneWithApprovedRecap()
    {
        var session = Seed();
        Say("Miu làm gãy bút");
        Assess(0);

        var result = await Retell(session);

        Assert.Equal(StorytellingRetellLevels.Started, result.Level);
        Assert.Contains("Tóm tắt đoạn 2.", result.Text);
        Assert.DoesNotContain("Câu sau", result.Text);
    }

    [Fact]
    public async Task Retell_ContinuedInASecondRecording_KeepsWhatWasToldBefore_AndIgnoresForeignScenes()
    {
        var session = Seed();
        Say("Bông tặng thước cho Miu");
        Assess(1);

        var result = await Retell(session, before: [_h.Scenes[0].Id, 9999]);

        Assert.Equal([_h.Scenes[0].Id, _h.Scenes[1].Id], result.ToldSceneIds);
        Assert.Equal(StorytellingRetellLevels.Good, result.Level);
        Assert.Contains("Tóm tắt đoạn 3.", result.Text);
    }

    [Fact]
    public async Task Retell_WithoutAiConsent_NeverSendsTheWords_AndStillRecognizesTheScene()
    {
        var session = Seed();
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        Say("bạn Miu làm gãy cây bút màu vàng");

        var result = await Retell(session);

        Assert.Equal([_h.Scenes[0].Id], result.ToldSceneIds);
        _assessor.Verify(a => a.AssessAsync(It.IsAny<RetellAssessmentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("con tên là Minh nhà con ở đường Láng Miu làm gãy cây bút màu vàng")]
    [InlineData("Miu làm gãy cây bút màu vàng rồi bị đánh đập")]
    public async Task Retell_WithPrivateOrViolentWords_IsJudgedOnTheServerOnly(string words)
    {
        var session = Seed();
        Say(words);

        var result = await Retell(session);

        Assert.Equal([_h.Scenes[0].Id], result.ToldSceneIds);
        _assessor.Verify(a => a.AssessAsync(It.IsAny<RetellAssessmentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Retell_HidesTheNicknameFromAi()
    {
        var session = Seed();
        _h.Children.First(c => c.Id == ReadingHarness.Child).Nickname = "Na";
        RetellAssessmentRequest? sent = null;
        _assessor.Setup(a => a.AssessAsync(It.IsAny<RetellAssessmentRequest>(), It.IsAny<CancellationToken>()))
            .Callback((RetellAssessmentRequest request, CancellationToken _) => sent = request).ReturnsAsync([0]);
        Say("Na thấy Miu làm gãy bút");

        await Retell(session);

        Assert.StartsWith("[TÊN_BÉ] thấy", sent!.Retelling);
        Assert.Equal(3, sent.Scenes.Count);
    }

    [Fact]
    public async Task Retell_WhenAiFails_FallsBackToMatchingWords()
    {
        var session = Seed();
        Say("Miu làm gãy cây bút màu vàng");
        _assessor.Setup(a => a.AssessAsync(It.IsAny<RetellAssessmentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        Assert.Equal([_h.Scenes[0].Id], (await Retell(session)).ToldSceneIds);
    }

    [Fact]
    public async Task Retell_ChildTellsOfBeingHurt_GetsTheApprovedSafetyReply_WithoutAGrade()
    {
        var session = Seed();
        Say("ba đánh con");

        var result = await Retell(session);

        Assert.Null(result.Level);
        Assert.Equal(StorytellingFixedReplies.SafeTell.Key, result.ReplyKey);
        Assert.Equal(StorytellingFixedReplies.SafeTell.Text, result.Text);
        _assessor.Verify(a => a.AssessAsync(It.IsAny<RetellAssessmentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.DoesNotContain(_h.Telemetry, row => row.EventPayload!.Contains("safe-tell"));
    }

    [Fact]
    public async Task Retell_OffStoryWords_AreThanked_NotGradedDown()
    {
        var session = Seed();
        Say("hôm qua trời mưa to");
        Assess();

        var result = await Retell(session);

        Assert.Equal(StorytellingRetellLevels.Listening, result.Level);
        Assert.StartsWith("Cảm ơn em", result.Text);
        Assert.Contains("Tóm tắt đoạn 1.", result.Text);
    }

    [Fact]
    public async Task Retell_NothingHeard_AsksToTellAgain_WithoutAGrade()
    {
        var session = Seed();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());

        var result = await Retell(session, before: [_h.Scenes[0].Id]);

        Assert.Null(result.Level);
        Assert.Equal(StorytellingRetellPolicy.NotHeardText, result.Text);
        Assert.Equal([_h.Scenes[0].Id], result.ToldSceneIds);
    }

    [Fact]
    public async Task Retell_LogsOnlyCounts_NeverTheWords()
    {
        var session = Seed();
        Say("Miu làm gãy bút");
        Assess(0);

        await Retell(session);

        var log = Assert.Single(_h.Telemetry, row => row.EventType == TelemetryEventType.StorytellingRetell);
        Assert.Equal(1, JsonDocument.Parse(log.EventPayload!).RootElement.GetProperty("toldCount").GetInt32());
        Assert.DoesNotContain("Miu", log.EventPayload);
    }

    [Fact]
    public async Task Retell_IsRefused_BeforeTheStoryEnds_WhenVoiceIsOff_AndLongAfterwards()
    {
        Say("Miu làm gãy bút");
        await Assert.ThrowsAsync<ConflictException>(() => Retell(Seed(SessionStatus.Reading)));

        var old = _h.AddSession(SessionStatus.Completed);
        old.CompletedAt = DateTime.UtcNow.AddHours(-3);
        await Assert.ThrowsAsync<ForbiddenException>(() => Retell(old));

        old.CompletedAt = DateTime.UtcNow;
        await Assert.ThrowsAsync<BadRequestException>(() => Retell(old, audio: new byte[StorytellingRetellPolicy.MaxAudioBytes + 1]));
        _policy.VoiceAnswersEnabled = false;
        await Assert.ThrowsAsync<ForbiddenException>(() => Retell(old));
        _recognizer.Verify(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- Hỏi Tale sau khi truyện đã hết ----------

    [Fact]
    public async Task AfterTheStory_WholeStoryCountsAsHeard_AndQuestionsAreAnswered()
    {
        var session = Seed();
        Say("đoạn 2 kể gì");

        var response = await Ask(session, _h.Scenes[2]);

        Assert.False(response.IsFallback);
        Assert.Equal("Tóm tắt đoạn 2. Câu sau.", response.ResponseText);
    }

    [Theory]
    [InlineData("nghe lại đoạn này")]
    [InlineData("kể chậm lại")]
    [InlineData("dừng lại")]
    public async Task AfterTheStory_PlaybackCommands_InviteAQuestionInstead(string command)
    {
        var session = Seed();
        Say(command);

        var response = await Ask(session, _h.Scenes[2]);

        Assert.Equal(StorytellingActions.PlayApprovedResponse, response.Action);
        Assert.Equal(StorytellingAfterStory.InviteText, response.ResponseText);
    }

    [Theory]
    [InlineData("nghe lại đoạn 1", "1")]
    [InlineData("chuyển tới đoạn cuối", "3")]
    [InlineData("nghe lại đoạn 3 rồi đoạn 2", "3,2")]
    public async Task AfterTheStory_AnyPageCanBeHeardAgain(string command, string pages)
    {
        var session = Seed();
        Say(command);

        var response = await Ask(session, _h.Scenes[2]);

        Assert.Equal(StorytellingActions.ReplaySegment, response.Action);
        Assert.Equal(pages, string.Join(',', response.ReplayPages ?? []));
        Assert.StartsWith("Mình cùng nghe lại đoạn", response.ResponseText);
    }

    [Fact]
    public async Task AfterTheStory_UnknownAnswer_SendsTheChildToParents_NotToMoreStory()
    {
        var session = Seed();
        Say("Miu có mấy cái đuôi");
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var response = await Ask(session, _h.Scenes[2]);

        Assert.True(response.IsFallback);
        Assert.Equal(StorytellingAfterStory.UnknownText, response.ResponseText);
        Assert.Null(response.ReplyKey);
    }

    [Fact]
    public async Task AfterTheStory_ComfortReply_DropsThePromiseToKeepTelling()
    {
        var session = Seed();
        Say("con buồn");

        var response = await Ask(session, _h.Scenes[2]);

        Assert.Equal("Mình nghe em nói rồi. Khi buồn, em kể với ba mẹ để được ôm một cái nhé.", response.ResponseText);
        Assert.Null(response.ReplyKey);
        Assert.NotNull(response.ResponseAudioUrl);
    }

    [Fact]
    public async Task AfterTheStory_SafetyReply_StaysWordForWord()
    {
        var session = Seed();
        Say("ba đánh con");

        Assert.Equal(StorytellingFixedReplies.SafeTell.Key, (await Ask(session, _h.Scenes[2])).ReplyKey);
    }

    [Fact]
    public async Task LongAfterTheStory_TalkingIsClosed() =>
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            Ask(Seed(completedAt: DateTime.UtcNow.AddHours(-3)), _h.Scenes[2]));

    // ---------- Bé kể hoặc nhận xét, không hỏi ----------

    [Theory]
    [InlineData("bạn Miu làm gãy cây bút", true)]
    [InlineData("hôm qua trời mưa to", false)]
    [InlineData("Miu làm gãy cây bút của ai", false)]
    public async Task DuringTheStory_AStatementAboutIt_IsAcknowledged_ButAQuestionIsNot(string words, bool acknowledged)
    {
        var session = Seed(SessionStatus.Reading);
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id, EventType = TelemetryEventType.TtsCompleted, OccurredAt = DateTime.UtcNow,
            EventPayload = "{\"sceneIndex\":0,\"segmentOrder\":0,\"playedFullSegment\":true}"
        });
        Say(words);
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var response = await Ask(session, _h.Scenes[0]);

        Assert.Equal(acknowledged, response.ResponseText == StorytellingRetellPolicy.AcknowledgeText);
        Assert.Equal(!acknowledged, response.IsFallback);
    }
}
