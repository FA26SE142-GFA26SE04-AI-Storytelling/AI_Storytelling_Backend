using System.Text.Json;
using Moq;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>
/// Một lời nói có thể gồm nhiều ý, nhiều đoạn, cả lệnh lẫn câu hỏi, và có thể bị nghe sai vài chữ. Tale phải ghi nhận đủ, tự hiểu,
/// không bắt người nghe nói lại và không chờ lâu hơn.
/// </summary>
public class StorytellingWholeQuestionTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IWakePhraseRecognizer> _second = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly Mock<IStorytellingGroundedAnswerComposer> _composer = new();
    private readonly Mock<IStorytellingClaimVerifier> _verifier = new();
    private readonly Mock<IStorytellingAiDispatchLimiter> _limiter = new();
    private readonly Mock<IStorytellingAiConsent> _consent = new();
    private readonly Mock<ITtsProvider> _tts = new();
    private readonly StorytellingSessionMemory _memory = new();
    private readonly StorytellingTurnGuard _guard = new();
    private readonly List<GroundedAnswerRequest> _asked = [];
    private readonly ReadingSession _session;
    private readonly StoryScene[] _scenes;
    private readonly StorySegment[] _segments;
    private int _turn;

    public StorytellingWholeQuestionTests()
    {
        string[] told =
        [
            "Thỏ Trắng khóc vì mất củ cà rốt.", "Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.",
            "Thỏ Trắng cảm ơn Gấu Nâu rồi cùng về nhà.", "Cáo Đỏ đứng đợi ở cửa rừng."
        ];
        _scenes = told.Select((text, at) => _h.AddScene(at, text)).ToArray();
        _segments = _scenes.Select(scene => _h.AddSegment(scene, 0, scene.SceneText)).ToArray();
        _session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child, VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
            StorytellingSettings = new StorytellingSettings(true, StorytellingVoiceInputMode.HandsFree, false).ToJson()
        });
        // Đã nghe hết ba đoạn đầu, đoạn 4 chưa tới.
        for (var at = 0; at < 3; at++)
        {
            Log(TelemetryEventType.PageViewed, new { page = at + 1 });
            Log(TelemetryEventType.TtsCompleted, new { sceneIndex = at, segmentOrder = 0, playedFullSegment = true });
        }

        _packages.Setup(p => p.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((StorytellingPackageState?)null);
        _composer.Setup(c => c.CanDispatch(It.IsAny<GroundedAnswerRequest>())).Returns(true);
        _verifier.Setup(v => v.CanDispatch(It.IsAny<ClaimVerificationRequest>())).Returns(true);
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));
        _limiter.Setup(l => l.TryReserveAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StorytellingAiReservation.Reserved);
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([0x52, 0x49, 0x46, 0x46, 0x01, 0x02], "audio/wav", new Dictionary<string, string>()));
        SecondHears();
        Answers("Thỏ Trắng khóc vì mất củ cà rốt.", "s1");
    }

    private void Log(TelemetryEventType type, object payload) => _h.Telemetry.Add(new TelemetryLog
    {
        ReadingSessionId = _session.Id, EventType = type, EventPayload = JsonSerializer.Serialize(payload), OccurredAt = DateTime.UtcNow
    });

    private void Hears(string phrase, params (string Word, double Confidence)[] unsure) =>
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => new RecognizedWord(word, unsure.FirstOrDefault(item => item.Word == word) is { Word: not null } low ? low.Confidence : 0.93))
                .ToArray());

    private void SecondHears(params string[] hearings) =>
        _second.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(hearings);

    private void Answers(string text, params string[] cited) =>
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim(text, cited)]));

    private void Drafts(params GroundedAnswerDraft[] drafts)
    {
        var next = 0;
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback((GroundedAnswerRequest request, CancellationToken _) => _asked.Add(request))
            .ReturnsAsync(() => drafts[Math.Min(next++, drafts.Length - 1)]);
    }

    private ChildStorytellingService Sut(bool aiFirst = true) => new(
        _h.UnitOfWork.Object, _recognizer.Object, _guard, null, new StorytellingConversationOptions { Enabled = true, AiFirst = aiFirst },
        _packages.Object, aiDispatchLimiter: _limiter.Object, aiConsent: _consent.Object,
        mediaOptions: new MediaGenerationOptions { EnableAiIntentFallback = true }, groundedAnswerComposer: _composer.Object,
        claimVerifier: _verifier.Object, ttsProvider: _tts.Object, sessionMemory: _memory, wakePhraseRecognizer: _second.Object);

    private Task<StorytellingInteractResponseDto> Ask(byte[]? audio = null, int scene = 2)
    {
        _turn++;
        return Sut().InteractVoiceAsync(ReadingHarness.Child, _session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt-{_turn}", TurnId = $"turn-{_turn}", PackageRevision = 0, CalledByName = true, CurrentPage = scene + 1,
            SceneId = _scenes[scene].Id, SegmentId = _segments[scene].Id, HeardTextRatio = 1, Audio = audio ?? [1, 2, 3]
        });
    }

    // ---- Nghe ----

    [Fact]
    public async Task OneUncertainWord_NoLongerThrowsTheQuestionAway()
    {
        Hears("vì sao thọ trắng khóc", ("thọ", 0.31));
        SecondHears("Tale ơi vì sao Thỏ Trắng khóc");

        var reply = await Ask();

        Assert.Equal(("grounded_ai", false), (reply.AnswerSource, reply.ListenAgain));
        var sent = Assert.Single(_asked);
        Assert.Equal("vì sao Thỏ Trắng khóc", sent.Utterance);
        Assert.Equal("vì sao thọ trắng khóc", sent.OtherHearing);
    }

    [Fact]
    public async Task OnlyOneHearingWorked_IsStillUnderstood()
    {
        Hears("vì sao thỏ trắng khóc", ("trắng", 0.4));
        _second.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());
        Assert.Equal("grounded_ai", (await Ask()).AnswerSource);

        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());
        SecondHears("vì sao Thỏ Trắng khóc");
        Assert.Equal("grounded_ai", (await Ask()).AnswerSource);
    }

    [Fact]
    public async Task ClearCommand_DoesNotWaitForTheSecondHearing()
    {
        Hears("kể chậm lại");
        _second.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .Returns(async (byte[] _, IReadOnlyList<string> _, CancellationToken ct) => { await Task.Delay(Timeout.Infinite, ct); return []; });

        var reply = await Ask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(StorytellingActions.SetPlaybackRate, reply.Action);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task HearingsRunTogether_NotOneAfterTheOther()
    {
        var secondStarted = new TaskCompletionSource();
        _second.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .Returns(() => { secondStarted.TrySetResult(); return Task.FromResult<IReadOnlyList<string>>([]); });
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return "vì sao thỏ khóc".Split(' ').Select(word => new RecognizedWord(word, 0.93)).ToArray();
            });

        Assert.Equal("grounded_ai", (await Ask()).AnswerSource);
    }

    [Fact]
    public async Task WhatTheWakeCheckHeard_IsUsedOnce_WithoutHearingItAgain()
    {
        byte[] audio = [7, 7, 7];
        SecondHears("Tale ơi vì sao Thỏ Trắng khóc");
        Assert.True((await Sut().CheckWakeWordAsync(ReadingHarness.Child, _session.Id, audio)).HasQuestion);
        Hears("vì sao thọ trắng khóc", ("thọ", 0.31));

        await Ask(audio);
        Assert.Equal("vì sao Thỏ Trắng khóc", _asked[0].Utterance);
        _second.Verify(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Once);

        Assert.Null(_memory.TakeHearing(_session.Id, audio));
    }

    [Fact]
    public async Task UncalledSpeech_IsNeverKept()
    {
        byte[] audio = [8, 8];
        SecondHears("mẹ ơi con đói quá");
        Assert.False((await Sut().CheckWakeWordAsync(ReadingHarness.Child, _session.Id, audio)).Addressed);
        Assert.Null(_memory.TakeHearing(_session.Id, audio));
    }

    [Fact]
    public async Task NothingHeard_SaysSoOnce_AndGoesOnWithoutAskingToRepeat()
    {
        Hears("");
        var reply = await Ask();

        Assert.Equal((StorytellingFixedReplies.MissedText, true, false), (reply.ResponseText, reply.IsFallback, reply.ListenAgain));
        Assert.DoesNotContain("nói lại", reply.ResponseText);
    }

    [Theory]
    [InlineData("có người đánh con")]
    public async Task UncertainCryForHelp_IsStillTakenSeriously(string said)
    {
        Hears(said, ("đánh", 0.35));
        SecondHears("có người gánh con");
        Assert.Equal(StorytellingFixedReplies.SafeTell.Key, (await Ask()).ReplyKey);
        Assert.Empty(_asked);
    }

    // ---- Lệnh kèm câu hỏi ----

    [Theory]
    [InlineData("nghe lại đoạn 1 rồi cho em biết vì sao thỏ buồn", "nghe lại đoạn 1", "cho em biết vì sao thỏ buồn")]
    [InlineData("nghe lại đoạn 1 và đoạn 2 rồi cho em biết thỏ là ai", "nghe lại đoạn 1 và đoạn 2", "cho em biết thỏ là ai")]
    [InlineData("kể chậm lại và nói cho em biết cún bông là ai", "kể chậm lại", "nói cho em biết cún bông là ai")]
    [InlineData("kể chậm lại nói cho em biết cún bông là ai", "kể chậm lại", "nói cho em biết cún bông là ai")]
    [InlineData("vì sao thỏ khóc rồi kể chậm lại nhé", "kể chậm lại nhé", "vì sao thỏ khóc")]
    [InlineData("cho em biết thỏ khóc rồi làm gì và quay về đoạn 1 đi", "quay về đoạn 1 đi", "cho em biết thỏ khóc rồi làm gì")]
    public void Split_KeepsTheCommandAndTheQuestion(string said, string command, string question) =>
        Assert.Equal((command, question), StorytellingSpokenRequest.Split(said));

    [Theory]
    [InlineData("nghe lại đoạn 1 và đoạn 2")]
    [InlineData("nghe lại đoạn 2 rồi đoạn 1")]
    [InlineData("kể tiếp xem thỏ làm gì")]
    [InlineData("vì sao thỏ khóc và gấu đã làm gì")]
    [InlineData("cáo dừng nghe rồi làm gì")]
    [InlineData("kể chậm lại một chút rồi kể tiếp nhé")]
    [InlineData("dừng lại")]
    [InlineData("")]
    public void Split_LeavesASingleRequestAlone(string said) => Assert.Null(StorytellingSpokenRequest.Split(said));

    [Fact]
    public async Task ReplayWithAQuestion_AnswersFirst_ThenReplays()
    {
        Hears("nghe lại đoạn 1 rồi cho em biết vì sao thỏ trắng khóc");

        var reply = await Ask();

        Assert.Equal((StorytellingActions.ReplaySegment, false), (reply.Action, reply.IsFallback));
        Assert.Equal([1], reply.ReplayPages);
        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt.", reply.ResponseText);
        Assert.StartsWith("data:audio/wav", reply.ResponseAudioUrl);
        Assert.Equal("cho em biết vì sao Thỏ Trắng khóc", Assert.Single(_asked).Utterance);
    }

    [Fact]
    public async Task SlowDownWithAQuestion_DoesBoth()
    {
        Hears("kể chậm lại và nói cho em biết vì sao thỏ trắng khóc");
        var reply = await Ask();
        Assert.Equal((StorytellingActions.SetPlaybackRate, 0.85), (reply.Action, reply.PlaybackRate));
        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt.", reply.ResponseText);
    }

    [Fact]
    public async Task ReplayOfAPageNotReached_StillAnswers_AndNeverOpensIt()
    {
        Hears("nghe lại đoạn 4 rồi cho em biết vì sao thỏ trắng khóc");
        var reply = await Ask();
        Assert.Null(reply.ReplayPages);
        Assert.Equal(StorytellingActions.PlayApprovedResponse, reply.Action);
        Assert.StartsWith("Thỏ Trắng khóc vì mất củ cà rốt.", reply.ResponseText);
        Assert.EndsWith(StorytellingFixedReplies.LeftOutText, reply.ResponseText);
    }

    // ---- Nhiều đoạn ----

    [Fact]
    public async Task SeveralSections_AreAnsweredTogether_NotAskedBack()
    {
        Hears("đoạn 1 và đoạn 2 kể gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
        [
            new GroundedAnswerClaim("Thỏ Trắng khóc vì mất củ cà rốt.", ["s1"]),
            new GroundedAnswerClaim("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", ["s2"])
        ]));

        var reply = await Ask();

        Assert.Equal(("grounded_ai", false), (reply.AnswerSource, reply.ListenAgain));
        var sent = Assert.Single(_asked);
        Assert.Equal([0, 1], sent.HeardSentences!.Select(sentence => sentence.SceneIndex).Distinct());
        Assert.Equal([new NamedSection(1, 0), new NamedSection(2, 1)], sent.Sections);
        Assert.Contains("đoạn 1 và đoạn 2", sent.Utterance);
    }

    [Fact]
    public async Task SeveralSections_WithADetail_UseOnlyThoseSections_AndLeaveTheUnheardOut()
    {
        Hears("ở đoạn 2 và đoạn 4 vì sao thỏ trắng vui");
        Answers("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s1");

        var reply = await Ask();

        Assert.Equal([1], Assert.Single(_asked).HeardSentences!.Select(sentence => sentence.SceneIndex).Distinct());
        Assert.EndsWith(StorytellingFixedReplies.LeftOutText, reply.ResponseText);
    }

    [Theory]
    [InlineData("nội dung đoạn 2 có bạn gấu không", true)]
    [InlineData("nội dung đoạn 2 là gì", false)]
    public async Task SectionQuestion_KeepsWhatElseWasAsked(string said, bool hasDetail)
    {
        Hears(said);
        Answers("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s1");
        await Ask();
        Assert.Equal(hasDetail, Assert.Single(_asked).Utterance.Contains("gấu"));
    }

    // ---- Đúng đoạn, đúng người ----

    private int[] ScenesOfLastRequest() => [.. _asked[^1].HeardSentences!.Select(sentence => sentence.SceneIndex).Distinct()];

    [Theory]
    [InlineData("hoạt động ở đoạn đó là gì")]
    [InlineData("vì sao thỏ trắng khóc ở đoạn đó")]
    [InlineData("đoạn ấy kể gì")]
    public async Task ThatSection_IsTheOneJustAskedAbout_NotTheOneOnScreen(string followUp)
    {
        Hears("nội dung đoạn 1 là gì");
        await Ask();
        Hears(followUp);
        await Ask();
        Assert.Equal([0], ScenesOfLastRequest());
    }

    [Fact]
    public async Task ThatSection_StillStaysClosed_WhenItIsNotReachedYet()
    {
        Hears("nội dung đoạn 4 là gì");
        Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask()).ResolvedIntent);
        Hears("đoạn đó kể gì");
        Assert.DoesNotContain("Cáo Đỏ", (await Ask()).ResponseText);
    }

    [Theory]
    [InlineData("đoạn này có gì khác đoạn trước", 3, 2)]
    [InlineData("đoạn 1 và đoạn này khác nhau thế nào", 1, 3)]
    [InlineData("đoạn 1 với đoạn 2 giống nhau chỗ nào", 1, 2)]
    public async Task Comparison_IsAnsweredFromBothSections(string question, int first, int second)
    {
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var reply = await Ask();

        Assert.Equal([first, second], _asked[0].Sections!.Select(section => section.Page));
        // AI không so được thì đọc nguyên văn mỗi đoạn một câu, không im lặng.
        Assert.False(reply.IsFallback);
        Assert.Contains(_segments[first - 1].TextContent, reply.ResponseText);
        Assert.Contains(_segments[second - 1].TextContent, reply.ResponseText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThatFriend_IsTheCharacterJustAskedAbout(bool firstAnswered)
    {
        Hears("thỏ trắng là ai");
        if (!firstAnswered) Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        await Ask();
        Hears("bạn ấy làm gì ở đoạn 2");
        await Ask();
        Assert.Contains("Thỏ Trắng làm gì", _asked[^1].Utterance);
    }

    [Fact]
    public async Task ATitleThatDoesNotFit_IsNotReplacedByTheWrongName()
    {
        Hears("thỏ trắng là ai");
        await Ask();
        Hears("bác ấy làm gì ở đoạn 2");
        await Ask();
        Assert.Contains("bác ấy", _asked[^1].Utterance);
    }

    [Theory]
    [InlineData("lúc nãy chuyện gì xảy ra")]
    [InlineData("vừa nãy kể gì thế")]
    [InlineData("chuyện gì vừa xảy ra lúc nãy")]
    public async Task JustNow_IsTheSectionJustHeard_NotTheStartOfTheStory(string question)
    {
        Hears(question);
        await Ask();
        Assert.Equal([2], ScenesOfLastRequest());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatWasAskedAboutASection_ReachesTheAi_InEveryMode(bool aiFirst)
    {
        _packages.Setup(p => p.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, _session.StoryId, ReadingHarness.Version, 0, true, null, null, []));
        Hears("cảm xúc của thỏ trắng ở đoạn 1 thế nào");
        _turn++;
        await Sut(aiFirst).InteractVoiceAsync(ReadingHarness.Child, _session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt-{_turn}", TurnId = $"turn-{_turn}", PackageRevision = 0, CalledByName = true, CurrentPage = 3,
            SceneId = _scenes[2].Id, SegmentId = _segments[2].Id, HeardTextRatio = 1, Audio = [1, 2, 3]
        });
        Assert.Contains("cảm xúc của thỏ trắng", Assert.Single(_asked).Utterance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SameWordsForAnotherQuestionAboutTheSection_AreComposedAgain()
    {
        Hears("nội dung đoạn 2 là gì");
        Answers("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s1");
        await Ask();
        Hears("hoạt động ở đoạn 2 là gì");
        await Ask();
        Assert.Equal("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", _asked[^1].AvoidRepeating);
    }

    [Fact]
    public async Task DeedTheAiCouldNotTell_IsReadFromTheStory_NotFromTheRecap()
    {
        _packages.Setup(p => p.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, _session.StoryId, ReadingHarness.Version, 0, true, null, null,
            [
                new("s1-recap", _scenes[1].Id, 1, null, StorytellingAudioCatalog.Recap, "Response", "X", null, "Tóm tắt đoạn hai.",
                    null, null, "hash", "Ready", "a.wav", "audio/wav", null)
            ]));
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        Hears("hoạt động ở đoạn 2 là gì");
        Assert.Equal("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", (await Ask()).ResponseText);
        Hears("nội dung đoạn 2 là gì");
        Assert.Equal("Tóm tắt đoạn hai.", (await Ask()).ResponseText);
    }

    [Fact]
    public async Task DeedsInSeveralSections_AreReadFromEachSection_WhenTheAiCannotTell()
    {
        Hears("ở đoạn 1 và đoạn 2 thỏ trắng làm gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt. Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", (await Ask()).ResponseText);
    }

    [Fact]
    public async Task ComparisonWithOneSectionRefused_StillTellsBoth_WithTheirNumbers()
    {
        Hears("đoạn 1 và đoạn 2 khác nhau thế nào");
        Drafts(Draft(["đoạn 1 và đoạn 2 khác nhau thế nào"],
            ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "first", [1]));

        Assert.Equal("Đoạn 1: Thỏ Trắng khóc vì mất củ cà rốt. Đoạn 2: Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", (await Ask()).ResponseText);
    }

    [Theory]
    [InlineData("đoạn 2 có những ai")]
    [InlineData("trong đoạn 2 có những nhân vật nào")]
    public async Task WhoIsInASection_MayBeAnsweredWithTheWordsOfTheQuestion(string question)
    {
        Hears(question);
        Answers("Gấu Nâu và Thỏ Trắng là những nhân vật xuất hiện ở đoạn này.", "s1");
        Assert.Equal("grounded_ai", (await Ask()).AnswerSource);
    }

    [Fact]
    public async Task CheckerKnowsWhichSceneTheSectionNumberMeans()
    {
        Hears("vì sao thỏ trắng khóc ở đoạn 1");
        await Ask();
        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(request =>
            request.Sections!.Single() == new NamedSection(1, 0)), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- Suy luận từ truyện, nhớ đang nói về ai ----

    private void Interprets(string text, params string[] cited) =>
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Interpreted, [new GroundedAnswerClaim(text, cited)]));

    [Fact]
    public async Task WhatTheStoryShowsButDoesNotSay_IsAnswered_AfterAnIndependentCheck()
    {
        Hears("qua hành động vừa rồi con hiểu gì về tính cách của nhân vật");
        Interprets("Gấu Nâu là người tốt bụng vì bác tặng Thỏ Trắng củ cà rốt mới.", "s2");

        var reply = await Ask();

        Assert.Equal(("grounded_ai", "Gấu Nâu là người tốt bụng vì bác tặng Thỏ Trắng củ cà rốt mới."), (reply.AnswerSource, reply.ResponseText));
        Assert.True(Assert.Single(_asked).AllowInterpretation);
        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(request => request.Interprets), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Gấu Nâu là người tốt bụng vì bác tặng Thỏ Trắng củ cà rốt mới.")] // không dẫn câu nào
    [InlineData("Cáo Đỏ là người tốt bụng vì tặng Thỏ Trắng củ cà rốt mới.", "s2")] // nhân vật chưa nghe tới
    [InlineData("Bạn ấy dũng cảm lắm.", "s2")] // kết luận suông, không kèm việc đã kể
    public async Task AnInterpretationWithoutToldEvidence_IsNeverSpoken(string text, params string[] cited)
    {
        Hears("qua hành động vừa rồi con hiểu gì về tính cách của nhân vật");
        Interprets(text, cited);
        Assert.NotEqual("grounded_ai", (await Ask()).AnswerSource);
    }

    [Fact]
    public async Task AnInterpretationTheCheckerRefuses_IsNeverSpoken()
    {
        Hears("tại sao hành động đó lại quan trọng đối với câu chuyện");
        Interprets("Củ cà rốt mới giúp Thỏ Trắng hết buồn.", "s2");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "far fetched"));
        Assert.NotEqual("grounded_ai", (await Ask()).AnswerSource);
    }

    [Theory]
    [InlineData("tại sao bạn ấy làm như vậy")]
    [InlineData("chi tiết nào trong truyện cho thấy điều đó")]
    [InlineData("con vẫn chưa hiểu hãy giải thích theo cách khác")]
    public async Task FollowUps_StayWithTheCharacterOfTheLastAnswer(string followUp)
    {
        Hears("nhân vật vừa làm gì");
        Answers("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2");
        await Ask();
        Hears(followUp);
        await Ask();
        Assert.Equal((null, "Gấu Nâu"), (_asked[0].PersonMeant, _asked[^1].PersonMeant));
    }

    [Theory]
    [InlineData("nếu gấu nâu không tặng cà rốt thì sao", "Gấu Nâu tặng cà rốt")]
    [InlineData("nếu nhân vật không làm việc đó thì sao", "nhân vật làm việc đó")]
    public async Task WhatIf_TellsWhatReallyHappened_ThenSaysTheRestIsOnlySupposed(string question, string deed)
    {
        Hears(question);
        Answers("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2");

        var reply = await Ask();

        Assert.Equal($"Gấu Nâu tặng Thỏ Trắng củ cà rốt mới. {StorytellingFixedReplies.OnlySupposedText}", reply.ResponseText);
        var sent = Assert.Single(_asked);
        Assert.Contains(deed, sent.Utterance);
        Assert.DoesNotContain(StorytellingAnswerFocus.Hypothetical, sent.AnswerFocus ?? []);
    }

    [Theory]
    [InlineData("nếu gấu nâu có máy bay thì sao", 1)] // truyện không có việc này
    [InlineData("nếu là con thì sao", 0)] // hỏi về chính bé, không có việc nào trong truyện để kể
    public async Task WhatIf_WithNothingInTheStory_StillInvitesToImagine(string question, int asked)
    {
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        Assert.Equal(StorytellingFixedReplies.ImagineText, (await Ask()).ResponseText);
        Assert.Equal(asked, _asked.Count);
    }

    [Fact]
    public async Task ARefusedAnswer_IsWrittenOnceMore_AndCheckedAgain()
    {
        Hears("tại sao hành động đó lại quan trọng đối với câu chuyện");
        Drafts(
            new GroundedAnswerDraft(GroundedAnswerStatuses.Interpreted, [new GroundedAnswerClaim("Gấu Nâu tặng củ cà rốt mới nên cả rừng vui.", ["s2"])]),
            new GroundedAnswerDraft(GroundedAnswerStatuses.Interpreted, [new GroundedAnswerClaim("Củ cà rốt mới giúp Thỏ Trắng hết buồn.", ["s2"])]));
        _verifier.SetupSequence(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "invented"))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        Assert.Equal("Củ cà rốt mới giúp Thỏ Trắng hết buồn.", (await Ask()).ResponseText);
        Assert.Equal([null, "Gấu Nâu tặng củ cà rốt mới nên cả rừng vui."], _asked.Select(request => request.RefusedAnswer));
    }

    private static GroundedAnswerDraft GaveUp => new(GroundedAnswerStatuses.InsufficientEvidence, []);
    private static GroundedAnswerDraft Interpreted(params GroundedAnswerClaim[] claims) => new(GroundedAnswerStatuses.Interpreted, claims);

    [Theory]
    [InlineData("hành động vừa rồi dẫn đến kết quả gì và con học được điều gì")]
    [InlineData("hai nhân vật có điểm gì giống nhau và điểm gì khác nhau qua những việc đã làm")]
    [InlineData("hành động của nhân vật có ảnh hưởng gì đến những người xung quanh")]
    [InlineData("có chi tiết nào cho thấy nhân vật đã thay đổi suy nghĩ không")]
    [InlineData("qua hành động vừa rồi con hiểu gì về tính cách của nhân vật")]
    public async Task GivingUpOnAThinkingQuestion_IsFollowedByOneCloserLook(string question)
    {
        Hears(question);
        Drafts(GaveUp, Interpreted(new GroundedAnswerClaim("Củ cà rốt mới giúp Thỏ Trắng hết buồn.", ["s2"])));

        Assert.Equal("Củ cà rốt mới giúp Thỏ Trắng hết buồn.", (await Ask()).ResponseText);
        Assert.Equal(2, _asked.Count);
        Assert.Equal([question], _asked[1].UnansweredParts);
    }

    [Theory]
    [InlineData("nhân vật có một chiếc máy bay không")]
    [InlineData("có phải thỏ trắng đã đi lên mặt trăng không")]
    public async Task GivingUpOnSomethingTheStoryNeverTells_IsNotAskedAgain(string question)
    {
        Hears(question);
        Drafts(GaveUp);
        Assert.Equal("not-told", (await Ask()).ReplyKey);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task GivingUpOnAFeelingInANamedSection_IsFollowedByOneCloserLook()
    {
        Hears("thỏ trắng cảm thấy thế nào ở đoạn 1");
        Drafts(GaveUp, Interpreted(new GroundedAnswerClaim("Thỏ Trắng buồn khi mất củ cà rốt.", ["s1"])));

        Assert.Equal("Thỏ Trắng buồn khi mất củ cà rốt.", (await Ask()).ResponseText);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public void SectionsListedAsParts_AlreadyCoverTheComparison()
    {
        const string asked = "đoạn 1 và đoạn 4 khác nhau chỗ nào";
        Assert.Empty(StorytellingSpokenRequest.Missed(asked, [new("đoạn 1", true), new("đoạn 4", true)], []));
        Assert.NotEmpty(StorytellingSpokenRequest.Missed(asked, [new("đoạn 1", true)], []));
    }

    // ---- Truyện nào cũng vậy, không riêng truyện có tên hai chữ ----

    private void Tells(int at, string text) => (_scenes[at].SceneText, _segments[at].TextContent) = (text, text);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWordThatAlsoComesLater_IsLeftToTheIndependentReviewer(bool supported)
    {
        Hears("gấu nâu đã làm gì");
        // "đứng" cũng có ở đoạn 4 chưa nghe, nhưng AI chỉ được đọc phần đã nghe.
        Answers("Gấu Nâu đứng cạnh Thỏ Trắng và tặng bạn củ cà rốt mới.", "s2");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(supported, "reviewed"));

        var reply = await Ask();

        Assert.Equal(supported, reply.ResponseText == "Gấu Nâu đứng cạnh Thỏ Trắng và tặng bạn củ cà rốt mới.");
        Assert.Equal(supported, reply.AnswerSource == "grounded_ai");
    }

    [Fact]
    public async Task ALessonToldInOtherWords_IsNotDropped()
    {
        Hears("hành động vừa rồi dẫn đến kết quả gì và con học được điều gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
            [new GroundedAnswerClaim("Thỏ Trắng cảm ơn Gấu Nâu.", ["s3"]), new GroundedAnswerClaim("Qua câu chuyện, em học được rằng nên tặng quà khi bạn khóc.", ["s2"])],
            [new GroundedQuestionPart("dẫn đến kết quả gì", true), new GroundedQuestionPart("con học được điều gì", true)]));

        Assert.Equal("Thỏ Trắng cảm ơn Gấu Nâu. Qua câu chuyện, em học được rằng nên tặng quà khi bạn khóc.", (await Ask()).ResponseText);
    }

    [Fact]
    public async Task WhatComesNext_IsNeverGuessed()
    {
        Hears("gấu nâu sẽ tặng thêm quà chứ");
        Answers("Gấu Nâu sẽ tặng thêm quà vì thương Thỏ Trắng.", "s2");

        Assert.Equal("not-told", (await Ask()).ReplyKey);
        Assert.Single(_asked);
    }

    [Theory]
    [InlineData("gấu nâu đã tặng gì", 2, true)]
    [InlineData("gấu nâu sẽ tặng gì", 1, false)]
    public async Task GivingUpOnAPlainQuestion_LooksOnceMore_UnlessItIsAboutWhatComesNext(string question, int asked, bool answered)
    {
        Hears(question);
        Drafts(GaveUp, new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", ["s2"])]));

        var reply = await Ask();

        Assert.Equal(asked, _asked.Count);
        Assert.Equal(answered, reply.ResponseText == "Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.");
    }

    [Theory]
    [InlineData("Hôm nay là sinh nhật Thỏ Trắng.", 1)]
    [InlineData("Thỏ Trắng khóc vì mất củ cà rốt.", 0)]
    public async Task TheDayOfTheStory_IsAStoryQuestion_WhenTheStoryTellsIt(string told, int asked)
    {
        Tells(0, told);
        Hears("hôm nay là ngày gì");
        Answers("Hôm nay là sinh nhật Thỏ Trắng.", "s1");

        Assert.Equal(asked == 1 ? "Hôm nay là sinh nhật Thỏ Trắng." : StorytellingFixedReplies.OffTopic.Text, (await Ask()).ResponseText);
        Assert.Equal(asked, _asked.Count);
    }

    [Theory]
    [InlineData("mẹ ngựa vằn nói gì", "Ngựa Vằn Nhỏ xách giỏ dâu.", true)]
    [InlineData("bố của nam làm nghề gì", "Rồi Nam chạy tới. Nam cười.", true)]
    [InlineData("mai ăn gì", "Rồi Nam chạy tới. Nam cười.", false)]
    [InlineData("lòng đường ở đâu", "Trong lòng cậu vui. Cậu ấm lòng. Cơn mưa Lòng tốt chiến thắng.", false)]
    public void AShortOrPartialName_IsStillAboutTheStory(string question, string told, bool about) =>
        Assert.Equal(about, StorytellingChildQuestion.IsAboutTheStory(question, [new("s1", 0, told)]));

    [Fact]
    public async Task BanAy_IsTheChildJustAskedAbout_EvenWithAOneWordName()
    {
        Tells(0, "Nam làm vỡ tượng của Bảo. Rồi Bảo khóc. Nam xin lỗi, còn Bảo bảo rằng không sao.");
        Hears("bảo là ai");
        Answers("Bảo là bạn có bức tượng bị Nam làm vỡ.", "s1");
        await Ask();
        Hears("bạn ấy làm gì ở đoạn 1");
        await Ask([4, 5]);

        Assert.Contains("bảo", _asked[^1].Utterance);
        Assert.DoesNotContain("bạn ấy", _asked[^1].Utterance);
    }

    [Theory]
    [InlineData("sao mình biết", true)]
    [InlineData("sao tale biết thế", true)]
    [InlineData("vì sao bạn ấy biết đường về", false)]
    public void AskingHowOneKnows_AsksForProof(string question, bool proof) => Assert.Equal(proof, StorytellingChildQuestion.AsksForProof(question));

    [Theory]
    [InlineData("Thỏ Trắng khóc vì mất củ cà rột.", "Thỏ Trắng khóc vì mất củ cà rốt.")]
    [InlineData("Thỏ Trắng khọc vì mất củ cà rốt.", "Thỏ Trắng khóc vì mất củ cà rốt.")]
    [InlineData("Thỏ Trắng mật củ cà rốt.", "Thỏ Trắng mật củ cà rốt.")]
    public async Task AWordTheAiMisspelt_IsSpokenAsTheStoryWritesIt(string written, string spoken)
    {
        Hears("chuyện gì làm bạn thỏ trắng buồn");
        Answers(written, "s1");
        Assert.Equal(spoken, (await Ask()).ResponseText);
    }

    [Fact]
    public async Task GivingUpTwice_AdmitsIt()
    {
        Hears("có chi tiết nào cho thấy nhân vật đã thay đổi suy nghĩ không");
        Drafts(GaveUp);
        Assert.Equal("not-told", (await Ask()).ReplyKey);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task AnAnswerToOnlyOnePart_IsCompletedBeforeSpeaking()
    {
        Hears("hành động vừa rồi dẫn đến kết quả gì và con học được điều gì");
        var result = new GroundedAnswerClaim("Thỏ Trắng cảm ơn Gấu Nâu.", ["s3"]);
        Drafts(
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [result],
                [new GroundedQuestionPart("dẫn đến kết quả gì", true), new GroundedQuestionPart("con học được điều gì", false)]),
            Interpreted(result, new GroundedAnswerClaim("Tặng bạn củ cà rốt khi bạn khóc là việc tốt nên học theo.", ["s2"])) with
            { Parts = [new GroundedQuestionPart("dẫn đến kết quả gì", true), new GroundedQuestionPart("con học được điều gì", true)] });

        var reply = await Ask();

        Assert.Equal("Thỏ Trắng cảm ơn Gấu Nâu. Tặng bạn củ cà rốt khi bạn khóc là việc tốt nên học theo.", reply.ResponseText);
        Assert.Equal(["con học được điều gì"], _asked[1].UnansweredParts);
    }

    [Fact]
    public async Task WhenOnePartIsRefused_ItIsWrittenAgain_InsteadOfBeingDropped()
    {
        Hears("nhân vật vừa làm gì và tại sao bạn ấy lại làm như vậy");
        GroundedQuestionPart[] parts = [new("nhân vật vừa làm gì", true), new("tại sao bạn ấy lại làm như vậy", true)];
        var deed = new GroundedAnswerClaim("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", ["s2"]);
        Drafts(
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [deed, new GroundedAnswerClaim("Vì Thỏ Trắng cảm ơn Gấu Nâu.", ["s3"])], parts),
            Interpreted(deed, new GroundedAnswerClaim("Vì Thỏ Trắng khóc khi mất củ cà rốt.", ["s1"])) with { Parts = parts });
        _verifier.SetupSequence(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "wrong cause", [2]))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));

        Assert.Equal("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới. Vì Thỏ Trắng khóc khi mất củ cà rốt.", (await Ask()).ResponseText);
    }

    [Fact]
    public async Task WhenTheRewriteIsRefusedToo_TheSoundPartIsStillTold()
    {
        Hears("nhân vật vừa làm gì và tại sao bạn ấy lại làm như vậy");
        GroundedQuestionPart[] parts = [new("nhân vật vừa làm gì", true), new("tại sao bạn ấy lại làm như vậy", true)];
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
            [new GroundedAnswerClaim("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", ["s2"]), new GroundedAnswerClaim("Vì Thỏ Trắng cảm ơn Gấu Nâu.", ["s3"])], parts));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "wrong cause", [2]));

        Assert.Equal($"Gấu Nâu tặng Thỏ Trắng củ cà rốt mới. {StorytellingFixedReplies.LeftOutText}", (await Ask()).ResponseText);
    }

    [Fact]
    public async Task ARefusedAnswer_IsNotRewrittenTwice()
    {
        Hears("tại sao hành động đó lại quan trọng đối với câu chuyện");
        Interprets("Củ cà rốt mới giúp Thỏ Trắng hết buồn.", "s2");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "far fetched"));
        Assert.NotEqual("grounded_ai", (await Ask()).AnswerSource);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task AfterTheWholeStory_TheEndingIsSomethingAlreadyHeard()
    {
        Hears("đoạn cuối câu chuyện xảy ra chuyện gì");
        await Ask();
        Log(TelemetryEventType.TtsCompleted, new { sceneIndex = 3, segmentOrder = 0, playedFullSegment = true });
        await Ask();
        Assert.All(_asked.SkipLast(1), request => Assert.False(request.HeardToTheEnd));
        Assert.True(_asked[^1].HeardToTheEnd);
    }

    // ---- Đếm và kể tên ----

    private static GroundedAnswerDraft Lists(string text, string[] listed, string status = GroundedAnswerStatuses.Answered, params string[] cited) =>
        new(status, [new GroundedAnswerClaim(text, cited.Length > 0 ? cited : ["s1"])], Listed: listed);

    [Fact]
    public async Task ASectionTheChildFlippedPast_IsKnownToEveryQuestion_ButNotOneNeverOpened()
    {
        // Đoạn 2 chỉ lật qua, không nghe hết: Gấu Nâu chỉ xuất hiện lần đầu ở đó.
        _h.Telemetry.RemoveAll(log => log.EventType == TelemetryEventType.TtsCompleted && log.EventPayload!.Contains("\"sceneIndex\":1"));
        Hears("trong chuyện này có bao nhiêu con vật");
        await Ask();
        Assert.Contains(_asked[^1].HeardSentences!, sentence => sentence.Text.Contains("tặng Thỏ Trắng"));

        // Chưa từng mở đoạn 2 thì vẫn giữ kín.
        _h.Telemetry.RemoveAll(log => log.EventType == TelemetryEventType.PageViewed && log.EventPayload!.Contains("\"page\":2"));
        await Ask();
        Assert.DoesNotContain(_asked[^1].HeardSentences!, sentence => sentence.Text.Contains("tặng Thỏ Trắng"));
    }

    /// <summary>Vừa mở truyện: mới nghe được một chút đoạn đầu, hoặc chưa nghe gì.</summary>
    private Task<StorytellingInteractResponseDto> AskAtTheStart(double heard)
    {
        _h.Telemetry.Clear();
        if (heard > 0) Log(TelemetryEventType.PageViewed, new { page = 1 });
        _turn++;
        return Sut().InteractVoiceAsync(ReadingHarness.Child, _session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt-{_turn}", TurnId = $"turn-{_turn}", PackageRevision = 0, CalledByName = true, CurrentPage = 1,
            SceneId = _scenes[0].Id, SegmentId = _segments[0].Id, HeardTextRatio = heard, Audio = [1, 2, 3]
        });
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0)]
    public async Task HowManyCharacters_IsAnsweredAsSoonAsTheStoryOpens(double heard)
    {
        Hears("trong câu chuyện này có bao nhiêu nhân vật");
        Drafts(Lists("Truyện có ba nhân vật là Thỏ Trắng, Gấu Nâu và Cáo Đỏ.", ["Thỏ Trắng", "Gấu Nâu", "Cáo Đỏ"]));

        var reply = await AskAtTheStart(heard);

        Assert.Equal(("Truyện có ba nhân vật là Thỏ Trắng, Gấu Nâu và Cáo Đỏ.", false), (reply.ResponseText, reply.IsFallback));
        Assert.Equal(4, Assert.Single(_asked).HeardSentences!.Count);
        Assert.True(_asked[0].HeardToTheEnd);
    }

    [Theory]
    // AI kể thêm việc, đếm sai, kể thiếu tên hay quên dẫn câu: lời nói ra vẫn chỉ có con số và đủ tên.
    [InlineData("Truyện có hai nhân vật là Thỏ Trắng, Gấu Nâu tặng cà rốt và Cáo Đỏ đứng đợi ở cửa rừng.", "s1")]
    [InlineData("Truyện có Thỏ Trắng và Gấu Nâu.")]
    public async Task NamingTheWholeCast_NeverTellsWhatHappensLater(string drafted, params string[] cited)
    {
        Hears("truyện này có mấy nhân vật");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim(drafted, cited)], Listed: ["Thỏ Trắng", "Gấu Nâu", "Cáo Đỏ"]));
        Assert.Equal("Truyện có ba nhân vật là Thỏ Trắng, Gấu Nâu và Cáo Đỏ.", (await AskAtTheStart(0.3)).ResponseText);
    }

    [Theory]
    [InlineData]
    [InlineData("Thỏ Trắng", "Sói Xám")]
    public async Task TheWholeCast_WithoutNamesFromTheStory_IsNotSaid(params string[] listed)
    {
        Hears("truyện này có mấy nhân vật");
        Drafts(Lists("Cáo Đỏ đứng đợi Thỏ Trắng ở cửa rừng.", listed));
        var reply = await AskAtTheStart(0.3);
        Assert.True(reply.IsFallback);
        Assert.DoesNotContain("Cáo Đỏ", reply.ResponseText);
    }

    [Theory]
    [InlineData("vì sao thỏ trắng khóc")]
    [InlineData("tới giờ mình đã gặp bao nhiêu nhân vật")]
    [InlineData("đoạn này có mấy nhân vật")]
    [InlineData("có bao nhiêu nhân vật đã giúp thỏ trắng")]
    [InlineData("vì sao thỏ trắng khóc và truyện có bao nhiêu nhân vật")]
    public async Task EveryOtherQuestion_StillKnowsOnlyWhatWasHeard(string question)
    {
        Hears(question);
        await Ask();
        Assert.All(_asked, request => Assert.DoesNotContain(request.HeardSentences!, sentence => sentence.Text.Contains("Cáo Đỏ")));
    }

    [Theory]
    [InlineData("trong câu chuyện này có bao nhiêu nhân vật", true)]
    [InlineData("câu chuyện có tất cả mấy nhân vật vậy tale", true)]
    [InlineData("bao nhiêu nhân vật trong truyện", true)]
    [InlineData("số lượng nhân vật trong câu chuyện là bao nhiêu", true)]
    [InlineData("kể tên các nhân vật trong truyện này", true)]
    [InlineData("truyện này có những nhân vật nào", true)]
    [InlineData("trong truyện có những ai", true)]
    [InlineData("truyện có mấy nhân vật và đó là những ai", true)]
    [InlineData("có bao nhiêu nhân vật xuất hiện trong câu chuyện này", true)]
    [InlineData("nhân vật chính là ai", false)]
    [InlineData("những nhân vật nào đã giúp thỏ trắng", false)]
    [InlineData("con thích các nhân vật trong truyện", false)]
    [InlineData("nãy giờ có mấy nhân vật rồi", false)]
    [InlineData("đoạn 2 có mấy nhân vật", false)]
    [InlineData("truyện tên gì và có mấy nhân vật", false)]
    public void AskingForTheWholeCast_IsRecognised(string question, bool expected) =>
        Assert.Equal(expected, StorytellingTopicMatcher.AsksWholeCast(question));

    [Theory]
    [InlineData("nhân vật chính là ai", "Nhân vật chính là Thỏ Trắng.", "ANSWERED", "Thỏ Trắng")]
    [InlineData("có mấy nhân vật phụ", "Truyện có một nhân vật phụ là Gấu Nâu.", "ANSWERED", "Gấu Nâu")]
    [InlineData("truyện này có mấy nhân vật", "Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.", "INTERPRETED", "Thỏ Trắng", "Gấu Nâu")]
    public async Task NamingTheCharacters_IsNotRefusedForWordsTheStoryDoesNotUse(string question, string reply, string status, params string[] listed)
    {
        Hears(question);
        Drafts(Lists(reply, listed, status));
        var response = await Ask();
        Assert.Equal((reply, false), (response.ResponseText, response.IsFallback));
    }

    [Theory]
    [InlineData("Truyện có ba nhân vật là Thỏ Trắng và Gấu Nâu.", "Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.")]
    [InlineData("Truyện có tất cả 1 nhân vật là Thỏ Trắng và Gấu Nâu.", "Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.")]
    public async Task TheNumberSaid_AlwaysMatchesTheNamesListed(string drafted, string reply)
    {
        Hears("truyện này có mấy nhân vật");
        Drafts(Lists(drafted, ["Thỏ Trắng", "Gấu Nâu"]));
        Assert.Equal(reply, (await Ask()).ResponseText);
    }

    [Theory]
    // Hỏi bao nhiêu thì phải nói con số; có cả nhóm ("các em") thì không đếm bừa.
    [InlineData("truyện này có mấy nhân vật", "Truyện có các nhân vật là Thỏ Trắng và Gấu Nâu.", "Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.", "Thỏ Trắng", "Gấu Nâu")]
    [InlineData("kể tên các nhân vật", "Truyện có các nhân vật là Thỏ Trắng và Gấu Nâu.", "Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.", "Thỏ Trắng", "Gấu Nâu")]
    [InlineData("truyện này có mấy nhân vật", "Truyện có hai nhân vật là Thỏ Trắng và các Gấu Nâu.", "Truyện có các nhân vật là Thỏ Trắng và các Gấu Nâu.", "Thỏ Trắng", "các Gấu Nâu")]
    public async Task HowMany_IsAnsweredWithANumber_UnlessAGroupCannotBeCounted(string question, string drafted, string reply, params string[] listed)
    {
        _h.Scenes[1].SceneText = _h.Segments[1].TextContent = "Các Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.";
        Hears(question);
        Drafts(Lists(drafted, listed));
        Assert.Equal(reply, (await Ask()).ResponseText);
    }

    [Theory]
    [InlineData("trong truyện có những con vật nào", "Truyện có ba con vật là Thỏ Trắng, Gấu Nâu và Củ Cà Rốt.", "Củ cà rốt", "Truyện có hai con vật là Thỏ Trắng và Gấu Nâu.", "Thỏ Trắng", "Gấu Nâu")]
    [InlineData("ngoài thỏ trắng ra còn có ai nữa", "Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.", "Thỏ Trắng", "Ngoài Thỏ Trắng ra, truyện còn có Gấu Nâu.", "Gấu Nâu")]
    [InlineData("ngoài thỏ trắng ra còn có ai nữa", "Ngoài Thỏ Trắng ra còn có Gấu Nâu.", "Thỏ Trắng", "Ngoài Thỏ Trắng ra còn có Gấu Nâu.", "Gấu Nâu")]
    public async Task WhatIsNotOfTheKindAsked_IsTakenOutOfTheReply(string question, string drafted, string leftOut, string reply, params string[] listed)
    {
        Hears(question);
        Drafts(Lists(drafted, listed) with { LeftOut = [leftOut] });
        Assert.Equal(reply, (await Ask()).ResponseText);
    }

    [Theory]
    [InlineData("gấu nâu đã làm gì", true, "s2", "s3")]
    [InlineData("gấu nâu có áo màu gì", false, "s2", "s3")]
    [InlineData("bạn nào khóc", false)]
    public async Task TheAiIsPointedAtTheSentencesAboutWhoWasAsked_AtOnceForADeed_ElseWhenItGivesUp(string question, bool atOnce, params string[] sentences)
    {
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []),
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", ["s2"])]));
        await Ask();
        Assert.Equal(atOnce ? sentences : [], _asked[0].ToldAbout ?? []);
        Assert.Equal(sentences, _asked[^1].ToldAbout ?? []);
    }

    [Fact]
    public async Task NamesInTheQuestion_ReachTheAiSpelledAsInTheStory()
    {
        // "mưa xuân" viết thường dễ bị hiểu là thời tiết thay vì bạn Mưa Xuân.
        Hears("gấu nâu đã làm gì với thỏ trắng");
        await Ask();
        Assert.Equal("Gấu Nâu đã làm gì với Thỏ Trắng", _asked[0].Utterance);
    }

    [Fact]
    public async Task SomeoneAlreadyInTheStory_IsNeverOutOfStory_WithoutASecondLook()
    {
        Hears("gấu nâu đã làm gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []),
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", ["s2"])]));
        Assert.Equal("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", (await Ask()).ResponseText);
    }

    [Theory]
    // Câu gần nhất mà nhân vật đó làm gì; câu chỉ giới thiệu ("Gấu Nâu là…") thì không phải việc làm.
    [InlineData("gấu nâu đã làm gì", "Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.")]
    [InlineData("thỏ trắng làm gì", "Thỏ Trắng cảm ơn Gấu Nâu rồi cùng về nhà.")]
    // Tên dài và tên gọi tắt của cùng một nhân vật vẫn là một người.
    [InlineData("bác gấu làm gì", "Bác Gấu Nâu Hiền tặng Thỏ Trắng củ cà rốt mới.")]
    [InlineData("bác gấu nâu đã làm gì", "Bác Gấu Nâu Hiền tặng Thỏ Trắng củ cà rốt mới.")]
    public async Task ADeedTheAiSaysIsNotTold_IsReadStraightFromTheStory(string question, string reply)
    {
        if (reply.StartsWith("Bác")) _scenes[1].SceneText = _segments[1].TextContent = reply;
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        Assert.Equal((reply, false), ((await Ask()) is var said ? said.ResponseText : null, said.IsFallback));
        Assert.Single(_asked);
    }

    [Fact]
    public async Task NobodyDidIt_IsLeftToTheIndependentCheck()
    {
        Hears("ai lấy mất củ cà rốt");
        Answers("Không ai lấy cả, Thỏ Trắng khóc vì mất củ cà rốt.", "s1");
        Assert.False((await Ask()).IsFallback);
    }

    [Fact]
    public async Task ANameHeardInASentenceNotCited_IsJudgedOnEverythingHeard_InsteadOfRefused()
    {
        ClaimVerificationRequest? check = null;
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ClaimVerificationRequest request, CancellationToken _) => check = request)
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));
        Hears("còn ai nữa không");
        Answers("Hết rồi, truyện chỉ có Thỏ Trắng khóc và Gấu Nâu tặng cà rốt.", "s1");
        Assert.False((await Ask()).IsFallback);
        Assert.Equal(3, check!.HeardSentences!.Count);
    }

    [Fact]
    public async Task TheMainCharacter_CanBeNamed_WithoutAList()
    {
        Hears("nhân vật chính là ai");
        Answers("Nhân vật chính của câu chuyện là Thỏ Trắng.", "s1");
        Assert.Equal("Nhân vật chính của câu chuyện là Thỏ Trắng.", (await Ask()).ResponseText);
    }

    [Theory]
    // AI quên kê danh sách thì Core tự đọc tên trong câu đáp.
    [InlineData("Hết rồi, truyện chỉ có ba nhân vật là Thỏ Trắng và Gấu Nâu.", "Hết rồi, truyện chỉ có hai nhân vật là Thỏ Trắng và Gấu Nâu.")]
    [InlineData("Truyện có nhân vật chính là Thỏ Trắng.", "Truyện có nhân vật chính là Thỏ Trắng.")]
    public async Task AListWithoutItsNotes_IsReadFromTheReply(string drafted, string reply)
    {
        Hears("còn ai nữa không");
        Answers(drafted, "s1");
        Assert.Equal(reply, (await Ask()).ResponseText);
    }

    [Fact]
    public async Task ACharacterNotMetYet_IsNeverListed()
    {
        // Chỉ khi hỏi cả truyện mới kể tên người chưa gặp; hỏi "nãy giờ" thì vẫn chỉ tính phần đã nghe.
        Hears("nãy giờ có mấy nhân vật rồi");
        Drafts(Lists("Truyện có hai nhân vật là Thỏ Trắng và Cáo Đỏ.", ["Thỏ Trắng", "Cáo Đỏ"]));
        var response = await Ask();
        Assert.True(response.IsFallback);
        Assert.DoesNotContain("Cáo Đỏ", response.ResponseText);
    }

    [Fact]
    public async Task AList_IsCheckedAgainstEverythingHeard()
    {
        ClaimVerificationRequest? check = null;
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback((ClaimVerificationRequest request, CancellationToken _) => check = request)
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));
        Hears("truyện này có mấy nhân vật");
        Drafts(Lists("Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.", ["Thỏ Trắng", "Gấu Nâu"]));
        await Ask();
        Assert.True(check!.Lists);
        // Core đã đối chiếu con số với số tên; bộ kiểm tra độc lập từng đếm sai rồi loại câu đúng nên không giao cho nó đếm lại.
        Assert.Equal("Truyện có các nhân vật là Thỏ Trắng và Gấu Nâu.", check.Claims.Single().Text);
        Assert.Equal(4, check.HeardSentences!.Count);
    }

    [Fact]
    public async Task ThePreparedCharacterList_IsOnlyUsedWhenTheAiCannotAnswer()
    {
        _packages.Setup(p => p.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, _session.StoryId, ReadingHarness.Version, 0, true, null, null,
                [new StorytellingPackageItemState("char", _scenes[0].Id, 0, null, "st:char1", "Response", "X", null, "Thỏ Trắng là một bạn thỏ.", null, null, "hash",
                    "Ready", "audio/char.wav", "audio/wav", null, ["Thỏ Trắng"])], []));
        Hears("truyện này có mấy nhân vật");
        Drafts(Lists("Truyện có hai nhân vật là Thỏ Trắng và Gấu Nâu.", ["Thỏ Trắng", "Gấu Nâu"]));
        Assert.Contains("Gấu Nâu", (await Ask()).ResponseText);

        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        Assert.Equal("Tới giờ mình đã gặp Thỏ Trắng.", (await Ask()).ResponseText);
    }

    [Theory]
    [InlineData("vậy tại sao bạn lại nói chỉ có hai nhân vật", true)]
    [InlineData("bạn trả lời sai rồi", true)]
    [InlineData("sao tale kể thiếu gấu nâu", true)]
    [InlineData("không đúng rồi còn gấu nâu nữa mà", true)]
    [InlineData("vì sao bạn ấy nói cảm ơn", false)]
    [InlineData("vì sao bạn thỏ nói cảm ơn", false)]
    [InlineData("vì sao thỏ trắng khóc", false)]
    public async Task DoubtingTheLastReply_IsNotAskedAsAReasonInTheStory(string question, bool doubts)
    {
        Hears(question);
        await Ask();
        Assert.Equal(doubts, _asked[0].DoubtsReply);
        if (doubts) Assert.DoesNotContain(StorytellingAnswerFocus.Reason, _asked[0].AnswerFocus ?? []);
        if (doubts) Assert.False(_asked[0].MayAskBack);
    }

    private void HearsTheEnding() =>
        Log(TelemetryEventType.TtsCompleted, new { sceneIndex = 3, segmentOrder = 0, playedFullSegment = true });

    [Theory]
    [InlineData(true, StorytellingAfterStory.UnknownText)]
    [InlineData(false, "Phần truyện mình vừa nghe chưa nhắc tới điều này. Mình nghe tiếp xem sao nhé.")]
    public async Task SomethingTheStoryNeverTells_IsNotPutOffToTheRest_WhenNothingIsLeft(bool heardAll, string reply)
    {
        if (heardAll) HearsTheEnding();
        Hears("nhân vật có một chiếc máy bay không");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var response = await Ask(scene: heardAll ? 3 : 2);

        Assert.Equal((reply, true), (response.ResponseText, response.IsFallback));
        // Đổi lời thì không được phát bản thu của câu cũ.
        Assert.Equal(heardAll ? null : "not-told", response.ReplyKey);
        if (heardAll) Assert.NotNull(response.ResponseAudioUrl);
    }

    [Fact]
    public async Task AnAnswerThatCouldNotBeChecked_AtTheEnd_DoesNotClaimTheStoryNeverTellsIt()
    {
        HearsTheEnding();
        Hears("vì sao thỏ trắng khóc");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "not told"));

        Assert.Equal("Mình chưa có lời đáp cho câu này.", (await Ask(scene: 3)).ResponseText);
    }

    [Theory]
    [InlineData(true, "Không có gì đâu em.")]
    [InlineData(false, "Không có gì đâu em. Mình nghe tiếp nhé.")]
    public async Task SmallTalk_PromisesMoreStory_OnlyWhileThereIsMore(bool atTheEnd, string reply)
    {
        if (atTheEnd) HearsTheEnding();
        Hears("cảm ơn bạn");
        Assert.Equal(reply, (await Ask(scene: atTheEnd ? 3 : 2)).ResponseText);
    }

    [Theory]
    [InlineData("nhân vật có một chiếc máy bay không", "not-told")]
    [InlineData("có phải thỏ trắng đã đi lên mặt trăng không", "not-told")]
    [InlineData("đoạn 3 có xảy ra chuyện gì với bác tài xế không", "not-told")]
    [InlineData("thủ đô nước pháp ở đâu", "off-topic")]
    public async Task AskingAboutTheStory_IsNeverCalledOffTopic(string question, string reply)
    {
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []));
        Assert.Equal(reply, (await Ask()).ReplyKey);
    }

    [Theory]
    [InlineData("hãy chỉ ra hai chi tiết thỏ trắng và củ cà rốt có liên quan")]
    [InlineData("hãy cho biết việc gấu nâu tặng củ cà rốt")]
    public async Task ARequestIsNotMistakenForTheChildRetelling(string request)
    {
        Hears(request);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        Assert.NotEqual(StorytellingRetellPolicy.AcknowledgeText, (await Ask()).ResponseText);
    }

    // ---- Đủ ý ----

    private static GroundedAnswerDraft Draft(string[] quotes, params (string Text, string Cited)[] claims) => new(
        GroundedAnswerStatuses.Answered, [.. claims.Select(claim => new GroundedAnswerClaim(claim.Text, [claim.Cited]))],
        [.. quotes.Select(quote => new GroundedQuestionPart(quote.TrimEnd('!'), !quote.EndsWith('!')))]);

    [Fact]
    public async Task PartTheAiMissed_IsAskedForOnceMore()
    {
        Hears("vì sao thỏ trắng khóc và gấu nâu đã làm gì");
        Drafts(
            Draft(["vì sao thỏ trắng khóc"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")),
            Draft(["vì sao thỏ trắng khóc", "gấu nâu đã làm gì"],
                ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")));

        var reply = await Ask();

        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt. Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", reply.ResponseText);
        Assert.Equal(2, _asked.Count);
        Assert.Null(_asked[0].MissedParts);
        Assert.NotEmpty(_asked[1].MissedParts!);
    }

    [Fact]
    public async Task PartStillMissing_IsSaidOpenly_AndTriedOnlyOnce()
    {
        Hears("vì sao thỏ trắng khóc và gấu nâu đã làm gì");
        Drafts(Draft(["vì sao thỏ trắng khóc"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")));

        var reply = await Ask();

        Assert.Equal($"Thỏ Trắng khóc vì mất củ cà rốt. {StorytellingFixedReplies.LeftOutText}", reply.ResponseText);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task PartTheStoryDoesNotTell_IsSaidOpenly_WithoutAskingTheAiAgain()
    {
        Hears("vì sao thỏ trắng khóc và nhà bạn ấy màu gì");
        Drafts(Draft(["vì sao thỏ trắng khóc", "nhà bạn ấy màu gì!"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")));

        var reply = await Ask();

        Assert.EndsWith(StorytellingFixedReplies.LeftOutText, reply.ResponseText);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task OneUnsoundPart_DoesNotLoseTheSoundOne()
    {
        Hears("vì sao thỏ trắng khóc và gấu nâu đã làm gì");
        Drafts(Draft(["vì sao thỏ trắng khóc", "gấu nâu đã làm gì"],
            ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Gấu Nâu bay lên mặt trăng hái sao cùng Hổ Vằn.", "s2")));

        var reply = await Ask();

        Assert.Equal($"Thỏ Trắng khóc vì mất củ cà rốt. {StorytellingFixedReplies.LeftOutText}", reply.ResponseText);
    }

    [Fact]
    public async Task ClaimTheCheckerRefuses_IsDroppedAlone_AndNeverSpoken()
    {
        Hears("vì sao thỏ trắng khóc và gấu nâu đã làm gì");
        Drafts(Draft(["vì sao thỏ trắng khóc", "gấu nâu đã làm gì"],
            ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "second", [2]));

        var reply = await Ask();

        Assert.Equal($"Thỏ Trắng khóc vì mất củ cà rốt. {StorytellingFixedReplies.LeftOutText}", reply.ResponseText);

        // Không rõ ý nào sai thì không dùng ý nào.
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "unsure"));
        Assert.NotEqual("grounded_ai", (await Ask()).AnswerSource);
    }

    [Fact]
    public async Task CheckerIsAskedOnlyAboutTheAnsweredParts()
    {
        Hears("nhà thỏ trắng màu gì và vì sao bạn ấy khóc");
        Drafts(Draft(["nhà thỏ trắng màu gì!", "vì sao bạn ấy khóc"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")));

        await Ask();

        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(r => r.Question == "vì sao bạn ấy khóc"), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task SectionWithNoClaimOfItsOwn_IsAskedForOnceMore()
    {
        Hears("nội dung đoạn 1 và đoạn 2 là gì");
        Drafts(
            Draft(["đoạn 1", "đoạn 2"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")),
            Draft(["đoạn 1", "đoạn 2"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")));

        var reply = await Ask();

        Assert.Equal(["đoạn 2"], _asked[1].MissedParts);
        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt. Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", reply.ResponseText);
    }

    [Fact]
    public void Coverage_DoesNotCallACompleteAnswerIncomplete()
    {
        GroundedSentenceInput[] heard = [new("s1", 0, "Thỏ Trắng khóc.")];
        Assert.Empty(StorytellingSpokenRequest.Missed("thỏ trắng tốt bụng quá vì sao bạn ấy khóc", [new("vì sao bạn ấy khóc", true)], heard, "Thỏ Trắng khóc vì mất cà rốt."));
        Assert.Empty(StorytellingSpokenRequest.Missed("nội dung đoạn 1 và đoạn 2 là gì", [new("đoạn 1", true), new("đoạn 2", true)], heard));
        // Khen rồi hỏi tiếp bằng "bạn ấy": vẫn là hỏi về Thỏ Trắng dù lời đáp không nhắc lại tên.
        Assert.Empty(StorytellingSpokenRequest.Missed("thỏ trắng tốt bụng quá vì sao bạn ấy khóc", [new("vì sao bạn ấy khóc", true)], heard, "Vì mất củ cà rốt."));
    }

    [Theory]
    [InlineData("đoạn 2 và đoạn 4 kể gì")]
    [InlineData("nội dung đoạn 4 và đoạn 2 là gì")]
    public async Task SectionNotReachedYet_IsLeftOutOfTheQuestion_AndSaidAloud(string heard)
    {
        Hears(heard);
        Drafts(Draft(["đoạn 2"], ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s1")));

        var reply = await Ask();

        Assert.DoesNotContain("4", Assert.Single(_asked).Utterance);
        Assert.Equal($"Gấu Nâu tặng Thỏ Trắng củ cà rốt mới. {StorytellingFixedReplies.LeftOutText}", reply.ResponseText);
    }

    [Fact]
    public async Task SectionNotReachedYet_IsAlsoSaidAloud_WhenThePreparedSummaryAnswers()
    {
        _packages.Setup(p => p.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, _session.StoryId, ReadingHarness.Version, 0, true, null, null,
            [
                new("s1-recap", _scenes[1].Id, 1, null, StorytellingAudioCatalog.Recap, "Response", "X", null, "Gấu Nâu giúp Thỏ Trắng.",
                    null, null, "hash", "Ready", "a.wav", "audio/wav", null)
            ]));
        Hears("đoạn 2 và đoạn 4 kể gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var reply = await Ask();

        Assert.Equal($"Gấu Nâu giúp Thỏ Trắng. {StorytellingFixedReplies.LeftOutText}", reply.ResponseText);
    }

    [Theory]
    [InlineData("ai là nhân vật chính", true)]
    [InlineData("nhân vật chính của truyện này là ai", true)]
    [InlineData("nhân vật chính làm gì", false)]
    public void AskingWhoTheMainCharactersAre_IsRecognised(string question, bool expected) =>
        Assert.Equal(expected, StorytellingTopicMatcher.AsksCharacters(question));

    [Fact]
    public async Task SecondDraftThatAnswersLess_DoesNotReplaceTheFirst()
    {
        Hears("vì sao thỏ trắng khóc và gấu nâu đã làm gì");
        Drafts(
            Draft(["vì sao thỏ trắng khóc"], ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")),
            Draft(["vì sao thỏ trắng khóc!", "gấu nâu đã làm gì!"], ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")));

        var reply = await Ask();

        Assert.Equal(2, _asked.Count);
        Assert.StartsWith("Thỏ Trắng khóc vì mất củ cà rốt.", reply.ResponseText);
    }

    [Fact]
    public async Task PageCountComesFromTheStoryData_SoTheAiCheckerNeitherSeesNorRefusesIt()
    {
        Hears("còn mấy trang nữa và vì sao thỏ trắng khóc");
        Drafts(Draft(["còn mấy trang nữa", "vì sao thỏ trắng khóc"],
            ("Mình đang ở trang 3, còn 1 trang nữa là hết truyện.", "info1"), ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "unsure", [1]));

        var reply = await Ask();

        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(r => r.Claims.Count == 1 && r.Claims[0].Text.StartsWith("Thỏ") && r.Question == "vì sao thỏ trắng khóc"), It.IsAny<CancellationToken>()));
        Assert.Equal($"Mình đang ở trang 3, còn 1 trang nữa là hết truyện. {StorytellingFixedReplies.LeftOutText}", reply.ResponseText);
    }

    [Theory]
    [InlineData("vì sao thỏ trắng khóc", "vì sao thỏ trắng khóc", "")]
    [InlineData("vì sao thỏ trắng khóc và gấu nâu làm gì", "vì sao thỏ trắng khóc", "ACTION,Gấu Nâu")]
    [InlineData("vì sao thỏ trắng và gấu nâu buồn", "vì sao thỏ trắng buồn", "Gấu Nâu")]
    [InlineData("em không hỏi thỏ trắng em hỏi gấu nâu làm gì cơ", "gấu nâu làm gì", "")]
    [InlineData("vì sao thỏ trắng khóc", null, "")]
    public void Coverage_ComparesTheQuotesWithWhatWasSaid(string said, string? quotes, string missed) =>
        Assert.Equal(missed, string.Join(',', StorytellingSpokenRequest.Missed(said,
            quotes?.Split('|').Select(quote => new GroundedQuestionPart(quote, true)).ToArray(),
            [new GroundedSentenceInput("s1", 0, "Thỏ Trắng khóc."), new GroundedSentenceInput("s2", 1, "Rồi Gấu Nâu tới.")])));

    [Fact]
    public async Task TitleTogetherWithAnotherQuestion_GoesToTheAiWithTheTitle()
    {
        Hears("truyện này tên là gì và vì sao thỏ trắng khóc");
        await Ask();
        Assert.Contains(Assert.Single(_asked).Facts, fact => fact.Statement.StartsWith("Truyện này tên là"));
    }

    [Fact]
    public async Task HowMuchIsLeftTogetherWithAnotherQuestion_GoesToTheAiWithThePageCount()
    {
        Hears("truyện sắp hết chưa và vì sao thỏ trắng khóc");
        await Ask();
        Assert.Contains(Assert.Single(_asked).Facts, fact => fact.Statement.Contains("còn 1 trang"));
    }

    [Fact]
    public async Task ScreenShowsWhatTaleHeard_ButTheLogDoesNot()
    {
        Hears("vì sao thỏ trắng khóc");
        Assert.Equal("vì sao thỏ trắng khóc", (await Ask()).HeardText);
        Assert.DoesNotContain(_h.Telemetry, log => log.EventPayload!.Contains("khóc"));
    }

    [Fact]
    public async Task LongQuestion_IsNotRefused()
    {
        var said = "vì sao thỏ trắng khóc " + string.Join(' ', Enumerable.Repeat("bạn ấy đứng bên gốc cây to ngoài bìa rừng", 7));
        Assert.True(said.Length is > 240 and < 400);
        Hears(said);
        Assert.Equal("grounded_ai", (await Ask()).AnswerSource);
    }

    // ---- Xin chuyển đoạn bằng lời lạ: AI hiểu ngay trong lần gọi trả lời, không gọi thêm ----

    [Fact]
    public async Task UnusualWayOfAskingForAPage_IsUnderstoodByTheSameAiCall()
    {
        Hears("bế em qua bức tranh thứ hai với");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.GoTo, [], GoToPage: 2));

        var reply = await Ask();

        Assert.Equal(StorytellingActions.ReplaySegment, reply.Action);
        Assert.Equal([2], reply.ReplayPages);
        Assert.Equal(new StorytellingPagePosition(3, 3, Last: 4), Assert.Single(_asked).At);
        _verifier.Verify(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Đã là câu hỏi thì AI phải trả lời, không được hiểu thành xin chuyển đoạn.</summary>
    [Theory]
    [InlineData("bức tranh thứ hai kể chuyện gì")]
    [InlineData("bức tranh thứ hai có gì")]
    [InlineData("bức tranh nào có gấu nâu")]
    [InlineData("vì sao ở bức tranh thứ hai thỏ trắng lại vui")]
    public async Task AQuestionAboutAPage_IsNeverTakenAsARequestToMove(string question)
    {
        Hears(question);

        Assert.Equal("grounded_ai", (await Ask()).AnswerSource);
        Assert.Null(Assert.Single(_asked).At);
    }

    [Theory]
    [InlineData(4)] // chưa nghe tới: AI hiểu đúng cũng không được mở
    [InlineData(null)]
    [InlineData(0)]
    public async Task AiCannotOpenAPageTheChildHasNotReached(int? page)
    {
        Hears("bế em qua bức tranh thứ tư với");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.GoTo, [], GoToPage: page));

        var reply = await Ask();

        Assert.Null(reply.ReplayPages);
        Assert.True(reply.IsFallback);
    }

    // ---- Hỏi nội dung cả truyện: luôn có lời đáp từ phần đã nghe ----

    /// <summary>Gặp thật: "Kể chuyện ơi" bị ghi thành "kể chuyện đời" và dính vào câu hỏi.</summary>
    [Theory]
    [InlineData("kể chuyện đời vậy nội dung của câu chuyện này là gì")]
    [InlineData("bạn kể chuyện trời nội dung truyện là gì")]
    [InlineData("vậy nội dung của câu chuyện này là gì")]
    [InlineData("rồi câu chuyện này kể cái gì vậy")]
    [InlineData("cua truyền đời nội dung của câu chuyện này là gì")]
    [InlineData("kể tóm lại giùm em từ đầu tới giờ")]
    public async Task WhatTheStoryIsAbout_IsUnderstood_EvenWithStrayWordsInFront(string said)
    {
        Hears(said);
        Answers("Thỏ Trắng khóc vì mất củ cà rốt. Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s1", "s2");

        var reply = await Ask();

        Assert.Equal((StorytellingIntents.StoryContent, "grounded_ai"), (reply.ResolvedIntent, reply.AnswerSource));
    }

    [Fact]
    public async Task SummaryIsCheckedAgainstEverythingHeard_NotOnlyTheCitedScenes()
    {
        Hears("nội dung của câu chuyện này là gì");
        Answers("Thỏ Trắng cảm ơn Gấu Nâu rồi cùng về nhà.", "s3");

        await Ask();

        _verifier.Verify(v => v.VerifyAsync(
            It.Is<ClaimVerificationRequest>(r => r.HeardSentences!.Select(s => s.SceneIndex).SequenceEqual(new[] { 0, 1, 2 })), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RefusedSummary_IsReplacedByTheStorysOwnSentences()
    {
        Hears("nội dung của câu chuyện này là gì");
        Answers("Thỏ Trắng khóc vì mất củ cà rốt.", "s1", "s2");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "unsupported detail in claim"));

        var reply = await Ask();

        Assert.False(reply.IsFallback);
        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt. Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", reply.ResponseText);
        Assert.Equal("story_data", reply.AnswerSource);
        Assert.DoesNotContain("Cáo Đỏ", reply.ResponseText);
    }

    [Fact]
    public async Task SummaryWithoutAnyAiAnswer_StillTellsWhatWasHeard()
    {
        Hears("nội dung của câu chuyện này là gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var reply = await Ask();

        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt. Gấu Nâu tặng Thỏ Trắng củ cà rốt mới. Thỏ Trắng cảm ơn Gấu Nâu rồi cùng về nhà.", reply.ResponseText);
    }

    [Fact]
    public async Task RefusedSectionSummary_UsesOnlyThatSection()
    {
        Hears("nội dung đoạn 2 là gì");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "unsure"));

        Assert.Equal("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", (await Ask()).ResponseText);
    }

    /// <summary>Hỏi một chi tiết riêng thì câu truyện bất kỳ không phải lời đáp: không đọc thay.</summary>
    [Fact]
    public async Task RefusedDetail_IsNotReplacedByStorySentences()
    {
        Hears("đoạn 2 vì sao gấu nâu tặng cà rốt");
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "unsure"));

        Assert.NotEqual("story_data", (await Ask()).AnswerSource);
    }

    [Fact]
    public async Task OneRefusedClaimOfASingleQuestion_DoesNotLoseTheOthers()
    {
        Hears("vì sao thỏ trắng khóc");
        Drafts(Draft(["vì sao thỏ trắng khóc"],
            ("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")));
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(false, "second", [2]));

        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt.", (await Ask()).ResponseText);
    }

    private static GroundedAnswerDraft Explained(params (string Text, string Cited)[] claims) => new(
        GroundedAnswerStatuses.Interpreted, [.. claims.Select(claim => new GroundedAnswerClaim(claim.Text, [claim.Cited]))]);

    [Fact]
    public async Task AnExplanation_LosesOnlyTheSentenceThatIsMadeUp()
    {
        Hears("vì sao thỏ trắng khóc");
        Drafts(Explained(("Thỏ Trắng khóc vì mất củ cà rốt.", "s1"), ("Lúc đó Hổ Vằn đã lấy trộm cà rốt.", "s1")));

        var reply = await Ask();

        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt.", reply.ResponseText);
        Assert.Single(_asked);
    }

    /// <summary>Câu đầu là câu trả lời: nó sai thì phần giảng thêm không đứng một mình được.</summary>
    [Fact]
    public async Task AnExplanation_WithoutItsAnswer_IsWrittenAgain()
    {
        Hears("vì sao thỏ trắng khóc");
        Drafts(Explained(("Thỏ Trắng khóc vì Hổ Vằn lấy trộm cà rốt.", "s1"), ("Gấu Nâu tặng Thỏ Trắng củ cà rốt mới.", "s2")),
            Explained(("Thỏ Trắng khóc vì mất củ cà rốt.", "s1")));

        Assert.Equal("Thỏ Trắng khóc vì mất củ cà rốt.", (await Ask()).ResponseText);
        Assert.Equal(2, _asked.Count);
    }

    /// <summary>Gặp thật: "cỏ dại là gì" bị coi là chuyện ngoài truyện dù truyện có kể tới cỏ dại.</summary>
    [Theory]
    [InlineData("củ cà rốt là gì", 2)]
    [InlineData("củ rốt là cái gì", 2)]
    [InlineData("máy tính là gì", 1)]
    public async Task AWordOfTheStory_IsExplained_NotCalledOffTopic(string question, int calls)
    {
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.OutOfStory, []), new GroundedAnswerDraft(GroundedAnswerStatuses.Chat,
            [new GroundedAnswerClaim("Củ cà rốt là loại củ màu cam ăn rất giòn.", []), new GroundedAnswerClaim("Thỏ Trắng khóc vì mất củ cà rốt.", ["s1"])]));

        var reply = await Ask();

        Assert.Equal(calls, _asked.Count);
        Assert.Equal(calls == 2, reply.ResponseText!.StartsWith("Củ cà rốt là loại củ màu cam"));
        Assert.Equal(calls == 1, _asked[0].MayAskBack);
    }

    /// <summary>Gặp thật: "tại sao phải hít thở sâu" bị trả lời là chưa kể, dù truyện dạy hít thở để hết giận.</summary>
    [Theory]
    [InlineData("tại sao phải hít thở sâu", "s2,s3")]
    [InlineData("chiếc lọ thần kỳ là gì", "s1")]
    [InlineData("tại sao trời mưa", "")]
    public void SentencesThatShareTheQuestionsWords_AreFound(string question, string found) =>
        Assert.Equal(found, string.Join(',', StorytellingStoryWords.SentencesSharingWordsWith(question,
        [
            new("s1", 0, "Thầy đưa cho Bíp một chiếc lọ thổi bong bóng thần kỳ."), new("s2", 0, "Bíp hít vào một hơi thật sâu bằng mũi."),
            new("s3", 0, "Thầy dạy bài tập hít thở."), new("s4", 0, "Mũi Bíp hết nóng.")
        ]) ?? []));

    /// <summary>Câu "vì sao" luôn được xét như lời giảng giải, dù AI ghi là truyện nói thẳng; câu khác vẫn xét từng chi tiết.</summary>
    [Theory]
    [InlineData("vì sao thỏ trắng khóc", true)]
    [InlineData("thỏ trắng bị mất gì", false)]
    public async Task AReason_IsReviewedAsAnExplanation(string question, bool interprets)
    {
        Hears(question);
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim("Thỏ Trắng khóc vì mất củ cà rốt.", ["s1"])]));

        await Ask();

        _verifier.Verify(v => v.VerifyAsync(It.Is<ClaimVerificationRequest>(request => request.Interprets == interprets), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void ALongExplanation_KeepsItsFirstSentences()
    {
        var one = "Cún Bông Vàng lo lắng vì " + string.Concat(Enumerable.Repeat("bóng tối bao quanh con ngõ, ", 4)) + "và chú đã đi lạc.";
        var check = StorytellingGroundedAnswerVerifier.VerifyInterpreted(Explained((one, "s3"), (one, "s2"), (one, "s2")), LostPuppy);

        Assert.True(check.IsValid);
        Assert.Equal(2, check.VerifiedClaims!.Count);
        Assert.Equal(["s3", "s2"], check.CitedFactIds);
    }

    private static readonly GroundedSentenceInput[] LostPuppy =
    [
        new("s1", 0, "Chú Cún Bông Vàng mải mê đuổi theo bướm."), new("s2", 0, "Chú nhận ra mình đã đi lạc quá xa ngôi nhà của mình giữa buổi hoàng hôn cuối ngày."),
        new("s3", 1, "Bóng tối làm Cún Bông Vàng lo lắng."), new("s4", 2, "Bác Đèn Đường Xanh soi sáng con ngõ."),
        new("s5", 3, "Cún Bông Vàng đã về đến sân nhà.")
    ];

    private static GroundedVerificationResult CheckSummary(string text, string unheard, bool summary, params string[] cited) =>
        StorytellingGroundedAnswerVerifier.VerifyDeterministic(
            new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim(text, cited)]), [], [],
            StorytellingIntentResolver.NormalizeText(unheard), "tóm tắt truyện",
            StorytellingIntentResolver.NormalizeText(string.Join(' ', LostPuppy.Select(s => s.Text))), LostPuppy,
            allowAntecedentContext: true, causeIsCheckedLater: true, summarizesStory: summary);

    /// <summary>Gặp thật: lời tóm đúng bị bác vì "Cuối" viết hoa đầu câu, vì chữ "giúp" tình cờ có ở phần sau, vì tên nằm ở cảnh khác.</summary>
    [Theory]
    [InlineData("Cuối cùng, Cún Bông Vàng đã về đến sân nhà.", "", "s5")]
    [InlineData("Cún Bông Vàng mải đuổi bướm nên bị lạc và được Bác Đèn Đường Xanh soi sáng giúp.", "Chị Mèo Mướp giúp cún.", "s2")]
    public void CorrectSummary_IsNotRefusedByTheWordRules(string text, string unheard, params string[] cited) =>
        Assert.Equal(string.Empty, CheckSummary(text, unheard, summary: true, cited).FailureReason);

    [Fact]
    public void OrdinaryWordOpeningASentence_IsNotACharacter() =>
        Assert.True(CheckSummary("Bóng tối bao quanh Cún Bông Vàng.", "", summary: false, "s2", "s3").IsValid);

    /// <summary>Nới cho lời tóm vẫn không cho nhân vật chưa gặp, phủ định tự thêm, bài học tự nghĩ hay chuyện bịa.</summary>
    [Theory]
    [InlineData("Cún Bông Vàng được Chị Mèo Mướp đưa về sân nhà.")]
    [InlineData("Cún Bông Vàng không về đến sân nhà.")]
    [InlineData("Bài học là Cún Bông Vàng đi lạc.")]
    [InlineData("Cún Bông Vàng bay lên mặt trăng hái sao rồi cưỡi rồng.")]
    public void SummaryStillCannotInvent(string text) =>
        Assert.False(CheckSummary(text, "Chị Mèo Mướp dẫn đường.", summary: true, "s1", "s5").IsValid);

    [Fact]
    public async Task OwnWords_PreferSentencesAboutCharacters_AndStayShort()
    {
        const string scenery = "Nắng vàng trải dài khắp cánh rừng rộng lớn và những ngọn gió chiều thổi rì rào qua từng tán lá xanh mướt bên dòng suối nhỏ.";
        foreach (var at in new[] { 0, 1, 2 }) _segments[at].TextContent = _scenes[at].SceneText = $"{scenery} {_scenes[at].SceneText}";
        Hears("nội dung của câu chuyện này là gì");
        Drafts(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));

        var reply = await Ask();

        Assert.DoesNotContain("Nắng vàng", reply.ResponseText);
        Assert.StartsWith("Thỏ Trắng khóc vì mất củ cà rốt.", reply.ResponseText);

        foreach (var at in new[] { 0, 1, 2 }) _segments[at].TextContent = _scenes[at].SceneText = $"Thỏ Trắng thấy {scenery.ToLowerInvariant()}";
        Hears("nội dung của câu chuyện này là gì");
        Assert.True((await Ask()).ResponseText!.Length <= StorytellingGroundedAnswerVerifier.MaxAnswerLength);
    }
}
