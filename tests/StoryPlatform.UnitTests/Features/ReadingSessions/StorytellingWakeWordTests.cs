using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>Gọi tên "Tale ơi" ở chế độ rảnh tay: chỉ có tên gọi mới được dừng truyện.</summary>
public sealed class StorytellingWakeWordTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IWakePhraseRecognizer> _wake = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly Mock<IChildMediaUrlSigner> _signer = new();

    public StorytellingWakeWordTests()
    {
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Theory]
    // Bộ nghe nghe sai tên nhưng phần sau rõ ràng là yêu cầu cho người kể.
    [InlineData("trai ơi, nội dung đoạn một là gì?", true)]
    [InlineData("Teo ơi, nghe lại đoạn 1.", true)]
    [InlineData("ta là ơi còn mấy trang nữa", true)]
    [InlineData("Theo ơi, kể chậm lại", true)]
    // Gọi người khác, hoặc nói chuyện không liên quan tới truyện.
    [InlineData("Tèo ơi, ra đây chơi", false)]
    [InlineData("Tèo ơi, con muốn đi vệ sinh", false)]
    [InlineData("Trang ơi", false)]
    [InlineData("Thầy ơi", false)]
    [InlineData("Tài ơi, vào ăn cơm đi", false)]
    [InlineData("Tăng Lê ơi, ra đây chơi", false)]
    [InlineData("Mẹ ơi, nghe lại đoạn một", false)]
    [InlineData("các bạn ơi, cùng dọn sạch biển nhé", false)]
    [InlineData("nhím nâu gọi to trai ơi nghe lại đoạn một", false)]
    public void MisheardName_IsAcceptedOnlyWithARequestForTheStoryteller(string transcript, bool addressed) =>
        Assert.Equal(new StorytellingWakeMatch(addressed, addressed), StorytellingWakeWord.Match(transcript));

    [Theory]
    [InlineData("Tale ơi.", true, false)]
    [InlineData("tale oi", true, false)]
    // Chỉ gọi tên mà bộ nghe ghi sai chữ (đo thật với "Tale ơi").
    [InlineData("Tăng Lê ơi.", true, false)]
    [InlineData("Tài ơi.", true, false)]
    [InlineData("Tài ơi, Tài ơi.", true, false)]
    // Chữ ghi được khi gọi "Tale ơi" bằng nhiều giọng (bộ nghe không nhận gợi ý từ).
    [InlineData("theo ơi", true, false)]
    [InlineData("Thêu ơi", true, false)]
    [InlineData("tiêu ơi", true, false)]
    [InlineData("tiểu ơi", true, false)]
    [InlineData("Tèo ơi", true, false)]
    // Bộ nghe thường ghi "Tale ơi" thành tên tiếng Anh gần âm (thử 12/12/2026).
    [InlineData("Charlie ơi", true, false)]
    [InlineData("chali ơi", true, false)]
    [InlineData("Sali ơi", true, false)]
    [InlineData("teo ơi, teo ơi", true, false)]
    [InlineData("tha lời ơi", true, false)]
    [InlineData("ta là ơi", true, false)]
    [InlineData("ta Ly ơi", true, false)]
    [InlineData("Tây Hồ ơi", true, false)]
    [InlineData("Trời ơi", false, false)]
    [InlineData("Thầy ơi", false, false)]
    [InlineData("Thảo ơi", false, false)]
    [InlineData("Thảo Ly ơi", false, false)]
    [InlineData("Tí ơi", false, false)]
    [InlineData("Tâm ơi", false, false)]
    [InlineData("tiêu rồi", false, false)]
    [InlineData("theo lời mẹ", false, false)]
    [InlineData("Theo ơi, ra đây chơi", false, false)]
    [InlineData("Ta Le ơi", true, false)]
    [InlineData("Ta Lê ơi!", true, false)]
    [InlineData("Tale ơi à", true, false)]
    [InlineData("Tale ơi, vì sao bạn thỏ buồn?", true, true)]
    [InlineData("Này, Tale ơi, kể chậm lại nhé.", true, true)]
    [InlineData("Tale ơi dừng", true, true)]
    [InlineData("Tale, vì sao bạn thỏ buồn?", true, true)]
    [InlineData("Tèo ơi, vào ăn cơm đi con.", false, false)]
    [InlineData("Thảo ơi, lấy giúp mẹ cái khăn.", false, false)]
    [InlineData("Mẹ ơi, con khát nước quá.", false, false)]
    [InlineData("Lê ơi, đi chơi không?", false, false)]
    // Micro có thể lẫn tiếng kể vọng lại nên tên gọi không luôn đứng đầu câu.
    [InlineData("Cáo Nhỏ đi vào rừng Tale ơi", true, false)]
    [InlineData("Cáo Nhỏ đi vào rừng Tale ơi vì sao bạn thỏ buồn", true, true)]
    [InlineData("Hôm qua mẹ kể về bạn Tale đó", false, false)]
    // Tiếng gọi bằng tiếng Việt, bộ nhận giọng thường cũng nghe đúng.
    [InlineData("Kể chuyện ơi.", true, false)]
    [InlineData("kể truyện ơi", true, false)]
    [InlineData("Bạn kể chuyện ơi, vì sao bạn thỏ buồn?", true, true)]
    [InlineData("Bàn kể chuyện ơi", true, false)]
    [InlineData("Cáo Nhỏ đi vào rừng kể chuyện ơi mình đang ở trang mấy", true, true)]
    // "Ơi con" bị ghi thành "ngôi con" (đo thật); "kể chuyện ngôi nhà" thì vẫn là nói chuyện thường.
    [InlineData("kể chuyện ngôi con bị chảy máu rồi", true, true)]
    [InlineData("kể chuyện ngôi nhà nhỏ", false, false)]
    [InlineData("bà kể chuyện ngôi sao cho con", false, false)]
    [InlineData("Bà ơi, bà kể chuyện đi.", false, false)]
    [InlineData("Mẹ đang kể chuyện cho em", false, false)]
    [InlineData("Kể chuyện đi mẹ ơi", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    public void Match_OnlyAcceptsTheName(string? transcript, bool addressed, bool hasQuestion)
    {
        var result = StorytellingWakeWord.Match(transcript);

        Assert.Equal(addressed, result.Addressed);
        Assert.Equal(hasQuestion, result.HasQuestion);
    }

    [Fact]
    public void Match_UsesOtherHearingsOnlyForABareCall()
    {
        Assert.Equal(new(true, false), StorytellingWakeWord.Match((string[])["Trời ơi", "Tài ơi"]));
        Assert.Equal(new(true, true), StorytellingWakeWord.Match((string[])["Tale ơi kể lại đi", "Tài ơi"]));
        Assert.Equal(new(false, false), StorytellingWakeWord.Match((string[])["mẹ ơi kể lại đi", "Tale ơi kể lại đi"]));
        Assert.Equal(new(false, false), StorytellingWakeWord.Match((string[])["Trời ơi", "trời ơi."]));
        Assert.Equal(new(false, false), StorytellingWakeWord.Match(Array.Empty<string>()));
    }

    [Fact]
    public void Match_UsesAnotherHearingWhenTheBestOneLostTheCall()
    {
        // Đo thật: "Tale ơi, kể lại đoạn một" mà cách nghe chắc nhất làm rơi tiếng gọi.
        Assert.Equal(new(true, true), StorytellingWakeWord.Match((string[])["kể lại đoạn 1", "Trời ơi kể lại đoạn 1"]));
        Assert.Equal(new(false, false), StorytellingWakeWord.Match((string[])["kể lại đoạn 1", "mẹ ơi kể lại đoạn 1"]));
        Assert.Equal(new(false, false), StorytellingWakeWord.Match((string[])["kể lại đoạn 1"]));
    }

    [Theory]
    [InlineData("nội dung đoạn 1 là gì", true)]
    [InlineData("cháu ơi nội dung đoạn 1 là gì", true)]
    [InlineData("theo lời kể lại đoạn 1", true)]
    [InlineData("trả lời nội dung đoạn một là gì", true)]
    [InlineData("kể chậm lại", true)]
    // Vẫn bỏ qua lời gọi người nhà và chuyện trong phòng.
    [InlineData("mẹ ơi nội dung đoạn 1 là gì", false)]
    [InlineData("các bạn ơi kể lại đoạn 1", false)]
    [InlineData("con khát nước quá", false)]
    [InlineData("vì sao bạn thỏ buồn", false)]
    [InlineData("", false)]
    public void RequestAfterReplay_DoesNotNeedTheName(string heard, bool accepted) =>
        Assert.Equal(accepted, StorytellingWakeWord.IsRequestAfterReplay([heard]));

    [Theory]
    [InlineData(true, true, "request")]
    [InlineData(false, false, "none")]
    public async Task RequestWithoutTheName_IsTakenOnlyRightAfterAReplay(bool afterReplay, bool taken, string outcome)
    {
        var (session, _, _) = Seed();
        Hears("nội dung đoạn 1 là gì");

        var result = await Sut().CheckWakeWordAsync(ReadingHarness.Child, session.Id, [1, 2, 3], afterReplay);

        Assert.Equal(new StorytellingWakeCheckDto(taken, taken, null, null), result);
        var trace = Assert.Single(_h.Telemetry, row => row.EventType == TelemetryEventType.StorytellingWakeCheck);
        Assert.Contains($"\"outcome\":\"{outcome}\"", trace.EventPayload);
        Assert.DoesNotContain("nội dung", trace.EventPayload);
    }

    [Theory]
    [InlineData("Ti ơi vì sao bạn thỏ buồn", "vì sao bạn thỏ buồn")]
    [InlineData("Hà Lê ơi kể lại đi", "kể lại đi")]
    [InlineData("Ta Ơi Vì sao", "Vì sao")]
    [InlineData("Bạn kể chuyện ơi vì sao bạn thỏ buồn", "vì sao bạn thỏ buồn")]
    [InlineData("kể lại đi", "kể lại đi")]
    [InlineData("vì sao bạn thỏ gọi mẹ ơi", "vì sao bạn thỏ gọi mẹ ơi")]
    [InlineData("kể chuyện đời vì sao bạn thỏ buồn", "vì sao bạn thỏ buồn")]
    [InlineData("Bạn kể truyện trời nghe lại đoạn một", "nghe lại đoạn một")]
    [InlineData("kể chuyện đời xưa đi", "kể chuyện đời xưa đi")]
    [InlineData("kể chuyện trời mưa đi", "kể chuyện trời mưa đi")]
    [InlineData("kể chuyện khác đi", "kể chuyện khác đi")]
    public void StripCall_RemovesOnlyALeadingCall(string heard, string expected)
    {
        var words = heard.Split(' ').Select(word => new RecognizedWord(word, 0.9)).ToArray();

        Assert.Equal(expected, string.Join(' ', StorytellingWakeWord.StripCall(words).Select(word => word.Text)));
    }

    [Theory]
    [InlineData("kể chuyện đời nội dung truyện là gì", "nội dung truyện là gì")]
    [InlineData("kể chuyện đời xưa đi", "kể chuyện đời xưa đi")]
    public void StripCall_RemovesAMisheardCallFromTheWakeTranscript(string heard, string expected) =>
        Assert.Equal(expected, StorytellingWakeWord.StripCall(heard));

    [Theory]
    [InlineData("kể chuyện đời nội dung truyện là gì", true)]
    [InlineData("kể chuyện đời em bán hàng ngoài chợ", false)]
    [InlineData("kể chuyện đời xưa đi", false)]
    public void MisheardPlainCall_WakesOnlyWithARequestForTheStoryteller(string heard, bool addressed) =>
        Assert.Equal(addressed, StorytellingWakeWord.Match(heard).Addressed);

    [Fact]
    public void StripCall_RemovesTheVietnameseCallFromTheWakeTranscript() =>
        Assert.Equal("nghe lại đoạn một", StorytellingWakeWord.StripCall("Bạn kể chuyện ơi, nghe lại đoạn một"));

    private (ReadingSession Session, StoryScene Scene, StorySegment Segment) Seed(
        StorytellingVoiceInputMode mode = StorytellingVoiceInputMode.HandsFree, bool bedtime = false, bool conversation = true)
    {
        var scene = _h.AddScene(0, "Cáo Nhỏ và Sóc Đuôi Xù đi tìm bác Cú Mèo. Chiếc đèn đom đóm bỗng tắt sáng.");
        var segment = _h.AddSegment(scene, 0, scene.SceneText);
        var session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child, VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
            StorytellingSettings = new StorytellingSettings(conversation, mode, bedtime).ToJson()
        });
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id, EventType = TelemetryEventType.TtsCompleted,
            EventPayload = """{"page":1,"segmentOrder":0,"playedFullSegment":true}"""
        });
        Approve(session, scene, segment, _ => true);
        _signer.Setup(s => s.SignAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string?> _, CancellationToken _) => path => path is null ? null : $"https://signed.test/{path}");
        return (session, scene, segment);
    }

    private void Approve(ReadingSession session, StoryScene scene, StorySegment segment, Func<StorytellingAudioSpec, bool> keep)
    {
        var items = StorytellingAudioCatalog.BuildPartsForScene(scene, [segment], false).Where(keep)
            .Select(spec => new StorytellingPackageItemState($"s0-{spec.PartKey[3..]}", scene.Id, 0, segment.Id, spec.PartKey,
                spec.Kind, spec.Intent, spec.CueId, spec.Text, spec.TriggerRatio, spec.TimeoutMs, "hash", "Ready",
                $"storytelling/{spec.PartKey}.wav", "audio/wav", null)).ToList();
        _packages.Setup(p => p.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, items));
    }

    private ChildStorytellingService Sut(bool withWake = true) => new(_h.UnitOfWork.Object, _recognizer.Object, new StorytellingTurnGuard(),
        _signer.Object, new StorytellingConversationOptions { Enabled = true }, _packages.Object,
        wakePhraseRecognizer: withWake ? _wake.Object : null);

    private void Hears(string text) =>
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([text]);

    private Task<StorytellingWakeCheckDto> Check(ReadingSession session, byte[]? audio = null, bool withWake = true) =>
        Sut(withWake).CheckWakeWordAsync(ReadingHarness.Child, session.Id, audio ?? [1, 2, 3]);

    [Fact]
    public async Task NameOnly_ReturnsTheApprovedPrompt()
    {
        var (session, _, _) = Seed();
        Hears("Tale ơi.");

        var result = await Check(session);

        Assert.True(result.Addressed);
        Assert.False(result.HasQuestion);
        Assert.Equal(StorytellingAudioCatalog.WakeText, result.PromptText);
        Assert.Equal("https://signed.test/storytelling/st:wake.wav", result.PromptAudioUrl);
    }

    [Fact]
    public async Task PackageApprovedBeforeThisFeature_HasNoPromptAudio()
    {
        var (session, scene, segment) = Seed();
        Approve(session, scene, segment, spec => spec.PartKey != StorytellingAudioCatalog.Wake);
        Hears("Tale ơi.");

        var result = await Check(session);

        Assert.True(result.Addressed);
        Assert.Null(result.PromptText);
        Assert.Null(result.PromptAudioUrl);
    }

    [Theory]
    // Cả câu chỉ là một tiếng gọi nghe gần giống "Tale ơi": hỏi lại.
    [InlineData(true, "cháu ơi", "chào ơi")]
    [InlineData(true, "cha ơi", "Hello ơi")]
    [InlineData(true, "Cali ơi")]
    [InlineData(true, "tell ơi")]
    [InlineData(true, "trai ơi")]
    // Gọi người khác, nói chuyện thường, hoặc có thêm lời: không chen vào.
    [InlineData(false, "mẹ ơi", "Mẹ ơi mẹ")]
    [InlineData(false, "cháu ơi", "cháu ơi.")]
    [InlineData(false, "Trời ơi")]
    [InlineData(false, "Lan ơi")]
    [InlineData(false, "thầy ơi", "Trời ơi")]
    [InlineData(false, "chào cháu")]
    [InlineData(false, "trai ơi ra ăn cơm")]
    [InlineData(false, "hello")]
    public void Match_AsksBackOnlyForABareCallThatSoundsLikeTheName(bool unsure, params string[] hearings) =>
        Assert.Equal(new(false, false, unsure), StorytellingWakeWord.Match(hearings));

    [Fact]
    public async Task UnsureCall_IsReportedWithoutOpeningATurn()
    {
        var (session, _, _) = Seed();
        Hears("Cali ơi");

        Assert.Equal(new StorytellingWakeCheckDto(false, false, null, null, Unsure: true), await Check(session));
        AssertWakeTrace("unsure", "Cali");
    }

    [Fact]
    public async Task OtherSpeech_IsNotAddressed_AndLeavesOnlyTheOutcome()
    {
        var (session, _, _) = Seed();
        Hears("Tèo ơi, vào ăn cơm đi con.");

        var result = await Check(session);

        Assert.Equal(new StorytellingWakeCheckDto(false, false, null, null), result);
        AssertWakeTrace("none", "cơm");
    }

    [Theory]
    [InlineData("Tale ơi.", "name")]
    [InlineData("Tale ơi, vì sao bạn cáo buồn?", "question")]
    public async Task Call_LeavesTheOutcomeWithoutTheWords(string heard, string outcome)
    {
        var (session, _, _) = Seed();
        Hears(heard);

        await Check(session);

        AssertWakeTrace(outcome, "cáo");
    }

    [Fact]
    public async Task RecognizerDown_LeavesAnUnavailableOutcome()
    {
        var (session, _, _) = Seed();
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());

        Assert.False((await Check(session)).Addressed);
        AssertWakeTrace("unavailable", "Tale");
    }

    [Fact]
    public async Task TelemetryWriteFails_StillAnswersTheCall()
    {
        var (session, _, _) = Seed();
        Hears("Tale ơi, vì sao bạn cáo buồn?");
        _h.UnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        var result = await Check(session);

        Assert.True(result is { Addressed: true, HasQuestion: true });
    }

    [Fact]
    public async Task TelemetryWriteFails_WhenRecognizerIsDown_StillReturnsNotAddressed()
    {
        var (session, _, _) = Seed();
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());
        _h.UnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        Assert.False((await Check(session)).Addressed);
    }

    /// <summary>Chỉ ghi kết quả, độ dài đoạn ghi và thời gian chờ: không một chữ nào bé (hay người khác) nói.</summary>
    private void AssertWakeTrace(string outcome, string spokenWord)
    {
        var trace = Assert.Single(_h.Telemetry, row => row.EventType == TelemetryEventType.StorytellingWakeCheck);
        Assert.Contains($"\"outcome\":\"{outcome}\"", trace.EventPayload);
        Assert.Contains("\"latencyMs\":", trace.EventPayload);
        Assert.Contains("\"audioBytes\":3", trace.EventPayload);
        Assert.DoesNotContain(spokenWord, trace.EventPayload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("transcript", trace.EventPayload);
    }

    [Fact]
    public async Task NameWithQuestion_TellsTheReaderToSendTheQuestion()
    {
        var (session, _, _) = Seed();
        Hears("Tale ơi, vì sao bạn cáo buồn?");

        var result = await Check(session);

        Assert.True(result is { Addressed: true, HasQuestion: true, PromptAudioUrl: null });
    }

    [Theory]
    [InlineData(StorytellingVoiceInputMode.WindowAndPushToTalk, false, true)]
    [InlineData(StorytellingVoiceInputMode.PushToTalk, false, true)]
    [InlineData(StorytellingVoiceInputMode.Off, false, true)]
    [InlineData(StorytellingVoiceInputMode.HandsFree, true, true)]
    [InlineData(StorytellingVoiceInputMode.HandsFree, false, false)]
    public async Task WithoutHandsFreePermission_AudioNeverReachesTheProvider(
        StorytellingVoiceInputMode mode, bool bedtime, bool conversation)
    {
        var (session, _, _) = Seed(mode, bedtime, conversation);

        await Assert.ThrowsAsync<ForbiddenException>(() => Check(session));
        _wake.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListenOnlyOrUnapprovedStory_IsRejectedBeforeRecognition()
    {
        var (session, _, _) = Seed();
        _h.Progress.Add(new ReadingProgress { ChildProfileId = ReadingHarness.Child, StoryId = session.StoryId, ListenOnly = true });
        await Assert.ThrowsAsync<ForbiddenException>(() => Check(session));

        _h.Progress.Clear();
        _packages.Setup(p => p.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((StorytellingPackageState?)null);
        await Assert.ThrowsAsync<ForbiddenException>(() => Check(session));
        _wake.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task VoiceRevokedWhileRecognizing_DropsTheResult()
    {
        var (session, _, _) = Seed();
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                _h.Policies.Single().VoiceAnswersEnabled = false;
                return ["Tale ơi"];
            });

        await Assert.ThrowsAsync<ForbiddenException>(() => Check(session));
    }

    [Fact]
    public async Task RecognizerMissingOrDown_OrEmptyAudio_KeepsTheStoryGoing()
    {
        var (session, _, _) = Seed();
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());

        Assert.False((await Check(session)).Addressed);
        Assert.False((await Check(session, [])).Addressed);
        Assert.False((await Check(session, withWake: false)).Addressed);
        await Assert.ThrowsAsync<BadRequestException>(() => Check(session, new byte[ReadAloudPolicy.MaxAudioBytes + 1]));
    }

    [Theory]
    [InlineData(true, "REPEAT")]
    [InlineData(false, "UNKNOWN")]
    public async Task QuestionTurn_IgnoresAMisheardName(bool calledByName, string expectedIntent)
    {
        var (session, scene, segment) = Seed();
        // Model nghe câu hỏi hay nghe sai tên gọi với độ tin cậy thấp; phần câu hỏi vẫn rõ.
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new RecognizedWord("Thi", 0.1), new RecognizedWord("ơi", 0.9),
            new RecognizedWord("kể", 0.95), new RecognizedWord("lại", 0.95), new RecognizedWord("đi", 0.95)
        ]);

        var result = await Sut().InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = "evt", TurnId = "turn", PackageRevision = 1, SceneId = scene.Id, SegmentId = segment.Id,
            Audio = [1, 2], CalledByName = calledByName
        });

        Assert.Equal(expectedIntent, result.ResolvedIntent);
    }

    [Theory]
    // Tale hỏi "Em gọi Tale phải không?": bé đáp "dạ", hoặc gọi lại mà vẫn bị nghe hơi sai.
    [InlineData("dạ", true)]
    [InlineData("Dạ đúng rồi ạ", true)]
    [InlineData("ừ", true)]
    [InlineData("phải", true)]
    [InlineData("Cali ơi", true)]
    [InlineData("mẹ ơi", false)]
    [InlineData("đúng rồi kể tiếp đi", false)]
    public async Task AnsweringYesToTale_InvitesTheQuestion(string phrase, bool invited)
    {
        var (session, scene, segment) = Seed();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(phrase.Split(' ').Select(word => new RecognizedWord(word, 0.95)).ToArray());

        var result = await Ask(Sut(), (session, scene, segment), "yes");

        Assert.Equal(invited, result.ReplyKey == "listening");
        if (invited) Assert.True(result.ListenAgain);
    }

    private Task<StorytellingInteractResponseDto> Ask(ChildStorytellingService sut, (ReadingSession Session, StoryScene Scene, StorySegment Segment) seed, string turn) =>
        sut.InteractVoiceAsync(ReadingHarness.Child, seed.Session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt-{turn}", TurnId = turn, PackageRevision = 1, SceneId = seed.Scene.Id, SegmentId = seed.Segment.Id,
            Audio = [1, 2], CalledByName = true
        });

    [Fact]
    public async Task CallingAgainWhileTheStorytellerWaits_IsGreetedAgain_AndKeepsListening()
    {
        var seed = Seed();
        // Bộ nghe câu hỏi không biết tên "Tale" nên ra chữ vô nghĩa; bộ nghe tên gọi thì nghe đúng.
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(
            [new RecognizedWord("tăng", 0.9), new RecognizedWord("lên", 0.9), new RecognizedWord("rồi", 0.9)]);
        Hears("Tale ơi.");

        var result = await Ask(Sut(), seed, "t1");

        Assert.True(result.ListenAgain);
        Assert.False(result.IsFallback);
        Assert.Equal("listening", result.ReplyKey);
        Assert.Equal(StorytellingAudioCatalog.WakeText, result.ResponseText);
    }

    [Fact]
    public async Task UnheardQuestion_IsListenedToOnceMore_ThenTheStoryGoesOn()
    {
        var seed = Seed();
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        Hears("");
        var sut = Sut();

        Assert.True((await Ask(sut, seed, "t1")).ListenAgain);
        Assert.False((await Ask(sut, seed, "t2")).ListenAgain);
    }

    [Fact]
    public void WakePrompt_IsOneReviewedItemOfTheFirstScene()
    {
        var first = _h.AddScene(0, "Cáo Nhỏ đi tìm bác Cú Mèo.");
        var second = _h.AddScene(1, "Bác Cú Mèo mở hộp pha lê.");

        Assert.Single(StorytellingAudioCatalog.BuildPartsForScene(first, [], false), x => x.PartKey == StorytellingAudioCatalog.Wake);
        Assert.DoesNotContain(StorytellingAudioCatalog.BuildPartsForScene(second, [], false), x => x.PartKey == StorytellingAudioCatalog.Wake);
    }
}
