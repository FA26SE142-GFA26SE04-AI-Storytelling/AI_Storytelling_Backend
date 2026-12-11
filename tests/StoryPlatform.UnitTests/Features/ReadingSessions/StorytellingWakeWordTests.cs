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

    [Theory]
    [InlineData("Ti ơi vì sao bạn thỏ buồn", "vì sao bạn thỏ buồn")]
    [InlineData("Hà Lê ơi kể lại đi", "kể lại đi")]
    [InlineData("Ta Ơi Vì sao", "Vì sao")]
    [InlineData("Bạn kể chuyện ơi vì sao bạn thỏ buồn", "vì sao bạn thỏ buồn")]
    [InlineData("kể lại đi", "kể lại đi")]
    [InlineData("vì sao bạn thỏ gọi mẹ ơi", "vì sao bạn thỏ gọi mẹ ơi")]
    public void StripCall_RemovesOnlyALeadingCall(string heard, string expected)
    {
        var words = heard.Split(' ').Select(word => new RecognizedWord(word, 0.9)).ToArray();

        Assert.Equal(expected, string.Join(' ', StorytellingWakeWord.StripCall(words).Select(word => word.Text)));
    }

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
            .ReturnsAsync(text);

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

    [Fact]
    public async Task OtherSpeech_IsNotAddressed_AndLeavesNoTrace()
    {
        var (session, _, _) = Seed();
        var before = _h.Telemetry.Count;
        Hears("Tèo ơi, vào ăn cơm đi con.");

        var result = await Check(session);

        Assert.Equal(new StorytellingWakeCheckDto(false, false, null, null), result);
        Assert.Equal(before, _h.Telemetry.Count);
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
                return "Tale ơi";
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
