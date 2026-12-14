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

/// <summary>Bé xin nghe lại đúng đoạn ("nghe lại đoạn 1 đoạn 2"), kể cả khi bộ nghe câu hỏi không chắc.</summary>
public class StorytellingPageReplayTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IWakePhraseRecognizer> _wake = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();

    private static IReadOnlyList<RecognizedWord> Words(string phrase, double confidence = 0.92) =>
        phrase.Split(' ').Select(word => new RecognizedWord(word, confidence)).ToArray();

    public StorytellingPageReplayTests()
    {
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Theory]
    [InlineData("nghe lại đoạn 1", "1")]
    [InlineData("con muốn nghe lại đoạn một", "1")]
    [InlineData("nghe lại đoạn 1 đoạn 2", "1,2")]
    [InlineData("nghe lại đoạn một và đoạn hai nhé", "1,2")]
    [InlineData("nghe lại trang 1 và 3", "1,3")]
    [InlineData("nghe lại đoạn 1 2", "1,2")]
    [InlineData("nghe lại đoạn 2 rồi đoạn 1", "2,1")]
    [InlineData("nghe lại từ đoạn 1 đến đoạn 3", "1,2,3")]
    [InlineData("kể lại đoạn số 4", "4")]
    [InlineData("kể lại đoạn thứ hai", "2")]
    [InlineData("nghe lại đoạn đầu tiên", "1")]
    [InlineData("nghe lại đoạn mười hai", "12")]
    [InlineData("nghe lại đoạn 2 một lần nữa", "2")]
    [InlineData("nghe lại đoạn một lần nữa", "")]
    [InlineData("kể lại đoạn một chút thôi", "")]
    [InlineData("nghe lại đoạn này hai lần", "")]
    [InlineData("nghe lại đoạn 1 đoạn 1", "1")]
    [InlineData("nghe lại đoạn 0", "")]
    [InlineData("nghe lại từ đoạn 1 đến đoạn 99999999999", "1")]
    public void Parse_ReadsTheRequestedPagesInOrder(string phrase, string expected) =>
        Assert.Equal(expected, string.Join(',', StorytellingPageRequest.Parse(phrase)));

    [Theory]
    [InlineData("nghe lại đoạn 1", "REPEAT", true)]
    [InlineData("cho con nghe đoạn 2", "REPEAT", true)]
    [InlineData("quay về trang 1 đi", "REPEAT", true)]
    [InlineData("kể tiếp đoạn 2", "REPEAT", true)]
    [InlineData("kể lại đi", "REPEAT", false)]
    [InlineData("kể chậm lại đoạn 1", "SLOW_DOWN", false)]
    [InlineData("con không muốn nghe đoạn 2", "DECLINE", false)]
    [InlineData("vì sao đoạn 1 bạn cua buồn", "EXPLAIN", true)]
    public void Speech_ResolvesPageRequestsAsRepeat(string phrase, string intent, bool hasTarget)
    {
        var result = StorytellingIntentResolver.ResolveFromSpeech(Words(phrase), []);
        Assert.Equal(intent, result.Intent);
        Assert.Equal(hasTarget, result.TargetText is not null);
    }

    private (ReadingSession Session, StoryScene[] Scenes, StorySegment[] Segments) Seed(int viewedPage)
    {
        var scenes = Enumerable.Range(0, 4).Select(i => _h.AddScene(i, $"Cua Càng Đỏ dọn bãi biển lần {i}.")).ToArray();
        var segments = scenes.Select(scene => _h.AddSegment(scene, 0, scene.SceneText)).ToArray();
        var session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child, VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
            StorytellingSettings = new StorytellingSettings(true, StorytellingVoiceInputMode.HandsFree, false).ToJson()
        });
        _h.Telemetry.Add(new TelemetryLog
        {
            ReadingSessionId = session.Id, EventType = TelemetryEventType.PageViewed, EventPayload = $$"""{"page":{{viewedPage}}}"""
        });
        _packages.Setup(p => p.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null, []));
        return (session, scenes, segments);
    }

    private Task<StorytellingInteractResponseDto> Ask(
        (ReadingSession Session, StoryScene[] Scenes, StorySegment[] Segments) story, int page,
        bool calledByName = true, IReadOnlyList<int>? pagesPerScene = null, int? currentPage = null) =>
        new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, new StorytellingTurnGuard(), null,
                new StorytellingConversationOptions { Enabled = true }, _packages.Object, wakePhraseRecognizer: _wake.Object)
            .InteractVoiceAsync(ReadingHarness.Child, story.Session.Id, new StorytellingVoiceInteractRequest
            {
                ClientEventId = "evt", TurnId = "turn", PackageRevision = 1,
                SceneId = story.Scenes[page - 1].Id, SegmentId = story.Segments[page - 1].Id,
                Audio = [1, 2], CalledByName = calledByName, PagesPerScene = pagesPerScene,
                CurrentPage = currentPage
            });

    private void Hears(string phrase, double confidence = 0.92) =>
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(Words(phrase, confidence));

    private void WakeHears(string phrase) =>
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([phrase]);

    [Fact]
    public async Task HeardPages_AreReplayedInTheRequestedOrder()
    {
        var story = Seed(viewedPage: 2);
        Hears("nghe lại đoạn 1 đoạn 2");

        var result = await Ask(story, page: 2);

        Assert.Equal((StorytellingIntents.Repeat, StorytellingActions.ReplaySegment), (result.ResolvedIntent, result.Action));
        Assert.Equal([1, 2], result.ReplayPages);
        Assert.Equal("Mình cùng nghe lại đoạn 1 và đoạn 2 nhé.", result.ResponseText);
        _wake.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PageNotReachedYet_IsNeverOpened()
    {
        var story = Seed(viewedPage: 2);
        Hears("nghe lại đoạn 4");
        var future = await Ask(story, page: 2);
        Assert.Equal(StorytellingActions.Fallback, future.Action);
        Assert.Equal(StorytellingIntents.FutureSpoiler, future.ResolvedIntent);
        Assert.Null(future.ReplayPages);

        Hears("nghe lại đoạn 1 đoạn 4");
        Assert.Equal([1], (await Ask(story, page: 2)).ReplayPages);

        Hears("nghe lại đoạn 9");
        var missing = await Ask(story, page: 2);
        Assert.Equal("Truyện này chỉ có 4 đoạn thôi, em chọn đoạn khác nhé.", missing.ResponseText);
        Assert.True(missing.IsFallback);
    }

    [Fact]
    public async Task SceneClaimedByTheBrowserButNeverOpened_DoesNotUnlockEarlierPages()
    {
        var story = Seed(viewedPage: 1);
        Hears("nghe lại đoạn 3");
        Assert.Null((await Ask(story, page: 4)).ReplayPages);
    }

    [Fact]
    public async Task ResumedSession_CanGoBackToPagesBeforeTheCurrentOne()
    {
        var story = Seed(viewedPage: 3); // mở lại truyện ở trang 3: phiên này chưa có nhật ký trang 2
        Hears("nghe lại đoạn 2");
        Assert.Equal([2], (await Ask(story, page: 3)).ReplayPages);
    }

    [Fact]
    public async Task SceneWithSeveralPictures_UsesThePageNumbersTheChildSees()
    {
        var story = Seed(viewedPage: 2);
        Hears("nghe lại trang 3");
        // Cảnh đầu có 2 trang: trang 3 trên màn là cảnh thứ hai, đã mở.
        Assert.Equal([3], (await Ask(story, page: 2, pagesPerScene: [2, 1, 1, 1])).ReplayPages);
        // Số trang gửi lên không khớp truyện thì coi như mỗi cảnh một trang: trang 3 chưa mở.
        Assert.Null((await Ask(story, page: 2, pagesPerScene: [9, 9])).ReplayPages);
    }

    [Fact]
    public async Task LaterPictureOfTheCurrentScene_IsNotOpenedBeforeTheChildReachesIt()
    {
        var story = Seed(viewedPage: 1);
        Hears("nghe đoạn 3");
        // Cảnh đầu có trang 1–3, bé đang ở trang 1.
        Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask(story, page: 1, pagesPerScene: [3, 1, 1, 1], currentPage: 1)).ResolvedIntent);
        Hears("nghe lại đoạn 2");
        Assert.Equal([2], (await Ask(story, page: 1, pagesPerScene: [3, 1, 1, 1], currentPage: 2)).ReplayPages);
    }

    [Theory]
    [InlineData("vì sao ở đoạn số 2 bạn cua khóc", false)]
    [InlineData("con ở số 12 đường Lê Lợi", true)]
    public async Task SectionNumber_IsNotMistakenForAHomeAddress(string phrase, bool isPrivate)
    {
        var story = Seed(viewedPage: 2);
        Hears(phrase);
        Assert.Equal(isPrivate, (await Ask(story, page: 2)).ReplyKey == "private");
    }

    [Theory]
    [InlineData("kể chuyện ơi dừng lại", "PAUSE")]
    [InlineData("dừng lại đi", "PAUSE")]
    [InlineData("tale ơi dừng kể nhé", "PAUSE")]
    [InlineData("con muốn dừng", "PAUSE")]
    [InlineData("ngừng lại ạ", "PAUSE")]
    [InlineData("đừng dừng lại", "UNKNOWN")]
    [InlineData("đèn đỏ thì bạn nhím dừng lại", "UNKNOWN")] // đang kể về truyện, không phải ra lệnh
    public async Task PlainStopWords_PauseOnlyWhenTheyAreTheWholeRequest(string phrase, string intent)
    {
        var story = Seed(viewedPage: 2);
        Hears(phrase);
        Assert.Equal(intent, (await Ask(story, page: 2)).ResolvedIntent);
    }

    [Fact]
    public async Task SameModelForBothHearings_DoesNotActOnSpeechAlreadyRejected()
    {
        var story = Seed(viewedPage: 2);
        Hears("dừng lại", 0.3);
        WakeHears("dừng lại");
        _wake.Setup(w => w.SharesQuestionModel).Returns(true);

        Assert.Equal(StorytellingIntents.Unknown, (await Ask(story, page: 2)).ResolvedIntent);
        _wake.Verify(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SameModelForBothHearings_StillGreetsTheChildWhoCallsAgain()
    {
        var story = Seed(viewedPage: 2);
        Hears("kể chuyện ơi");
        _wake.Setup(w => w.SharesQuestionModel).Returns(true);

        var result = await Ask(story, page: 2);

        Assert.Equal("listening", result.ReplyKey);
        Assert.True(result.ListenAgain);
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.55)]
    public async Task UnsureSpeech_FallsBackToTheNameRecognizer_ForCommands(double confidence)
    {
        var story = Seed(viewedPage: 2);
        Hears("nghe lại", confidence);
        WakeHears("Tale ơi, nghe lại đoạn một.");

        Assert.Equal([1], (await Ask(story, page: 2)).ReplayPages);
    }

    [Theory]
    [InlineData("Tale ơi, kể chậm lại nhé!", "SLOW_DOWN")]
    [InlineData("Tale ơi, kể tiếp đi", "RESUME")]
    [InlineData("Tale ơi, tạm dừng", "PAUSE")]
    [InlineData("Tale ơi, vì sao bạn cua buồn?", "UNKNOWN")] // câu hỏi nội dung phải nghe chắc mới được hiểu
    [InlineData("Tale ơi, em sợ quá", "UNKNOWN")]
    [InlineData("Tale ơi", "FIXED_REPLY")] // gọi lại khi người kể đang chờ: đáp "nghe đây" rồi nghe tiếp
    [InlineData("", "UNKNOWN")]
    public async Task NameRecognizer_IsOnlyTrustedForPlaybackCommands(string heard, string intent)
    {
        var story = Seed(viewedPage: 2);
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SpeechRecognitionUnavailableException());
        WakeHears(heard);

        Assert.Equal(intent, (await Ask(story, page: 2)).ResolvedIntent);
    }

    [Theory]
    [InlineData("nghe lại", 0.3)] // không chắc
    [InlineData("nghĩa lại đoàn một", 0.92)] // nghe nhầm mà vẫn tưởng là chắc
    public async Task PressingTheTalkButton_AlsoGetsTheSecondHearing(string misheard, double confidence)
    {
        var story = Seed(viewedPage: 2);
        Hears(misheard, confidence);
        WakeHears("Nghe lại đoạn một.");

        Assert.Equal([1], (await Ask(story, page: 2, calledByName: false)).ReplayPages);
    }

    [Fact]
    public async Task ConfidentMishearing_AfterTheNameCall_GetsTheSecondHearing()
    {
        var story = Seed(viewedPage: 2);
        Hears("nghĩa lại đoàn một");
        WakeHears("Tale ơi, nghe lại đoạn một.");

        Assert.Equal([1], (await Ask(story, page: 2)).ReplayPages);
    }

    [Theory]
    [InlineData("vì sao bạn cua buồn")] // câu hỏi nghe rõ: trả lời luôn, không bắt bé chờ thêm
    [InlineData("kể chậm lại")]
    public async Task SecondHearing_IsSkipped_WhenTheChildWasUnderstood(string phrase)
    {
        var story = Seed(viewedPage: 2);
        Hears(phrase);
        WakeHears("Tale ơi, nghe lại đoạn một.");

        Assert.Null((await Ask(story, page: 2)).ReplayPages);
        _wake.VerifyNoOtherCalls();
    }
}
