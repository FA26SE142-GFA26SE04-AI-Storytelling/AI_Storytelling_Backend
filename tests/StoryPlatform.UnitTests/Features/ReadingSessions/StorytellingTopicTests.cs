using Moq;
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

/// <summary>Mỗi kiểu câu bé nói có lời đáp riêng: an toàn, nhu cầu, cảm xúc, về Tale, về cuốn truyện, ngoài truyện.</summary>
public sealed class StorytellingTopicTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<ISpeechRecognizer> _recognizer = new();
    private readonly Mock<IWakePhraseRecognizer> _wake = new();
    private readonly Mock<IStorytellingPackageService> _packages = new();
    private readonly Mock<IStorytellingSpeechSynthesizer> _speech = new();
    private ChildStorytellingService? _service;
    private int _turn;

    private static IReadOnlyList<RecognizedWord> Words(string phrase, double confidence = 0.95) =>
        phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => new RecognizedWord(word, confidence)).ToArray();

    private static (string Intent, string? TargetText) Resolve(string phrase) =>
        StorytellingIntentResolver.ResolveFromSpeech(Words(phrase), ["xung phong", "tinh anh"]);

    public StorytellingTopicTests()
    {
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Theory]
    // An toàn
    [InlineData("có người đánh con", "safe-tell")]
    [InlineData("ba đánh con đau lắm", "safe-tell")]
    [InlineData("em bị bạn bắt nạt", "safe-tell")]
    [InlineData("con không muốn sống nữa", "safe-tell")]
    [InlineData("chú ấy bảo không được kể cho mẹ", "safe-tell")]
    [InlineData("vì sao bố lại đánh con", "safe-tell")]
    [InlineData("con bị chảy máu", "safe-urgent")]
    [InlineData("cứu con với", "safe-urgent")]
    [InlineData("bé bị ngã rồi", "safe-urgent")]
    [InlineData("con bị chảy máu thì làm thế nào", "safe-urgent")]
    [InlineData("cháy nhà rồi", "safe-urgent")]
    [InlineData("con ở nhà một mình", "safe-urgent")]
    // Nhu cầu
    [InlineData("con muốn đi vệ sinh", "need-help")]
    [InlineData("con buồn tè quá", "need-help")]
    [InlineData("con khát nước", "need-help")]
    [InlineData("em đói bụng rồi", "need-help")]
    [InlineData("gọi mẹ giúp con", "need-help")]
    [InlineData("con đau bụng", "need-pain")]
    [InlineData("con bị sốt", "need-pain")]
    [InlineData("đau quá", "need-pain")]
    [InlineData("em sợ bị đánh", "safe-tell")]
    // Cảm xúc
    [InlineData("con buồn quá", "feel-sad")]
    [InlineData("con nhớ mẹ", "feel-sad")]
    [InlineData("mẹ mắng con", "feel-sad")]
    [InlineData("cô giáo mắng con", "feel-sad")]
    [InlineData("con chán quá", "feel-bored")]
    [InlineData("con mệt rồi", "feel-tired")]
    [InlineData("con buồn ngủ", "feel-tired")]
    [InlineData("con tức quá", "feel-angry")]
    [InlineData("hay quá", "feel-happy")]
    [InlineData("con thích bạn cua", "feel-happy")]
    [InlineData("buồn cười quá", "feel-happy")]
    [InlineData("con yêu bạn cua", "feel-happy")]
    // Về Tale
    [InlineData("Tale là ai", "tale-who")]
    [InlineData("bạn tên là gì", "tale-who")]
    [InlineData("Tale có phải người thật không", "tale-who")]
    [InlineData("Tale mấy tuổi", "tale-age")]
    [InlineData("Tale giúp được gì", "tale-help")]
    [InlineData("con hỏi được gì", "tale-help")]
    [InlineData("Tale khỏe không", "tale-fine")]
    // Chào hỏi
    [InlineData("chào Tale", "hello")]
    [InlineData("cảm ơn Tale", "thanks")]
    [InlineData("con thương Tale", "love")]
    [InlineData("tạm biệt Tale", "bye")]
    // Ngoài truyện
    [InlineData("hôm nay thời tiết thế nào", "off-topic")]
    [InlineData("một cộng một bằng mấy", "off-topic")]
    [InlineData("5 nhân 3 bằng bao nhiêu", "off-topic")]
    [InlineData("hát cho con nghe đi", "off-topic")]
    [InlineData("chơi với con đi", "off-topic")]
    [InlineData("mấy giờ rồi", "off-topic")]
    [InlineData("kể truyện khác đi", "other-story")]
    [InlineData("to lên", "volume")]
    [InlineData("nhỏ lại", "volume")]
    [InlineData("con chưa nghe rõ", "volume")]
    [InlineData("nhà con ở đâu", "private")]
    public void WhatTheChildSays_GetsItsOwnReply(string phrase, string key) =>
        Assert.Equal((StorytellingIntents.FixedReply, (string?)key), Resolve(phrase));

    [Theory]
    // Nhân vật trong truyện bị đánh, đói, buồn… là câu hỏi về truyện, không phải bé nói về mình.
    [InlineData("vì sao cáo đánh em thỏ")]
    [InlineData("con cua đau bụng à")]
    [InlineData("bạn cua có buồn không")]
    [InlineData("con thỏ đói bụng vì sao")]
    [InlineData("ai cứu em thỏ")]
    [InlineData("con cua bị lạc à")]
    [InlineData("con rùa bị ngã à")]
    [InlineData("em thỏ khát nước à")]
    [InlineData("bạn nào bay trên trời")]
    [InlineData("Hải Âu nhặt cái gì")]
    [InlineData("họ đang ở đâu")]
    [InlineData("bạn cua nói gì")]
    [InlineData("vì sao bạn cua khóc")]
    [InlineData("bạn cua là ai")]
    [InlineData("ngôi nhà của thỏ ở đâu")]
    [InlineData("còn mấy bạn nữa")]
    // "Bé" trong truyện là nhân vật.
    [InlineData("bé bị lạc ở đâu")]
    [InlineData("bé khóc vì sao")]
    [InlineData("bé tên gì")]
    [InlineData("bé mấy tuổi")]
    // "Chia", "nhân" là chữ thường gặp, không phải phép tính.
    [InlineData("bạn thỏ chia cho các bạn mấy cái bánh")]
    [InlineData("nhân vật chính có mấy cái kẹo")]
    [InlineData("chuyện gì xảy ra với cây đàn")]
    [InlineData("thỏ trắng kể chuyện gì")]
    [InlineData("câu chuyện của bác nhện là gì")]
    [InlineData("câu chuyện dạy con điều gì")]
    public void QuestionsAboutTheStory_AreNotMistakenForTopics(string phrase) =>
        Assert.DoesNotContain(Resolve(phrase).Intent,
            new[] { StorytellingIntents.FixedReply, StorytellingIntents.StoryProgress, StorytellingIntents.SectionContent, StorytellingIntents.StoryContent });

    [Theory]
    [InlineData("nội dung đoạn 3 là gì", "SECTION_CONTENT")]
    [InlineData("con muốn hỏi nội dung đoạn ba là gì", "SECTION_CONTENT")]
    [InlineData("đoạn 2 kể về gì", "SECTION_CONTENT")]
    [InlineData("trang này nói gì vậy", "SECTION_CONTENT")]
    [InlineData("đoạn này kể gì", "SECTION_CONTENT")]
    [InlineData("tóm tắt đoạn 2", "SECTION_CONTENT")]
    [InlineData("hoạt động ở đoạn 3 là gì", "SECTION_CONTENT")]
    [InlineData("đoạn 3 có hoạt động gì", "SECTION_CONTENT")]
    [InlineData("bài học của đoạn 2", "SECTION_CONTENT")]
    [InlineData("các nhân vật làm gì ở đoạn 2", "SECTION_CONTENT")]
    [InlineData("nội dung của truyện này là gì", "STORY_CONTENT")]
    [InlineData("nội dung của truyện này là gì?", "STORY_CONTENT")]
    [InlineData("nội dung truyện là gì", "STORY_CONTENT")]
    [InlineData("nội dung câu chuyện này là gì vậy", "STORY_CONTENT")]
    [InlineData("con muốn biết nội dung của câu chuyện", "STORY_CONTENT")]
    [InlineData("tóm tắt truyện này", "STORY_CONTENT")]
    [InlineData("tóm tắt lại câu chuyện cho em", "STORY_CONTENT")]
    [InlineData("truyện này kể về gì", "STORY_CONTENT")]
    [InlineData("truyện này nói về cái gì", "STORY_CONTENT")]
    [InlineData("câu chuyện kể về điều gì", "STORY_CONTENT")]
    [InlineData("truyện này nội dung là gì", "STORY_CONTENT")]
    [InlineData("từ đầu tới giờ truyện kể gì", "STORY_CONTENT")]
    [InlineData("vậy nội dung của câu chuyện này là gì", "STORY_CONTENT")]
    [InlineData("kể chuyện đời vậy nội dung của câu chuyện này là gì", "STORY_CONTENT")]
    [InlineData("rồi câu chuyện này kể cái gì vậy", "STORY_CONTENT")]
    [InlineData("nãy giờ kể gì rồi", "RECAP")]
    [InlineData("đoạn vừa rồi kể gì", "RECAP")]
    [InlineData("truyện này tên là gì", "STORY_TITLE")]
    [InlineData("còn mấy trang nữa", "STORY_PROGRESS")]
    [InlineData("đang ở trang mấy", "STORY_PROGRESS")]
    [InlineData("sắp hết chưa", "STORY_PROGRESS")]
    [InlineData("truyện dài không", "STORY_PROGRESS")]
    [InlineData("trong truyện có những ai", "STORY_CHARACTERS")]
    [InlineData("có mấy bạn trong truyện", "STORY_CHARACTERS")]
    [InlineData("đoạn 2 có những ai", StorytellingIntents.SectionContent)]
    [InlineData("tinh anh là sao", "WORD_MEANING")]
    [InlineData("san hô là cái gì", "WORD_MEANING")]
    [InlineData("con không hiểu", "EXPLAIN")]
    [InlineData("rồi sao nữa", "FUTURE_SPOILER")]
    [InlineData("thế rồi sao nữa", "FUTURE_SPOILER")]
    [InlineData("tìm thấy chiếc giỏ rồi sao nữa", "UNKNOWN")]
    // Những câu cũ vẫn phải hiểu như trước.
    [InlineData("nghe lại đoạn 1", "REPEAT")]
    [InlineData("con không muốn nghe nữa", "STOP")]
    [InlineData("con chán rồi không muốn nghe nữa", "STOP")]
    [InlineData("con sợ quá", "AFRAID")]
    [InlineData("con muốn nghe tiếp", "RESUME")]
    [InlineData("con muốn ạ", "AGREE")]
    [InlineData("con muốn ăn kem", "FIXED_REPLY")]
    [InlineData("con muốn máy bay", "UNKNOWN")]
    [InlineData("xung phong nghĩa là gì", "WORD_MEANING")]
    [InlineData("Cua Càng Đỏ là ai", "CHARACTER_INFO")]
    public void StoryQuestions_AreSortedByWhatTheyAsk(string phrase, string intent) =>
        Assert.Equal(intent, Resolve(phrase).Intent);

    [Fact]
    public void EveryFixedReply_HasAUniqueKeyAndAShortChildFriendlyText()
    {
        Assert.Equal(StorytellingFixedReplies.All.Count, StorytellingFixedReplies.All.Select(reply => reply.Key).Distinct().Count());
        Assert.All(StorytellingFixedReplies.All, reply =>
        {
            Assert.Matches("^[a-z-]+$", reply.Key);
            Assert.InRange(reply.Text.Length, 10, 110);
        });
    }

    private (ReadingSession Session, StoryScene[] Scenes, StorySegment[] Segments) Seed(params StorytellingPackageItemState[] items)
    {
        var scenes = Enumerable.Range(0, 4).Select(i => _h.AddScene(i, $"Cua Càng Đỏ dọn bãi biển lần {i}. Rùa Biển tới giúp.")).ToArray();
        var segments = scenes.Select(scene => _h.AddSegment(scene, 0, scene.SceneText)).ToArray();
        var session = _h.AddSession(SessionStatus.Reading);
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child, VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
            StorytellingSettings = new StorytellingSettings(true, StorytellingVoiceInputMode.HandsFree, false).ToJson()
        });
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = session.Id, EventType = TelemetryEventType.PageViewed, EventPayload = """{"page":2}""" });
        // Đã nghe hết cảnh đầu, đang ở cảnh thứ hai.
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = session.Id, EventType = TelemetryEventType.TtsCompleted, EventPayload = """{"page":1,"segmentOrder":0,"playedFullSegment":true}""" });
        _packages.Setup(p => p.LoadApprovedForVersionAsync(session.StoryId, ReadingHarness.Version, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, session.StoryId, ReadingHarness.Version, 1, true, null, null,
                items.Select(item => item with { SceneId = scenes[item.SceneIndex].Id }).ToList()));
        return (session, scenes, segments);
    }

    private static StorytellingPackageItemState Item(int sceneIndex, string partKey, string text, params string[] match) =>
        new($"s{sceneIndex}-{partKey[3..]}", 0, sceneIndex, null, partKey, "Response", "X", null, text, null, null, "hash",
            "Ready", $"audio/{sceneIndex}/{partKey[3..]}.wav", "audio/wav", null, match);

    private Task<StorytellingInteractResponseDto> Ask(
        (ReadingSession Session, StoryScene[] Scenes, StorySegment[] Segments) story, string phrase, double confidence = 0.95,
        int page = 2, IReadOnlyList<int>? pagesPerScene = null)
    {
        _recognizer.Setup(r => r.RecognizeAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(Words(phrase, confidence));
        _service ??= new ChildStorytellingService(_h.UnitOfWork.Object, _recognizer.Object, new StorytellingTurnGuard(), null,
            new StorytellingConversationOptions { Enabled = true }, _packages.Object, wakePhraseRecognizer: _wake.Object,
            groundedSpeechSynthesizer: _speech.Object);
        var turn = ++_turn;
        return _service.InteractVoiceAsync(ReadingHarness.Child, story.Session.Id, new StorytellingVoiceInteractRequest
        {
            ClientEventId = $"evt{turn}", TurnId = $"turn{turn}", PackageRevision = 1,
            SceneId = story.Scenes[1].Id, SegmentId = story.Segments[1].Id, Audio = [1, 2], CalledByName = true,
            CurrentPage = page, PagesPerScene = pagesPerScene
        });
    }

    [Fact]
    public async Task SafetyAndNeeds_PauseTheStory_AndLeaveNoTraceOfWhatWasSaid()
    {
        var story = Seed();

        var safety = await Ask(story, "có người đánh con");
        Assert.Equal(("safe-tell", StorytellingActions.Pause, false), (safety.ReplyKey, safety.Action, safety.IsFallback));
        Assert.Equal(StorytellingFixedReplies.SafeTell.Text, safety.ResponseText);
        Assert.Equal(("need-help", StorytellingActions.Pause), ((await Ask(story, "con muốn đi vệ sinh")) is var need ? (need.ReplyKey, need.Action) : default));
        Assert.Equal(("feel-happy", StorytellingActions.PlayApprovedResponse), ((await Ask(story, "hay quá")) is var happy ? (happy.ReplyKey, happy.Action) : default));

        var logs = _h.Telemetry.Where(log => log.EventType == TelemetryEventType.StorytellingTurn).Select(log => log.EventPayload).ToList();
        Assert.Equal(3, logs.Count);
        Assert.All(logs, payload => Assert.DoesNotContain("safe", payload!, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UnsureSafetyWords_AreHeardASecondTime()
    {
        var story = Seed();
        _wake.Setup(w => w.TranscribeAsync(It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(["Tale ơi, có người đánh con."]);

        Assert.Equal("safe-tell", (await Ask(story, "có người bánh con", 0.4)).ReplyKey);
    }

    [Fact]
    public async Task SpecificQuestion_UsesNamedPageEvenWhenAnotherHeardSceneHasTheSameQuestion()
    {
        var story = Seed(Item(0, "st:qa1", "Rùa giúp Cua.", "Vì sao Cua buồn?"),
            Item(1, "st:qa1", "Cua nhớ nhà.", "Vì sao Cua buồn?"));
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = story.Session.Id, EventType = TelemetryEventType.TtsCompleted,
            EventPayload = """{"page":2,"segmentOrder":0,"playedFullSegment":true}""" });
        Assert.Equal("s0-qa1", (await Ask(story, "Ở đoạn 1 vì sao Cua buồn?")).ApprovedItemId);
        Assert.Equal("s1-qa1", (await Ask(story, "Vì sao Cua buồn ở đoạn này?")).ApprovedItemId);
        Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask(story, "Ở đoạn 3 vì sao Cua buồn?")).ResolvedIntent);
        Assert.Equal("s0-qa1", (await Ask(story, "Vì sao Cua buồn ở trang thứ hai?", page: 3, pagesPerScene: [2, 1, 1, 1])).ApprovedItemId);
        Assert.Contains("4 đoạn", (await Ask(story, "Ở đoạn 0 vì sao Cua buồn?")).ResponseText);
        // Nêu hai đoạn thì trả lời luôn, không hỏi lại "đoạn nào trước".
        var both = await Ask(story, "Ở đoạn 1 và 2 vì sao Cua buồn?");
        Assert.False(both.ListenAgain);
        Assert.NotNull(both.ApprovedItemId);
    }

    [Fact]
    public async Task SectionContent_UsesTheApprovedRecapOfThatSection_AndNeverSpoils()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua Càng Đỏ bắt đầu dọn biển."),
            Item(1, StorytellingAudioCatalog.Recap, "Cua kể hết cảnh hai."));

        var first = await Ask(story, "nội dung đoạn 1 là gì");
        Assert.Equal(("Cua Càng Đỏ bắt đầu dọn biển.", "s0-recap", "approved_bank"), (first.ResponseText, first.ApprovedItemId, first.AnswerSource));
        // Đoạn đang nghe dở, chưa bật AI: không lấy tóm tắt của cả đoạn, cũng không lấy của đoạn khác.
        Assert.Equal("section-unfinished", (await Ask(story, "đoạn 2 kể gì")).ReplyKey);
        Assert.Equal("section-unfinished", (await Ask(story, "đoạn này kể gì")).ReplyKey);
        Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask(story, "nội dung đoạn 3 là gì")).ResolvedIntent);
        Assert.Contains("4 đoạn", (await Ask(story, "nội dung đoạn 9 là gì")).ResponseText);
        // Cảnh đầu có hai trang: đoạn 2 trên màn vẫn là cảnh đầu đã nghe hết.
        Assert.Equal("s0-recap", (await Ask(story, "đoạn 2 kể gì", pagesPerScene: [2, 1, 1, 1])).ApprovedItemId);
    }

    [Fact]
    public async Task StoryContent_TellsOnlyTheApprovedRecapsOfWhatWasHeard()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua Càng Đỏ bắt đầu dọn biển. Cậu gọi các bạn."),
            Item(1, StorytellingAudioCatalog.Recap, "Cua kể hết cảnh hai."), Item(2, StorytellingAudioCatalog.Recap, "Cảnh ba."));

        var told = await Ask(story, "nội dung của truyện này là gì");

        Assert.Equal((StorytellingIntents.StoryContent, "Cua Càng Đỏ bắt đầu dọn biển. Cậu gọi các bạn.", false), (told.ResolvedIntent, told.ResponseText, told.IsFallback));

        // Lật qua trang 2: thêm câu mở đầu của đoạn 2, vẫn không có đoạn 3.
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = story.Session.Id, EventType = TelemetryEventType.PageViewed, EventPayload = """{"page":3}""" });
        Assert.Equal("Cua Càng Đỏ bắt đầu dọn biển. Cua kể hết cảnh hai.", (await Ask(story, "truyện này kể về gì")).ResponseText);
    }

    [Fact]
    public async Task SectionContent_IsAnswered_ForASectionTheChildHasMovedPast()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua Càng Đỏ bắt đầu dọn biển."),
            Item(1, StorytellingAudioCatalog.Recap, "Cua kể hết cảnh hai."), Item(2, StorytellingAudioCatalog.Recap, "Cảnh ba."));
        Assert.Equal("section-unfinished", (await Ask(story, "nội dung đoạn 2 là gì")).ReplyKey);

        // Bé lật sang trang 3 khi trang 2 chưa kể xong: trang 2 không còn gì để tiết lộ, trang 3 thì vẫn đang nghe dở.
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = story.Session.Id, EventType = TelemetryEventType.PageViewed, EventPayload = """{"page":3}""" });

        Assert.Equal("s1-recap", (await Ask(story, "nội dung đoạn 2 là gì")).ApprovedItemId);
        Assert.NotEqual("s2-recap", (await Ask(story, "nội dung đoạn 3 là gì")).ApprovedItemId);
        Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask(story, "nội dung đoạn 4 là gì")).ResolvedIntent);
    }

    [Theory]
    [InlineData("nội dung đoạn 1 là gì", "s0-recap")]
    [InlineData("hoạt động ở đoạn 1 là gì", "s0-qa2")]
    [InlineData("đoạn 1 có hoạt động gì", "s0-qa2")]
    [InlineData("các nhân vật làm gì ở đoạn 1", "s0-qa2")]
    [InlineData("hành động của rùa biển ở đoạn 1 là gì", "s0-qa3")]
    [InlineData("cảm xúc ở đoạn 1 là gì", "s0-qa4")]
    [InlineData("bài học ở đoạn 1 là gì", "s0-explain")]
    // Không có câu nào nói về nhân vật được hỏi: không đọc tóm tắt thay, cũng không lấy việc làm của nhân vật khác.
    [InlineData("hoạt động của cá mập ở đoạn 1 là gì", null)]
    public async Task SectionContent_AnswersTheAspectTheChildNames(string question, string? expectedItem)
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua dọn biển."), Item(0, StorytellingAudioCatalog.Explain, "Chăm chỉ thì vui."),
            Item(0, "st:qa1", "Ở bãi biển.", "Cua Càng Đỏ ở đâu?"),
            Item(0, "st:qa2", "Cua nhặt rác.", "Cua Càng Đỏ làm gì để giúp Rùa Biển?", "Hành động của Cua Càng Đỏ là gì?"),
            Item(0, "st:qa3", "Rùa tới giúp.", "Rùa Biển đã làm gì?"),
            Item(0, "st:qa4", "Cua rất vui.", "Cua Càng Đỏ cảm thấy thế nào?"),
            Item(1, "st:qa1", "Việc của cảnh sau.", "Cua Càng Đỏ làm gì?", "Cua có hành động gì?", "Cua đã làm gì?"));

        Assert.Equal(expectedItem, (await Ask(story, question)).ApprovedItemId);
    }

    /// <summary>Không có câu soạn sẵn về việc làm thì đọc câu của chính truyện nói việc đó, không đọc lại bản tóm tắt.</summary>
    [Fact]
    public async Task SectionContent_WithoutAPreparedLine_NeverPassesTheRecapOffAsTheAnswer()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Tóm tắt đoạn một."), Item(0, StorytellingAudioCatalog.Explain, "Chăm chỉ thì vui."));
        story.Segments[0].TextContent = "Nắng vàng rực rỡ. Hôm ấy Cua Càng Đỏ nhặt rác trên bãi biển. Thế là Rùa Biển vui lắm.";

        Assert.Equal("Tóm tắt đoạn một.", (await Ask(story, "nội dung đoạn 1 là gì")).ResponseText);
        Assert.Contains("Cua Càng Đỏ nhặt rác trên bãi biển.", (await Ask(story, "hoạt động ở đoạn 1 là gì")).ResponseText);
        Assert.Equal("Thế là Rùa Biển vui lắm.", (await Ask(story, "cảm xúc của nhân vật ở đoạn 1 thế nào")).ResponseText);
        Assert.Equal("Hôm ấy Cua Càng Đỏ nhặt rác trên bãi biển.", (await Ask(story, "cua càng đỏ làm gì ở đoạn 1")).ResponseText);
        var unknown = await Ask(story, "cá mập làm gì ở đoạn 1");
        Assert.True(unknown.IsFallback);
        Assert.DoesNotContain("Tóm tắt", unknown.ResponseText);
    }

    [Fact]
    public async Task SectionContent_WithSeveralParts_AnswersEachPart_AndSaysWhatIsLeftOut()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua dọn biển."),
            Item(0, "st:qa2", "Cua nhặt rác.", "Cua Càng Đỏ làm gì để giúp Rùa Biển?", "Hành động của Cua Càng Đỏ là gì?"));

        Assert.Equal("Cua dọn biển. Cua nhặt rác.", (await Ask(story, "đoạn 1 kể gì và cua càng đỏ làm gì")).ResponseText);
        Assert.Equal("Cua nhặt rác.", (await Ask(story, "ở đoạn 1 cua càng đỏ làm gì")).ResponseText);
        Assert.Equal($"Cua nhặt rác. {StorytellingFixedReplies.LeftOutText}", (await Ask(story, "cua càng đỏ làm gì ở đoạn 1 và tại sao")).ResponseText);
    }

    [Fact]
    public async Task WhoIsInASection_ListsOnlyThatSection()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua dọn biển."), Item(0, "st:char1", "Cua là…", "Cua Càng Đỏ"),
            Item(1, "st:char1", "Rùa là…", "Rùa Biển"), Item(2, "st:char1", "Cá là…", "Cá Mập"));
        story.Segments[0].TextContent = "Cua Càng Đỏ dọn bãi biển.";

        Assert.Equal("Đoạn 1 có Cua Càng Đỏ.", (await Ask(story, "đoạn 1 có những ai")).ResponseText);
        Assert.Equal("Cua dọn biển. Đoạn 1 có Cua Càng Đỏ.", (await Ask(story, "đoạn 1 kể gì và ai xuất hiện")).ResponseText);
        Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask(story, "đoạn 3 có những ai")).ResolvedIntent);
    }

    /// <summary>Có truyện viết liền tên cảnh vào câu đầu; đoạn sau có thể gọi nhân vật bằng tên ngắn hơn.</summary>
    [Fact]
    public void OwnSentences_LeaveAGluedHeadingForLast_AndKnowTheShorterName()
    {
        string[] told = ["Gặp Bạn Thỏ Trắng Nhím Nâu gặp Thỏ Trắng.", "Thỏ Trắng mặc váy hồng.", "Chú cún nhỏ chạy theo.", "Cả hai đi tới lớp cùng Nhím Nâu."];

        Assert.Equal([told[1], told[3]], StorytellingSectionAspects.OwnSentences("hoạt động là gì", told, 2));
        Assert.Equal([told[2]], StorytellingSectionAspects.OwnSentences("cún bông vàng làm gì", told, 2));
        Assert.Empty(StorytellingSectionAspects.OwnSentences("cá mập làm gì", told, 2));
        // Thỏ cười với Nhím không phải là cảm xúc của Nhím.
        Assert.Empty(StorytellingSectionAspects.OwnSentences("nhím nâu cảm thấy thế nào", ["Thỏ Trắng cười tươi rạng rỡ với Nhím Nâu."], 2));
    }

    [Fact]
    public async Task ComparingTwoSections_TellsBoth_NotOnlyOne()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Cua dọn biển."), Item(1, StorytellingAudioCatalog.Recap, "Rùa tới giúp."));
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = story.Session.Id, EventType = TelemetryEventType.TtsCompleted,
            EventPayload = """{"page":2,"segmentOrder":0,"playedFullSegment":true}""" });

        foreach (var question in new[] { "đoạn này có gì khác đoạn trước", "đoạn 2 và đoạn 1 khác nhau thế nào" })
            Assert.Equal("Đoạn 2: Rùa tới giúp. Đoạn 1: Cua dọn biển.", (await Ask(story, question)).ResponseText);
    }

    /// <summary>Nhảy từ trang 1 sang trang 4: các trang chưa mở vẫn được giữ kín, dù nằm trước trang đang xem.</summary>
    [Fact]
    public async Task SkippedPages_AreNotTold_EvenThoughALaterPageIsOpen()
    {
        var story = Seed(Item(0, StorytellingAudioCatalog.Recap, "Một."), Item(2, StorytellingAudioCatalog.Recap, "Ba."), Item(3, StorytellingAudioCatalog.Recap, "Bốn."));
        _h.Telemetry.Add(new TelemetryLog { ReadingSessionId = story.Session.Id, EventType = TelemetryEventType.PageViewed, EventPayload = """{"page":4}""" });

        foreach (var question in new[] { "nội dung đoạn 3 là gì", "hoạt động ở đoạn 3 là gì", "đoạn 3 kể gì và cua làm gì" })
            Assert.Equal(StorytellingIntents.FutureSpoiler, (await Ask(story, question)).ResolvedIntent);
        Assert.DoesNotContain("Bốn", (await Ask(story, "nội dung đoạn 4 là gì")).ResponseText);
    }

    [Fact]
    public async Task StoryInformation_ComesFromRealData_WithAVoice()
    {
        _speech.Setup(s => s.SynthesizeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([7], "audio/wav"));
        var story = Seed(Item(0, "st:char1", "Cua Càng Đỏ là…", "Cua Càng Đỏ"), Item(1, "st:char1", "Cá Mập là…", "Cá Mập"));

        var progress = await Ask(story, "còn mấy trang nữa");
        Assert.Equal("Mình đang ở trang 2, còn 2 trang nữa là hết truyện.", progress.ResponseText);
        Assert.StartsWith("data:audio/wav;base64,", progress.ResponseAudioUrl);
        Assert.Equal(StorytellingActions.PlayApprovedResponse, progress.Action);
        Assert.Equal("Đây là trang cuối rồi em nhé.", (await Ask(story, "sắp hết chưa", page: 4)).ResponseText);
        Assert.Contains(_h.Stories.Single(x => x.Id == story.Session.StoryId).Title ?? throw new InvalidOperationException("Missing story title"), (await Ask(story, "truyện này tên là gì")).ResponseText);
        // Chỉ kể nhân vật đã xuất hiện trong phần bé nghe.
        Assert.Equal("Tới giờ mình đã gặp Cua Càng Đỏ.", (await Ask(story, "trong truyện có những ai")).ResponseText);
        // Hỏi lại thì dùng lại giọng đã tạo.
        await Ask(story, "còn mấy trang nữa");
        _speech.Verify(s => s.SynthesizeAsync(progress.ResponseText!, It.IsAny<CancellationToken>()), Times.AtMostOnce());
    }

    [Fact]
    public async Task UnansweredQuestion_LogsOnlyItsKind_NeverTheWords()
    {
        var story = Seed();
        await Ask(story, "cái vỏ ốc lấp lánh nằm ở chỗ nào");
        await Ask(story, "ờ ờ", 0.2);
        await Ask(story, "có người đánh con");

        var logs = _h.Telemetry.Where(log => log.EventType == TelemetryEventType.StorytellingTurn).Select(log => log.EventPayload!).ToList();
        Assert.Contains("\"unansweredKind\":\"WHERE\"", logs[0]);
        Assert.DoesNotContain("lấp lánh", System.Text.RegularExpressions.Regex.Unescape(logs[0]));
        Assert.All(logs.Skip(1), payload => Assert.Contains("\"unansweredKind\":null", payload));
    }

    [Fact]
    public async Task SharedFallback_IsSpoken_WhenAnOlderPackageHasNoClipForIt()
    {
        _speech.Setup(s => s.SynthesizeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([7], "audio/wav"));
        var story = Seed();

        var future = await Ask(story, "nội dung đoạn 3 là gì");

        Assert.True(future.IsFallback);
        Assert.Equal(StorytellingAudioCatalog.FallbackText(StorytellingAudioCatalog.FallbackFuture), future.ResponseText);
        Assert.StartsWith("data:audio/wav;base64,", future.ResponseAudioUrl);
    }

    [Fact]
    public async Task NotHeardTwice_SuggestsWhatToSay_AndUnknownWordsPointToParents()
    {
        var story = Seed();
        Assert.Null((await Ask(story, "ờ ờ", 0.2)).ReplyKey);
        Assert.Equal("not-heard-again", (await Ask(story, "ờ ờ", 0.2)).ReplyKey);
        Assert.Null((await Ask(story, "ờ ờ", 0.2)).ReplyKey);
        Assert.Equal("word-unknown", (await Ask(story, "san hô nghĩa là gì")).ReplyKey);
        Assert.Null((await Ask(story, "ờ ờ", 0.2)).ReplyKey);
        Assert.Equal("private", (await Ask(story, "con tên là An")).ReplyKey);
    }
}
