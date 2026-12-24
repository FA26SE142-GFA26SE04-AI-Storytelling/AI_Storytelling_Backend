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

    [Theory]
    // Bé đang ở đoạn 3, chưa nghe hết câu nào của đoạn này: đoạn vừa nghe là đoạn 2.
    [InlineData("nghe lại đoạn trước", "2")]
    [InlineData("em muốn nghe đoạn trước", "2")]
    [InlineData("quay lại đoạn trước đó đi", "2")]
    [InlineData("cho em nghe đoạn vừa rồi", "2")]
    [InlineData("nghe lại đoạn vừa nghe", "2")]
    [InlineData("nghe lại các đoạn trước", "1,2")]
    [InlineData("kể lại những đoạn vừa nghe", "1,2")]
    [InlineData("nghe lại hai đoạn trước", "1,2")]
    [InlineData("nghe lại 1 đoạn trước", "2")]
    public async Task EarlierPagesWithoutANumber_AreReplayed(string phrase, string pages)
    {
        var story = Seed(viewedPage: 3);
        Hears(phrase);

        var result = await Ask(story, page: 3, currentPage: 3);

        Assert.Equal(StorytellingActions.ReplaySegment, result.Action);
        Assert.Equal(pages, string.Join(',', result.ReplayPages ?? []));
    }

    [Fact]
    public async Task EarlierPage_IsAlsoUnderstoodByTheSecondHearing_AndNeverGoesBelowTheFirstPage()
    {
        var story = Seed(viewedPage: 3);
        Hears("nghe", 0.3);
        WakeHears("Tale ơi, nghe lại đoạn trước.");
        Assert.Equal([2], (await Ask(story, page: 3, currentPage: 3)).ReplayPages);
        Assert.Equal([1], (await Ask(story, page: 1, currentPage: 1)).ReplayPages);
    }

    [Theory]
    [InlineData("nội dung đoạn trước là gì", "nội dung đoạn 2 là gì")]
    [InlineData("đoạn vừa nghe kể về gì", "đoạn 2 kể về gì")]
    [InlineData("đoạn vừa kể gì", "đoạn 2 kể gì")]
    [InlineData("nội dung các đoạn vừa nghe là gì", "nội dung câu chuyện này là gì")]
    [InlineData("nhắc lại nội dung những đoạn trước", "nhắc lại nội dung câu chuyện này")]
    [InlineData("đoạn trước khi thỏ ngủ có gì", "đoạn trước khi thỏ ngủ có gì")]
    [InlineData("nội dung đoạn 1 là gì", "nội dung đoạn 1 là gì")]
    [InlineData("vì sao thỏ khóc", "vì sao thỏ khóc")]
    public void EarlierPages_AreNamedByNumber(string said, string understood) =>
        Assert.Equal(understood, StorytellingPageRequest.NamePages(said, new StorytellingPagePosition(3, 2)));

    [Theory]
    [InlineData("nội dung đoạn trước là gì", "SECTION_CONTENT")]
    [InlineData("nội dung đoạn vừa rồi là gì", "SECTION_CONTENT")]
    [InlineData("đoạn vừa nghe kể về gì", "SECTION_CONTENT")]
    [InlineData("nội dung các đoạn vừa nghe là gì", "STORY_CONTENT")]
    [InlineData("các đoạn trước nói về gì", "STORY_CONTENT")]
    public async Task ContentOfEarlierPages_IsAStoryQuestion_NotAWordMeaning(string phrase, string intent)
    {
        var story = Seed(viewedPage: 3);
        Hears(phrase);
        Assert.Equal(intent, (await Ask(story, page: 3, currentPage: 3)).ResolvedIntent);
    }

    [Fact]
    public void MisheardName_FollowedByAnEarlierPage_StillCallsTale() =>
        Assert.Equal(new StorytellingWakeMatch(true, true), StorytellingWakeWord.Match("trai ơi quay lại đoạn trước"));

    [Theory]
    [InlineData("trời ơi", 0.9, "", "listening")] // chỉ là tiếng gọi bị nghe sai
    [InlineData("tơ", 0.3, "Tale ơi bé", "listening")] // bộ nghe tên thấy tiếng gọi và không có yêu cầu nào
    [InlineData("em muốn nghe", 0.9, "", "listening")] // bé ngừng giữa câu, không phải đồng ý
    [InlineData("em muốn hỏi", 0.9, "", "listening")]
    [InlineData("mẹ ơi", 0.9, "", null)]
    [InlineData("tơ", 0.3, "Tale ơi, vì sao bạn cua buồn?", null)]
    public async Task CallWithoutARequest_InvitesTheQuestion_InsteadOfSayingItWasUnclear(
        string heard, double confidence, string second, string? reply)
    {
        var story = Seed(viewedPage: 2);
        Hears(heard, confidence);
        WakeHears(second);

        var result = await Ask(story, page: 2);

        Assert.Equal(reply, result.ReplyKey);
        if (reply is not null) Assert.True(result.ListenAgain);
    }

    // ---------- Chuyển tới đoạn bất kỳ, và truyện đã nghe hết ----------

    /// <summary>Bé đứng ở đoạn 2, đã mở tới đoạn 4.</summary>
    [Theory]
    [InlineData("chuyển tới đoạn số 4")]
    [InlineData("chuyển đến đoạn 4 đi")]
    [InlineData("chuyển qua đoạn 4 giúp em")]
    [InlineData("em muốn chuyển tới đoạn bốn")]
    [InlineData("chuyển tới đoạn 4 được không")]
    [InlineData("đi tới trang 4")]
    [InlineData("tới đoạn 4 nhé")]
    [InlineData("nhảy tới đoạn 4")]
    [InlineData("tua tới đoạn 4")]
    [InlineData("cho em xem đoạn 4")]
    [InlineData("đoạn 4 đi")]
    [InlineData("chuyển tới đoạn cuối")]
    [InlineData("nghe đoạn cuối cùng")]
    [InlineData("kể lại đoạn cuối của câu chuyện")]
    [InlineData("nghe lại cái khúc cuối ấy")]
    [InlineData("qua khúc số bốn với")]
    public async Task AnyWayOfAskingToMove_OpensAPageAlreadyReached(string phrase)
    {
        var story = Seed(viewedPage: 4);
        Hears(phrase);
        WakeHears(phrase);

        var result = await Ask(story, page: 2, currentPage: 2);

        Assert.Equal(StorytellingActions.ReplaySegment, result.Action);
        Assert.Equal([4], result.ReplayPages);
    }

    [Theory]
    [InlineData("đến đoạn 4 bạn cua khóc")] // bé đang kể
    [InlineData("tới đoạn 4 chưa")] // hỏi tiến độ
    [InlineData("em không muốn chuyển tới đoạn 4")]
    [InlineData("đoạn 4 kể gì")]
    [InlineData("vì sao tới đoạn 4 bạn cua khóc")]
    public async Task TalkingAboutAPage_IsNotARequestToMove(string phrase)
    {
        var story = Seed(viewedPage: 4);
        Hears(phrase);
        WakeHears(phrase);

        Assert.Null((await Ask(story, page: 2, currentPage: 2)).ReplayPages);
    }

    [Theory]
    [InlineData("chuyển tới đoạn 4")]
    [InlineData("chuyển tới đoạn cuối")]
    [InlineData("cho em biết đoạn cuối có gì")]
    public async Task PageNeverReached_StaysClosed_HoweverItIsAsked(string phrase)
    {
        var story = Seed(viewedPage: 2);
        Hears(phrase);
        WakeHears(phrase);

        var result = await Ask(story, page: 2, currentPage: 2);

        Assert.Equal((StorytellingIntents.FutureSpoiler, StorytellingActions.Fallback), (result.ResolvedIntent, result.Action));
        Assert.Null(result.ReplayPages);
    }

    /// <summary>Nghe hết truyện ở lần đọc trước, hôm nay mở lại từ đoạn 1.</summary>
    [Fact]
    public async Task StoryFinishedBefore_OpensEveryPage_WhenItIsReadAgain()
    {
        var story = Seed(viewedPage: 1);
        FinishedBefore(story);

        Hears("chuyển tới đoạn 4");
        Assert.Equal([4], (await Ask(story, page: 1, currentPage: 1)).ReplayPages);
        Hears("nghe đoạn 3");
        Assert.Equal([3], (await Ask(story, page: 1, currentPage: 1)).ReplayPages);
        Hears("chuyển sang đoạn tiếp theo");
        Assert.Equal([2], (await Ask(story, page: 1, currentPage: 1)).ReplayPages);
    }

    [Theory]
    [InlineData("other child")]
    [InlineData("other story")]
    [InlineData("other version")] // nội dung đã đổi thì phần mới chưa nghe
    [InlineData("deleted")]
    [InlineData("abandoned")]
    public async Task OnlyTheSameChildFinishingTheSameVersion_Counts(string why)
    {
        var story = Seed(viewedPage: 1);
        var before = FinishedBefore(story);
        switch (why)
        {
            case "other child": before.ChildProfileId = ReadingHarness.OtherChild; break;
            case "other story": before.StoryId++; break;
            case "other version": before.StoryVersionId++; break;
            case "deleted": before.IsDeleted = true; break;
            default: before.Status = SessionStatus.Abandoned; break;
        }

        Hears("chuyển tới đoạn 4");
        Assert.Null((await Ask(story, page: 1, currentPage: 1)).ReplayPages);
    }

    /// <summary>Nghe tới hết đoạn cuối nhưng chưa bấm "Bé đã đọc xong": vẫn là đã nghe hết, kể cả nghe làm nhiều lần.</summary>
    [Fact]
    public async Task HearingTheLastPageToTheEnd_AlsoCountsAsFinished()
    {
        var story = Seed(viewedPage: 1);
        var before = FinishedBefore(story);
        before.Status = SessionStatus.Abandoned;
        foreach (var page in new[] { 2, 3 }) Log(before, TelemetryEventType.PageViewed, $$"""{"page":{{page}}}""");
        Hears("chuyển tới đoạn 4");
        Assert.Null((await Ask(story, page: 1, currentPage: 1)).ReplayPages);

        Log(before, TelemetryEventType.TtsCompleted, """{"page":4,"segmentOrder":0,"playedFullSegment":false}""");
        Assert.Null((await Ask(story, page: 1, currentPage: 1)).ReplayPages);

        Log(before, TelemetryEventType.TtsCompleted, """{"page":4,"segmentOrder":0,"playedFullSegment":true}""");
        Assert.Equal([4], (await Ask(story, page: 1, currentPage: 1)).ReplayPages);
    }

    /// <summary>Đã nghe hết ở lần trước thì "đoạn vừa nghe" vẫn là đoạn vừa nghe của lần này.</summary>
    [Fact]
    public async Task StoryFinishedBefore_StillKnowsWhatWasJustHeardThisTime()
    {
        var story = Seed(viewedPage: 3);
        FinishedBefore(story);
        Hears("nghe lại đoạn vừa nghe");
        Assert.Equal([2], (await Ask(story, page: 3, currentPage: 3)).ReplayPages);
    }

    /// <summary>Đang ở đoạn 4, xin nghe lại đoạn 2 rồi đoạn 1: "chỗ lúc nãy" là đoạn 4 đang nghe dở, không phải đoạn 2.</summary>
    [Theory]
    [InlineData("quay lại chỗ lúc nãy")]
    [InlineData("quay lại đoạn đang nghe dở")]
    [InlineData("về đoạn lúc nãy đi")]
    [InlineData("chuyển tới chỗ cũ")]
    public async Task GoingBackToWhereTheChildLeftOff_NeedsNoNumber(string phrase)
    {
        var story = Seed(viewedPage: 4);
        Log(story.Session, TelemetryEventType.StorytellingTurn, $$"""{"action":"REPLAY_SEGMENT","sceneId":{{story.Scenes[3].Id}}}""");
        Log(story.Session, TelemetryEventType.StorytellingTurn, $$"""{"action":"REPLAY_SEGMENT","sceneId":{{story.Scenes[1].Id}}}""");
        Hears(phrase);
        WakeHears(phrase);

        Assert.Equal([4], (await Ask(story, page: 1, currentPage: 1)).ReplayPages);
    }

    [Theory]
    [InlineData("nội dung đoạn cuối là gì", "nội dung đoạn 6 là gì")]
    [InlineData("đoạn sau có gì", "đoạn 4 có gì")]
    [InlineData("chuyển sang đoạn kế tiếp", "chuyển sang đoạn 4")]
    [InlineData("đoạn sau khi thỏ ngủ có gì", "đoạn sau khi thỏ ngủ có gì")]
    [InlineData("quay lại chỗ lúc nãy", "quay lại đoạn 5")]
    [InlineData("đoạn lúc nãy kể gì", "đoạn lúc nãy kể gì")]
    [InlineData("quay lại chỗ thỏ ngủ", "quay lại chỗ thỏ ngủ")]
    public void LaterPages_AreNamedByNumber(string said, string understood) =>
        Assert.Equal(understood, StorytellingPageRequest.NamePages(said, new StorytellingPagePosition(3, 2, Last: 6, Next: 4, LeftOff: 5)));

    [Theory]
    [InlineData("chuyển sang đoạn tiếp theo")]
    [InlineData("quay lại chỗ lúc nãy")]
    public void NothingToNameThen_KeepsTheWords(string said) =>
        Assert.Equal(said, StorytellingPageRequest.NamePages(said, new StorytellingPagePosition(3, 2, Last: 6)));

    [Fact]
    public void MovingAndAsking_AreBothHeard() =>
        Assert.Equal(("chuyển tới đoạn 4", "cho em biết vì sao thỏ khóc"),
            StorytellingSpokenRequest.Split("chuyển tới đoạn 4 rồi cho em biết vì sao thỏ khóc"));

    [Fact]
    public void ComparingTwoPages_IsStillOneQuestion() =>
        Assert.Null(StorytellingSpokenRequest.Split("đoạn 3 và đoạn 5 khác nhau như thế nào"));

    private ReadingSession FinishedBefore((ReadingSession Session, StoryScene[] Scenes, StorySegment[] Segments) story)
    {
        var before = _h.AddSession(SessionStatus.Completed);
        before.StoryId = story.Session.StoryId;
        before.CompletedAt = DateTime.UtcNow.AddDays(-3);
        return before;
    }

    private void Log(ReadingSession session, TelemetryEventType type, string payload) => _h.Telemetry.Add(new TelemetryLog
    {
        Id = _h.Telemetry.Count + 1, ReadingSessionId = session.Id, EventType = type, EventPayload = payload, OccurredAt = DateTime.UtcNow
    });
}
