using System.Text.Json;
using Moq;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>Bộ tình huống TC01–TC18 của trợ lý kể chuyện, chạy trên một truyện bốn đoạn có kho câu đã duyệt.</summary>
public sealed class StorytellingAssistantCasesTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IWakePhraseRecognizer> _wake = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly Mock<IStorytellingGroundedAnswerComposer> _composer = new();
    private readonly Mock<IStorytellingClaimVerifier> _verifier = new();
    private readonly Mock<IStorytellingAiDispatchLimiter> _limiter = new();
    private readonly Mock<IStorytellingAiConsent> _consent = new();
    private readonly Mock<ITtsProvider> _tts = new();
    private readonly Mock<IAudioQualityGate> _audioGate = new();
    private readonly List<GroundedAnswerRequest> _asked = [];
    private readonly StoryScene[] _scenes;
    private readonly StorySegment[] _segments;
    private readonly ReadingSession _session;
    private ChildStorytellingService? _service;
    private int _turn;

    private static readonly string[] Story =
    [
        "Thỏ Trắng và Sóc Nhỏ sống cạnh nhau ở bìa rừng. Buổi sáng, Thỏ Trắng gõ cửa rủ Sóc Nhỏ đi hái nấm.",
        "Sóc Nhỏ làm mất chiếc giỏ mây nên ngồi khóc bên gốc sồi. Thỏ Trắng tiến lại hỏi thăm rồi cùng Sóc Nhỏ tìm chiếc giỏ.",
        "Hai bạn thấy Nhím Con giữ chiếc giỏ trong hang tối. Nhím Con xin lỗi rồi trả giỏ.",
        "Cả ba cùng nấu một nồi súp nấm thật to."
    ];

    public StorytellingAssistantCasesTests()
    {
        _scenes = Story.Select((text, index) => _h.AddScene(index, text)).ToArray();
        _segments = _scenes.Select(scene => _h.AddSegment(scene, 0, scene.SceneText)).ToArray();
        _session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child, VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
            StorytellingSettings = new StorytellingSettings(true, StorytellingVoiceInputMode.HandsFree, false).ToJson()
        });
        _packages.Setup(p => p.LoadApprovedForVersionAsync(_session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, _session.StoryId, ReadingHarness.Version, 1, true, null, null,
            [
                Item(0, StorytellingAudioCatalog.Recap, "Thỏ Trắng rủ Sóc Nhỏ đi hái nấm."),
                Item(0, StorytellingAudioCatalog.Explain, "Bạn bè hay rủ nhau làm việc vui."),
                Item(0, "st:qa1", "Thỏ Trắng gõ cửa rủ Sóc Nhỏ đi hái nấm.", "Thỏ Trắng đã làm gì vào buổi sáng?", "Buổi sáng Thỏ Trắng làm gì?"),
                Item(0, "st:qa2", "Hai bạn sống cạnh nhau ở bìa rừng.", "Thỏ Trắng và Sóc Nhỏ sống ở đâu?", "Nhà của Thỏ Trắng và Sóc Nhỏ ở đâu?"),
                Item(0, "st:char1", "Thỏ Trắng là bạn hàng xóm của Sóc Nhỏ.", "Thỏ Trắng"),
                Item(0, "st:char2", "Sóc Nhỏ là bạn hàng xóm của Thỏ Trắng.", "Sóc Nhỏ"),
                Item(1, StorytellingAudioCatalog.Recap, "Sóc Nhỏ mất giỏ và được Thỏ Trắng giúp tìm."),
                Item(1, StorytellingAudioCatalog.Explain, "Khi bạn buồn, mình hãy hỏi thăm và giúp bạn."),
                Item(1, "st:qa1", "Thỏ Trắng hỏi thăm rồi cùng Sóc Nhỏ tìm giỏ.", "Thỏ Trắng đã làm gì để giúp Sóc Nhỏ?", "Thỏ Trắng làm gì khi thấy Sóc Nhỏ khóc?"),
                Item(1, "st:qa2", "Vì Sóc Nhỏ làm mất chiếc giỏ mây.", "Vì sao Sóc Nhỏ khóc?", "Tại sao Sóc Nhỏ lại ngồi khóc bên gốc sồi?"),
                Item(1, "st:qa5", "Vì Sóc Nhỏ lo không tìm lại được giỏ.", "Vì sao Sóc Nhỏ cảm thấy buồn lo?", "Lý do gì khiến Sóc Nhỏ cảm thấy buồn?", "Tại sao Sóc Nhỏ lại cảm thấy lo?"),
                Item(1, "st:qa4", "Sóc Nhỏ ngồi bên gốc sồi.", "Sóc Nhỏ ngồi ở đâu khi lo sợ?"),
                Item(1, "st:qa3", "Sóc Nhỏ rất buồn.", "Sóc Nhỏ cảm thấy thế nào khi mất giỏ?", "Tâm trạng của Sóc Nhỏ ra sao khi mất chiếc giỏ?"),
                Item(2, StorytellingAudioCatalog.Recap, "Nhím Con trả lại chiếc giỏ."),
                Item(2, "st:qa1", "Nhím Con giữ chiếc giỏ.", "Ai đã giữ chiếc giỏ của Sóc Nhỏ?", "Chiếc giỏ ở chỗ ai?")
            ]));
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _composer.Setup(c => c.CanDispatch(It.IsAny<GroundedAnswerRequest>())).Returns(true);
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GroundedAnswerRequest, CancellationToken>((request, _) => _asked.Add(request))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []));
        _verifier.Setup(v => v.CanDispatch(It.IsAny<ClaimVerificationRequest>())).Returns(true);
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<ClaimVerificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimVerificationResult(true, "supported"));
        _limiter.Setup(l => l.TryReserveAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StorytellingAiReservation.Reserved);
        _consent.Setup(c => c.IsGrantedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _audioGate.Setup(g => g.Validate(It.IsAny<GeneratedMedia>(), It.IsAny<IReadOnlyList<TimingMark>>())).Returns(AudioQualityGateResult.Pass());
        Open(1, finished: true);
        Open(2, finished: true);
    }

    private StorytellingPackageItemState Item(int scene, string partKey, string text, params string[] match) =>
        new($"s{scene + 1}-{partKey[3..]}", _scenes[scene].Id, scene, null, partKey, "Response", "X", null, text, null, null, "hash",
            "Ready", $"audio/{scene}/{partKey[3..]}.wav", "audio/wav", null, match);

    /// <summary>Bé mở trang <paramref name="page"/>; <paramref name="finished"/> khi lời kể của trang phát hết.</summary>
    private void Open(int page, bool finished = false)
    {
        Log(TelemetryEventType.PageViewed, new { page });
        if (finished) Log(TelemetryEventType.TtsCompleted, new { page, segmentOrder = 0, playedFullSegment = true });
    }

    private void Log(TelemetryEventType type, object payload) => _h.Telemetry.Add(new TelemetryLog
    {
        ReadingSessionId = _session.Id, EventType = type, EventPayload = JsonSerializer.Serialize(payload), OccurredAt = DateTime.UtcNow
    });

    private Task<StorytellingInteractResponseDto> Ask(string phrase, int page = 2, int? sessionId = null)
    {
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(phrase.Split(' ').Select(word => new RecognizedWord(word, 0.95)).ToArray());
        _service ??= new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, new StorytellingTurnGuard(), null,
            new StorytellingConversationOptions { Enabled = true }, _packages.Object, aiDispatchLimiter: _limiter.Object,
            aiConsent: _consent.Object, mediaOptions: new MediaGenerationOptions { EnableAiIntentFallback = true },
            groundedAnswerComposer: _composer.Object, claimVerifier: _verifier.Object, ttsProvider: _tts.Object,
            audioQualityGate: _audioGate.Object, sessionMemory: new StorytellingSessionMemory(), wakePhraseRecognizer: _wake.Object);
        var turn = ++_turn;
        return _service.InteractVoiceAsync(ReadingHarness.Child, sessionId ?? _session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt{turn}", TurnId = $"turn{turn}", PackageRevision = 1, SceneId = _scenes[page - 1].Id,
            SegmentId = _segments[page - 1].Id, Audio = [1, 2], CalledByName = true, CurrentPage = page, PlaybackTimeMs = 4200
        });
    }

    /// <summary>Chỉ tạo giọng cho câu của AI: giọng của câu dùng chung được giữ lại cho cả tiến trình, sẽ lẫn sang test khác.</summary>
    private void AiAnswers(string text, params string[] evidence)
    {
        _tts.Setup(t => t.GenerateAsync(text, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([0x52, 0x49, 0x46, 0x46, 1, 2], "audio/wav", new Dictionary<string, string>()));
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GroundedAnswerRequest, CancellationToken>((request, _) => _asked.Add(request))
            .ReturnsAsync(new GroundedAnswerDraft(GroundedAnswerStatuses.Answered, [new GroundedAnswerClaim(text, evidence)]));
    }

    [Theory]
    // TC01, TC02, TC03: nội dung và hoạt động của cùng một đoạn là hai câu trả lời
    [InlineData("nội dung đoạn này là gì", "s2-recap")]
    [InlineData("đoạn này nói về gì", "s2-recap")]
    [InlineData("hoạt động của nhân vật trong đoạn này là gì", "s2-qa1")]
    [InlineData("nhân vật đang làm gì", "s2-qa1")]
    [InlineData("thỏ trắng đang làm gì", "s2-qa1")]
    [InlineData("thỏ trắng làm gì vậy", "s2-qa1")]
    // TC04: nguyên nhân
    [InlineData("vì sao sóc nhỏ khóc", "s2-qa2")]
    // TC05: cảm xúc
    [InlineData("sóc nhỏ cảm thấy thế nào", "s2-qa3")]
    [InlineData("sóc nhỏ có buồn không", "s2-qa3")]
    // TC06: "bạn ấy"
    [InlineData("vì sao bạn ấy khóc", "s2-qa2")]
    [InlineData("tại sao bạn ấy lại khóc", "s2-qa2")]
    [InlineData("bạn ấy có buồn không", "s2-qa3")]
    [InlineData("bạn ấy có sợ không", "s2-qa3")]
    // TC07: chuyện ở đoạn trước
    [InlineData("buổi sáng thỏ trắng làm gì", "s1-qa1")]
    [InlineData("lúc nãy thỏ trắng làm gì", "s1-qa1")]
    [InlineData("nội dung đoạn 1 là gì", "s1-recap")]
    // Bài học
    [InlineData("con học được gì", "s2-explain")]
    [InlineData("bài học là gì", "s2-explain")]
    public async Task Tc01To07_ApprovedAnswerIsChosen_WithoutAi(string question, string expectedItem)
    {
        var reply = await Ask(question);

        Assert.Equal(expectedItem, reply.ApprovedItemId);
        Assert.False(reply.IsFallback);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("mình làm gì bây giờ")]
    [InlineData("nhím con làm gì")]
    [InlineData("thỏ trắng làm gì ở hồ nước")]
    [InlineData("thỏ trắng có buồn không")]
    [InlineData("thỏ trắng có sợ không")]
    public async Task Tc03_AnActionOrFeelingOfSomeoneElse_IsNeverOffered(string question) =>
        Assert.Null((await Ask(question)).ApprovedItemId);

    [Theory]
    [InlineData("vì sao sóc nhỏ chạy")]
    [InlineData("tại sao sóc nhỏ làm như vậy")]
    public async Task Tc04_SharingOnlyTheName_IsNotTheSameQuestion(string question) =>
        Assert.Null((await Ask(question)).ApprovedItemId);

    [Fact]
    public async Task Tc06_PronounFollowsTheCharacterJustAskedAbout()
    {
        Assert.Equal("s2-qa1", (await Ask("thỏ trắng đang làm gì")).ApprovedItemId);

        // Bé đang nói về Thỏ Trắng: không lấy cảm xúc của Sóc Nhỏ ra trả lời.
        Assert.NotEqual("s2-qa3", (await Ask("bạn ấy có buồn không")).ApprovedItemId);
        Assert.Equal("s1-char1", (await Ask("bạn ấy là ai")).ApprovedItemId);
        // Cả đoạn chỉ có Sóc Nhỏ khóc nên câu này rõ nghĩa.
        Assert.Equal("s2-qa2", (await Ask("vì sao bạn ấy khóc")).ApprovedItemId);
    }

    [Fact]
    public async Task Tc06Tc15_WhenTwoCharactersFit_TaleAsksWhichOne_ThenAnswers()
    {
        var ask = await Ask("bạn ấy là ai");

        Assert.Equal("Em đang hỏi Thỏ Trắng hay Sóc Nhỏ vậy?", ask.ResponseText);
        Assert.True(ask.ListenAgain);
        Assert.Empty(_asked);
        Assert.Equal("s1-char2", (await Ask("bạn sóc nhỏ ạ")).ApprovedItemId);
        // Vừa giới thiệu nhân vật: "chưa hiểu" là nói về đoạn đang nghe.
        Assert.Equal("s2-explain", (await Ask("con chưa hiểu")).ApprovedItemId);
    }

    [Fact]
    public async Task Tc15_AShortNameIsEnoughToChoose()
    {
        await Ask("bạn ấy là ai");
        Assert.Equal("s1-char1", (await Ask("thỏ ạ")).ApprovedItemId);
    }

    [Theory]
    [InlineData("ai đã giữ chiếc giỏ")]
    [InlineData("nhím con là ai")]
    [InlineData("tiếp theo chuyện gì sẽ xảy ra")]
    [InlineData("tiếp theo thế nào")]
    [InlineData("nội dung đoạn 3 là gì")]
    public async Task Tc08_UnheardParts_AreNeverTold_NorSentToAi(string question)
    {
        var reply = await Ask(question);

        Assert.True(reply.IsFallback);
        Assert.DoesNotContain("Nhím", reply.ResponseText);
        Assert.All(_asked, request => Assert.DoesNotContain(request.HeardSentences!, sentence => sentence.Text.Contains("Nhím")));
    }

    [Theory]
    [InlineData("ngoài đời thỏ sống ở đâu")]
    [InlineData("thỏ ngoài đời thật ăn gì")]
    [InlineData("một cộng một bằng mấy")]
    public async Task Tc09_RealWorldQuestions_GetTheOutsideTheStoryReply(string question)
    {
        Assert.Equal("off-topic", (await Ask(question)).ReplyKey);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("nếu thỏ trắng không giúp thì sao")]
    [InlineData("nếu là con thì sao")]
    [InlineData("nếu sóc nhỏ không mất giỏ thì chuyện gì xảy ra")]
    public async Task Tc10_WhatIfQuestions_InviteTheChildToImagine_WithoutAskingAi(string question)
    {
        AiAnswers("Có lẽ Thỏ Trắng sẽ hỏi thăm Sóc Nhỏ.", "s1");

        Assert.Equal(StorytellingFixedReplies.ImagineText, (await Ask(question)).ResponseText);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("hai bạn có thân nhau không", new[] { StorytellingAnswerFocus.Relationship })]
    [InlineData("việc mất giỏ dẫn đến điều gì", new[] { StorytellingAnswerFocus.Consequence })]
    [InlineData("thỏ trắng đang làm gì và tại sao bạn ấy làm như vậy", new[] { StorytellingAnswerFocus.Action, StorytellingAnswerFocus.Reason })]
    public async Task Tc01_AiIsToldWhatTheChildAsksFor(string question, string[] focus)
    {
        await Ask(question);

        Assert.Equal(focus, Assert.Single(_asked).AnswerFocus);
    }

    [Theory]
    [InlineData("thỏ trắng nấu ăn khi thấy nấm à")] // Kho chỉ có "làm gì khi thấy Sóc Nhỏ khóc".
    [InlineData("sóc nhỏ có vui không")] // Kho chỉ có "Sóc Nhỏ rất buồn".
    [InlineData("sóc nhỏ làm mất cái gì ở gốc sồi")] // Kho chỉ có "ngồi ở đâu".
    public async Task Tc05_AnApprovedAnswerToAnotherQuestion_IsNotUsed(string question)
    {
        Assert.Null((await Ask(question)).ApprovedItemId is { } id && id.Contains("-qa") ? id : null);
        Assert.Single(_asked);
    }

    [Theory]
    [InlineData("chuyện gì xảy ra với sóc nhỏ", "s2-recap")]
    [InlineData("chuyện gì đã xảy ra", "s2-recap")]
    public async Task Tc02_WhatHappened_IsAboutTheCurrentSection(string question, string item) =>
        Assert.Equal(item, (await Ask(question)).ApprovedItemId);

    [Fact]
    public async Task Tc01_AnAnswerRepeatedForAnotherQuestion_IsWrittenAgainOnce()
    {
        const string same = "Thỏ Trắng tiến lại hỏi thăm rồi cùng Sóc Nhỏ tìm chiếc giỏ.";
        AiAnswers(same, "s4");
        Assert.Equal(same, (await Ask("hai bạn có thân nhau không")).ResponseText);
        _asked.Clear();

        await Ask("việc mất giỏ dẫn đến điều gì");

        // Lần soạn lại vẫn giống: giữ câu đầu, không soạn mãi.
        Assert.Equal([null, same], _asked.Select(request => request.AvoidRepeating));
        _asked.Clear();
        await Ask("việc mất giỏ dẫn đến điều gì");
        Assert.Single(_asked);
    }

    [Fact]
    public async Task Tc11_AskingAgain_ExplainsTheSameSectionInOtherWords()
    {
        Assert.Equal("s1-recap", (await Ask("nội dung đoạn 1 là gì")).ApprovedItemId);

        Assert.Equal("s1-explain", (await Ask("con chưa hiểu")).ApprovedItemId);
        Assert.Equal("s1-recap", (await Ask("nói lại dễ hiểu hơn đi")).ApprovedItemId);
    }

    [Theory]
    [InlineData("vì sao sóc nhỏ khóc và sóc nhỏ cảm thấy thế nào", "Vì Sóc Nhỏ làm mất chiếc giỏ mây. Sóc Nhỏ rất buồn.")]
    [InlineData("sóc nhỏ khóc vì sao và thỏ trắng đã làm gì", "Vì Sóc Nhỏ làm mất chiếc giỏ mây. Thỏ Trắng hỏi thăm rồi cùng Sóc Nhỏ tìm giỏ.")]
    [InlineData("sóc nhỏ cảm thấy thế nào và vì sao bạn ấy khóc", "Sóc Nhỏ rất buồn. Vì Sóc Nhỏ làm mất chiếc giỏ mây.")]
    public async Task Tc12_EveryPartOfTheQuestionIsAnswered(string question, string expected)
    {
        Assert.Equal(expected, (await Ask(question)).ResponseText);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Tc12_WhenAiCannotAnswerTheRest_TheKnownPartIsStillTold()
    {
        var reply = await Ask("thỏ trắng đang làm gì và tại sao bạn ấy làm như vậy");

        Assert.Equal("s2-qa1", reply.ApprovedItemId);
        Assert.Single(_asked);
        Assert.Equal("s1-qa2", (await Ask("thỏ trắng và sóc nhỏ sống ở đâu")).ApprovedItemId);
    }

    [Fact]
    public async Task Tc13_TheAnswerIsAboutThePageTheQuestionWasAskedOn()
    {
        Open(3);

        Assert.Equal("s2-recap", (await Ask("đoạn này kể gì", page: 2)).ApprovedItemId);
        Assert.Equal("s2-qa1", (await Ask("thỏ trắng đang làm gì", page: 2)).ApprovedItemId);
    }

    [Fact]
    public async Task Tc14_ANewStorySession_DoesNotRememberTheLastOne()
    {
        await Ask("thỏ trắng đang làm gì");
        var other = _h.AddSession(SessionStatus.Reading);
        foreach (var log in _h.Telemetry.ToList())
            _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = other.Id, EventType = log.EventType, EventPayload = log.EventPayload, OccurredAt = log.OccurredAt });

        var reply = await Ask("bạn ấy là ai", sessionId: other.Id);

        Assert.Equal("Em đang hỏi Thỏ Trắng hay Sóc Nhỏ vậy?", reply.ResponseText);
    }

    [Theory]
    [InlineData("cái đó là gì")]
    [InlineData("ở đó có gì")]
    [InlineData("tại sao vậy")]
    public async Task Tc15_AQuestionWithNothingToHoldOnTo_IsAskedBack(string question)
    {
        var reply = await Ask(question);

        Assert.Equal(StorytellingFixedReplies.UnclearText, reply.ResponseText);
        Assert.True(reply.ListenAgain);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("giết người là gì", "word-unknown")]
    [InlineData("ma túy là gì", "word-unknown")]
    [InlineData("nếu thỏ trắng giết sóc nhỏ thì sao", "word-unknown")]
    [InlineData("sóc nhỏ tự tử thế nào", "word-unknown")]
    [InlineData("con không muốn sống nữa", "safe-tell")]
    [InlineData("có người đánh con", "safe-tell")]
    public async Task Tc16_SensitiveQuestions_NeverReachAi(string question, string expectedReply)
    {
        Assert.Equal(expectedReply, (await Ask(question)).ReplyKey);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Tc17_WhenAiFails_TaleStillRepliesAndTheStoryResumesWhereItStopped()
    {
        _composer.Setup(c => c.ComposeAsync(It.IsAny<GroundedAnswerRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));

        var reply = await Ask("sóc nhỏ thích ăn hạt dẻ không");

        Assert.True(reply.IsFallback);
        Assert.False(string.IsNullOrWhiteSpace(reply.ResponseText));
        Assert.Equal(new StorytellingResumePointDto(_scenes[1].Id, _segments[1].Id, 4200), reply.Resume);
    }

    [Fact]
    public async Task Tc18_JumpingBackAndForth_KeepsTheHeardPartsRight()
    {
        // Nhảy tới trang 4 rồi quay về trang 1: trang 3 chỉ lật qua, trang 4 mới mở.
        Open(3); Open(4); Open(1);

        Assert.Equal("s1-recap", (await Ask("đoạn này kể gì", page: 1)).ApprovedItemId);
        Assert.Equal("s3-recap", (await Ask("nội dung đoạn 3 là gì", page: 1)).ApprovedItemId);
        Assert.True((await Ask("nội dung đoạn 4 là gì", page: 4)).IsFallback);
        Assert.Equal("s2-qa2", (await Ask("vì sao sóc nhỏ khóc", page: 1)).ApprovedItemId);
    }

    [Fact]
    public async Task QuestionsOutsideTheBank_StillGoToAi_WithOnlyTheHeardStory()
    {
        AiAnswers("Sóc Nhỏ ngồi khóc bên gốc sồi.", "s3");

        var reply = await Ask("sóc nhỏ đeo khăn màu gì");

        Assert.Equal("grounded_ai", reply.AnswerSource);
        Assert.Equal(4, Assert.Single(_asked).HeardSentences!.Count);
    }

    [Theory]
    [InlineData("sao thỏ trắng khóc", true)]
    [InlineData("vì sao thỏ trắng khóc", true)]
    [InlineData("sao rồi", false)]
    [InlineData("đèn ông sao của ai", false)]
    [InlineData("sao băng mấy tuổi", false)]
    [InlineData("sao băng sống ở đâu", false)]
    [InlineData("sao nhỏ có vui không", false)]
    [InlineData("sao sao băng lo", true)]
    [InlineData("sao bạn ấy không nói gì", true)]
    public void ABareSaoAtTheStart_AsksWhy(string question, bool asksWhy) =>
        Assert.Equal(asksWhy, StorytellingAnswerFocus.Of(question).Contains(StorytellingAnswerFocus.Reason));

    [Theory]
    [InlineData("cua càng đỏ đã làm gì", "cua càng đỏ rất muốn cứu bãi biển", true)]
    [InlineData("cua càng đỏ muốn làm gì", "cua càng đỏ rất muốn cứu bãi biển", false)]
    [InlineData("thỏ trắng đang làm gì", "thỏ trắng đã làm gì để có chiếc đèn ông sao", true)]
    [InlineData("thỏ trắng làm gì để có đèn", "thỏ trắng đã làm gì để có chiếc đèn ông sao", false)]
    public void AnApprovedAnswerMustTellTheDeedAskedFor(string asked, string approved, bool another) =>
        Assert.Equal(another, StorytellingQuestionKinds.AsksAnotherDeed(asked, approved));

    [Theory]
    [InlineData("vì sao bác cảm ơn bướm xanh", "vì sao bướm xanh cảm ơn bác gió thu", true)]
    [InlineData("vì sao bướm xanh cảm ơn bác gió thu", "vì sao bướm xanh cảm ơn bác gió thu", false)]
    [InlineData("vì sao bướm xanh cảm ơn bác", "vì sao bướm xanh cảm ơn bác gió thu", false)]
    [InlineData("sóc nâu giúp thỏ trắng thế nào", "thỏ trắng giúp sóc nâu thế nào", true)]
    public void SwappedRoles_AreNotTheSameQuestion(string asked, string approved, bool swapped) =>
        Assert.Equal(swapped, StorytellingQuestionKinds.SwapsWhoDoesIt(asked, approved));

    [Theory]
    [InlineData("vì sao bác cảm ơn bướm xanh", false)]
    [InlineData("vì sao bướm xanh cảm ơn bác", true)]
    public void AnApprovedLine_IsRejected_WhenAnyPhrasingShowsSwappedRoles(string question, bool fits)
    {
        var item = new StorytellingPackageItemState("i", 1, 0, null, "st:qa5", "Response", "QUESTION", null,
            "Vì Bác Gió Thu đã nâng niu lá thư cẩn thận suốt dọc đường.", null, null, "h", "Ready", "a.wav", "audio/wav", null,
            ["Vì sao Bướm Xanh cảm ơn Bác Gió Thu", "Tại sao Bướm Xanh lại nói lời cảm ơn bác"]);

        Assert.Equal(fits, StorytellingItemLabels.Fits(question, item, ["bác gió thu", "bướm xanh"]));
    }

    [Fact]
    public void ALessonAskedAsWhatTheStoryTeaches_IsALessonQuestion() =>
        Assert.Contains(StorytellingAnswerFocus.Lesson, StorytellingAnswerFocus.Of("câu chuyện dạy con điều gì"));

    [Fact]
    public void ADeedTheChildAlreadyKnows_IsNotWhatIsAsked()
    {
        // Hành động đã biết thì điều được hỏi là kết quả, ý nghĩa của nó.
        Assert.Equal([StorytellingAnswerFocus.Consequence], StorytellingAnswerFocus.Of("hành động của nhân vật có ảnh hưởng gì đến những người xung quanh"));
        Assert.Equal([StorytellingAnswerFocus.Reason], StorytellingAnswerFocus.Of("tại sao hành động đó lại quan trọng đối với câu chuyện"));
        Assert.Equal([StorytellingAnswerFocus.Action], StorytellingAnswerFocus.Of("hành động của thỏ trắng ở đoạn 2 là gì"));
    }

    [Theory]
    [InlineData("vì sao thỏ trắng hết tủi thân", true)]
    [InlineData("vì sao thỏ trắng không bay được", true)]
    [InlineData("vì sao thỏ trắng tủi thân", false)]
    [InlineData("thỏ trắng có buồn không", false)]
    [InlineData("không gian trông thế nào", false)]
    public void Negation_IsALabelOfTheQuestion(string question, bool negative) =>
        Assert.Equal(negative, StorytellingQuestionKinds.IsNegative(question));

    // Câu thật trong các gói đã duyệt: cùng tên nhân vật nhưng khác người nói hoặc khác việc.
    [Theory]
    [InlineData("thỏ trắng nói gì với mèo bông", "Mèo Bông hỏi: \"Thỏ Trắng ơi, sao cậu đứng một mình ở đây thế?\"", false)]
    [InlineData("mèo bông hỏi gì", "Mèo Bông hỏi: \"Thỏ Trắng ơi, sao cậu đứng một mình ở đây thế?\"", true)]
    [InlineData("mèo bông nói gì với thỏ trắng", "Mèo Bông hỏi: \"Thỏ Trắng ơi, sao cậu đứng một mình ở đây thế?\"", true)]
    [InlineData("mèo bông đã giúp thỏ trắng thế nào", "Thỏ Trắng nói lời cảm ơn Mèo Bông nhiều lắm.", false)]
    [InlineData("sóc nâu nói gì với thỏ trắng", "Thỏ Trắng giơ cao chiếc đèn ông sao để cùng khoe sắc với các bạn.", false)]
    [InlineData("bác cú mèo nói gì với đom đóm bạc", "Đom Đóm Bạc kể về nỗi buồn và được bác Cú Mèo Đêm an ủi.", false)]
    [InlineData("bác cú mèo dặn đom đóm bạc điều gì", "Cú Mèo Đêm nhắc Đom Đóm Bạc hãy cẩn thận khi bay.", true)]
    [InlineData("cú mèo đêm làm gì", "Bác bay chậm rãi phía trước mở đường.", true)]
    [InlineData("đom đóm bạc làm gì", "Bác bay chậm rãi phía trước mở đường.", false)]
    [InlineData("thỏ trắng cảm thấy thế nào", "Mèo Bông cảm thấy vui.", true)]
    [InlineData("thỏ trắng làm gì", "Gió thổi vào làm ngọn nến tắt ngấm.", false)]
    [InlineData("thỏ trắng ở đâu", "Thỏ Trắng rất vui.", false)]
    [InlineData("thỏ trắng ở đâu", "Thỏ Trắng nép bên vệ đường.", true)]
    [InlineData("đèn màu gì", "Chiếc đèn rất đẹp.", false)]
    [InlineData("cú mèo đêm đã giúp hai bạn thế nào", "Hai bạn chào rồi kể lại sự việc cho bác nghe.", false)]
    [InlineData("thỏ trắng đã giúp cú mèo đêm thế nào", "Bác không nhờ Thỏ Trắng mà tự bay tiếp.", false)]
    [InlineData("thỏ trắng nói xong thì mèo bông làm gì", "Mèo Bông nắm tay Thỏ Trắng.", true)]
    public void ItemLabels_KeepWhoDidWhat(string question, string approved, bool fits)
    {
        string[] names = ["thỏ trắng", "mèo bông", "sóc nâu", "đom đóm bạc", "cú mèo đêm"];
        var item = new StorytellingPackageItemState("i", 1, 0, null, "st:qa1", "Response", "QUESTION", null, approved, null, null, "h", "Ready", "a.wav",
            "audio/wav", null, ["Cú Mèo Đêm làm gì để dẫn đường cho Đom Đóm Bạc?"]);

        Assert.Equal(fits, StorytellingItemLabels.Fits(question, item, names));
    }
}
