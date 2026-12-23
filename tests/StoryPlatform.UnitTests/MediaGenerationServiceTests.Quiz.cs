using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    private const string QuizQuestion = "Thỏ ra đâu?";

    // Truyện thư viện đã Ready, phiên bản 10 đang dùng, có một câu đố trắc nghiệm hai đáp án.
    private static QuizItem SeedQuiz(StoryReviewServiceTests.FakeUnitOfWork uow, int id = 60,
        QuizType type = QuizType.MultipleChoice, string? choices = "[\"Vườn\",\"Sông\"]", int? packageId = null,
        bool isDeleted = false)
    {
        var item = new QuizItem { Id = id, StoryVersionId = 10, Type = type, Question = QuizQuestion, CorrectAnswer = "Vườn",
            Choices = choices, ParentStoryPackageId = packageId, IsDeleted = isDeleted };
        uow.Seed(item);
        uow.Items<Story>().Single().Status = StoryStatus.Ready;
        return item;
    }

    private static MediaAsset[] QuizAudio(StoryReviewServiceTests.FakeUnitOfWork uow) =>
        uow.Items<MediaAsset>().Where(x => x.Type == MediaType.QuizAudio).OrderBy(x => x.Id).ToArray();

    private static async Task<int> DrainQuizAudioAsync(MediaGenerationService service)
    {
        var steps = 0;
        while (await service.BackfillQuizAudioAsync())
        {
            Assert.True(++steps < 60, "Quiz audio backfill did not finish.");
        }

        return steps;
    }

    [Fact]
    public void QuizAudioParts_MultipleChoice_ListsQuestionChoicesAndBothFeedbackLinesInOrder()
    {
        var item = new QuizItem { Type = QuizType.MultipleChoice, Question = " Thỏ ra đâu? ", Choices = "[\"Vườn\",\" \",\"Sông\"]" };

        var parts = QuizAudioParts.For(item);

        Assert.Equal(["question", "choice:0", "choice:1", "correct", "notMatched"], parts.Select(x => x.Key));
        Assert.Equal(["Thỏ ra đâu?", "Vườn", "Sông", ChildQuizPolicy.CorrectFeedback, ChildQuizPolicy.NotMatchedFeedback],
            parts.Select(x => x.Text));
    }

    [Fact]
    public void QuizAudioParts_TrueFalseWithoutChoices_ReadsDungAndSai()
    {
        var parts = QuizAudioParts.For(new QuizItem { Type = QuizType.TrueFalse, Question = "Thỏ chia cà rốt." });

        Assert.Equal(["question", "choice:0", "choice:1", "correct", "notMatched"], parts.Select(x => x.Key));
        Assert.Equal(["Đúng", "Sai"], parts.Where(x => x.Key.StartsWith("choice:")).Select(x => x.Text));
    }

    [Fact]
    public void QuizAudioParts_ShortAnswer_HasNoChoiceAudio()
    {
        var parts = QuizAudioParts.For(new QuizItem { Type = QuizType.ShortAnswer, Question = "Thỏ ra đâu?", Choices = "[\"x\"]" });

        Assert.Equal(["question", "correct", "notMatched"], parts.Select(x => x.Key));
    }

    [Theory]
    [InlineData(true, "Bé nhớ nơi trồng cà rốt nhé.", true)]
    [InlineData(false, "Bé nhớ nơi trồng cà rốt nhé.", false)]
    [InlineData(true, "Thỏ ra vườn.", false)]
    [InlineData(true, " ", false)]
    public void QuizAudioParts_ReadsOnlyAnApprovedHintThatDoesNotRevealTheAnswer(bool approved, string hint, bool read)
    {
        var parts = QuizAudioParts.For(new QuizItem { Type = QuizType.ShortAnswer, Question = QuizQuestion, CorrectAnswer = "Vườn",
            Hint = hint, HintApproved = approved });

        Assert.Equal(read ? ["question", "hint", "correct", "notMatched"] : ["question", "correct", "notMatched"], parts.Select(x => x.Key));
        if (read) Assert.Equal("Gợi ý: " + hint, parts[1].Text);
    }

    [Fact]
    public async Task BackfillQuizAudio_AfterTheHintIsApproved_AddsItsAudio()
    {
        var uow = Seed();
        var item = SeedQuiz(uow, type: QuizType.ShortAnswer, choices: null);
        item.Hint = "Bé nhớ nơi trồng cà rốt nhé.";
        var service = Create(uow);
        await DrainQuizAudioAsync(service);
        Assert.DoesNotContain(QuizAudio(uow), x => x.AudioPartKey == QuizAudioParts.Hint);

        foreach (var old in QuizAudio(uow)) old.CreatedAt = DateTime.UtcNow.AddHours(-2);
        item.HintApproved = true;
        item.UpdatedAt = DateTime.UtcNow.AddHours(-1);
        await DrainQuizAudioAsync(service);

        Assert.Contains(QuizAudio(uow), x => x.AudioPartKey == QuizAudioParts.Hint && x.IsCurrent);
    }

    [Fact]
    public async Task BackfillQuizAudio_CreatesEveryPartInOrder_ThenHasNothingLeft()
    {
        var uow = Seed();
        SeedQuiz(uow);
        var tts = new RecordingTtsProvider();
        var storage = new RecordingMediaStorage();
        var service = Create(uow, tts: tts, storage: storage);

        Assert.Equal(5, await DrainQuizAudioAsync(service));

        var assets = QuizAudio(uow);
        Assert.Equal(["question", "choice:0", "choice:1", "correct", "notMatched"], assets.Select(x => x.AudioPartKey));
        Assert.Equal([QuizQuestion, "Vườn", "Sông", ChildQuizPolicy.CorrectFeedback, ChildQuizPolicy.NotMatchedFeedback], tts.Inputs);
        // Mọi phần cùng một cách kể để giọng đọc không làm lộ đáp án nào khác biệt.
        Assert.Equal(Enumerable.Repeat(NarrationDirection.Base, 5), tts.Directions);
        Assert.All(assets, asset =>
        {
            Assert.Equal(60, asset.QuizItemId);
            Assert.Null(asset.ParentStoryPackageId);
            Assert.Null(asset.ListeningInteractionId);
            Assert.Equal(MediaStatus.Ready, asset.Status);
            Assert.Equal(ValidationStatus.Passed, asset.ValidationStatus);
            Assert.False(string.IsNullOrWhiteSpace(asset.Url));
        });
        Assert.Contains(storage.UploadedPaths, path => path.StartsWith("1/versions/10/quiz-60-question-asset-", StringComparison.Ordinal));
        Assert.Contains(storage.UploadedPaths, path => path.StartsWith("1/versions/10/quiz-60-choice-0-asset-", StringComparison.Ordinal));

        Assert.False(await service.BackfillQuizAudioAsync());
        Assert.Equal(5, tts.Inputs.Count);
    }

    [Fact]
    public async Task BackfillQuizAudio_StoresWordTimingsFromTheProvider()
    {
        var uow = Seed();
        SeedQuiz(uow, type: QuizType.ShortAnswer, choices: null);

        await DrainQuizAudioAsync(Create(uow, tts: new TimedTtsProvider("[{\"word\":\"Thỏ\"}]")));

        Assert.All(QuizAudio(uow), asset => Assert.Equal("[{\"word\":\"Thỏ\"}]", asset.WordTimings));
        Assert.Equal(3, QuizAudio(uow).Length);
    }

    [Fact]
    public async Task BackfillQuizAudio_SkipsParentPackagesDeletedItemsOldVersionsAndUnreadyStories()
    {
        var uow = Seed();
        SeedQuiz(uow, 60, packageId: 5);
        SeedQuiz(uow, 61, isDeleted: true);
        var tts = new RecordingTtsProvider();
        var service = Create(uow, tts: tts);

        Assert.False(await service.BackfillQuizAudioAsync());

        uow.Seed(new QuizItem { Id = 62, StoryVersionId = 11, Type = QuizType.ShortAnswer, Question = "Cũ?", CorrectAnswer = "x" });
        uow.Seed(new StoryVersion { Id = 11, StoryId = 1, VersionNo = 0, IsCurrent = false, Title = "Old", Content = "A" });
        Assert.False(await service.BackfillQuizAudioAsync());

        uow.Items<QuizItem>().Single(x => x.Id == 60).ParentStoryPackageId = null;
        uow.Items<Story>().Single().Status = StoryStatus.Approved;
        Assert.False(await service.BackfillQuizAudioAsync());
        Assert.Empty(tts.Inputs);
        Assert.Empty(QuizAudio(uow));
    }

    [Fact]
    public async Task BackfillQuizAudio_AfterTheQuestionIsEdited_ReplacesTheOldAudio()
    {
        var uow = Seed();
        var item = SeedQuiz(uow);
        var tts = new RecordingTtsProvider();
        var service = Create(uow, tts: tts);
        await DrainQuizAudioAsync(service);

        foreach (var old in QuizAudio(uow)) old.CreatedAt = DateTime.UtcNow.AddHours(-2);
        item.Question = "Thỏ đi đâu?";
        item.UpdatedAt = DateTime.UtcNow.AddHours(-1);
        Assert.Equal(5, await DrainQuizAudioAsync(service));

        var current = QuizAudio(uow).Where(x => x.IsCurrent).ToArray();
        Assert.Equal(5, current.Length);
        Assert.Equal(5, QuizAudio(uow).Count(x => !x.IsCurrent));
        Assert.Contains("Thỏ đi đâu?", tts.Inputs);
        Assert.Equal(10, tts.Inputs.Count);
    }

    [Fact]
    public async Task BackfillQuizAudio_RetriesAPartUpToTheAssetLimitThenMovesOn()
    {
        var uow = Seed();
        SeedQuiz(uow);
        var service = Create(uow, tts: new FailingTextTtsProvider(QuizQuestion));

        await DrainQuizAudioAsync(service);

        var assets = QuizAudio(uow);
        var question = assets.Single(x => x.AudioPartKey == "question");
        Assert.Equal(3, question.AttemptCount);
        Assert.Equal(MediaStatus.Failed, question.Status);
        Assert.All(assets.Where(x => x.AudioPartKey != "question"), asset => Assert.Equal(MediaStatus.Ready, asset.Status));
        Assert.Equal(5, assets.Length);
    }

    // ---------- Giọng đọc lời nhắn cho bé ----------

    private static StoryVersion SeedLesson(StoryReviewServiceTests.FakeUnitOfWork uow, string? message = " Thỏ đã chia cà rốt. ")
    {
        uow.Items<Story>().Single().Status = StoryStatus.Ready;
        var version = uow.Items<StoryVersion>().Single(x => x.Id == 10);
        version.LessonMessage = message;
        return version;
    }

    private static MediaAsset[] LessonAudio(StoryReviewServiceTests.FakeUnitOfWork uow) =>
        uow.Items<MediaAsset>().Where(x => x.Type == MediaType.LessonAudio).ToArray();

    [Fact]
    public async Task BackfillLessonAudio_ReadsTheApprovedMessageOnce_AndTheReaderFindsIt()
    {
        var uow = Seed();
        var version = SeedLesson(uow);
        var tts = new RecordingTtsProvider();
        var service = Create(uow, tts: tts);

        Assert.True(await service.BackfillLessonAudioAsync());
        Assert.False(await service.BackfillLessonAudioAsync());

        Assert.Equal(["Thỏ đã chia cà rốt."], tts.Inputs);
        Assert.Equal([NarrationDirection.Base], tts.Directions);
        var asset = Assert.Single(LessonAudio(uow));
        Assert.Equal((10, MediaStatus.Ready, ValidationStatus.Passed), (asset.StoryVersionId, asset.Status, asset.ValidationStatus));
        Assert.True(asset.AudioPartKey!.Length <= 30);
        Assert.Same(asset, await LessonAudioParts.FindAsync(uow, 10, version.LessonMessage!, default));
        // Chữ khác thì không được dùng lại giọng đọc này.
        Assert.Null(await LessonAudioParts.FindAsync(uow, 10, "Đoạn khác.", default));
    }

    [Theory]
    [InlineData(null, StoryStatus.Ready, true)]
    [InlineData("", StoryStatus.Ready, true)]
    [InlineData("Thỏ đã chia cà rốt.", StoryStatus.ContentReview, true)] // chưa được duyệt
    [InlineData("Thỏ đã chia cà rốt.", StoryStatus.Ready, false)]
    public async Task BackfillLessonAudio_SkipsStoriesWithoutAnApprovedMessage(string? message, StoryStatus status, bool isCurrent)
    {
        var uow = Seed();
        SeedLesson(uow, message).IsCurrent = isCurrent;
        uow.Items<Story>().Single().Status = status;
        var tts = new RecordingTtsProvider();

        Assert.False(await Create(uow, tts: tts).BackfillLessonAudioAsync());
        Assert.Empty(tts.Inputs);
    }

    [Fact]
    public async Task BackfillLessonAudio_StopsAfterTheAssetLimit()
    {
        var uow = Seed();
        SeedLesson(uow);
        var service = Create(uow, tts: new FailingTextTtsProvider("Thỏ đã chia cà rốt."));

        for (var attempt = 0; attempt < 3; attempt++) Assert.True(await service.BackfillLessonAudioAsync());
        Assert.False(await service.BackfillLessonAudioAsync());

        var asset = Assert.Single(LessonAudio(uow));
        Assert.Equal((3, MediaStatus.Failed), (asset.AttemptCount, asset.Status));
    }

    [Fact]
    public void BackfillLessonAudio_QueryTranslatesToPostgresSql()
    {
        using var db = new StoryPlatform.Infrastructure.Persistence.ApplicationDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=metadata_only;Username=unused;Password=unused").Options);

        var sql = Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToQueryString(
            MediaGenerationService.LessonAudioBackfillCandidates(db.Set<StoryVersion>(), db.Set<Story>(), db.Set<MediaAsset>(), 3, DateTime.UtcNow).Take(1));

        Assert.Contains("EXISTS", sql);
        Assert.Contains("LessonMessage", sql);
    }

    [Fact]
    public void BackfillQuizAudio_QueryTranslatesToPostgresSql()
    {
        using var db = new StoryPlatform.Infrastructure.Persistence.ApplicationDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=metadata_only;Username=unused;Password=unused").Options);

        var sql = Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToQueryString(
            MediaGenerationService.QuizAudioBackfillCandidates(db.Set<QuizItem>(), db.Set<StoryVersion>(), db.Set<Story>(),
                db.Set<MediaAsset>(), 3, DateTime.UtcNow).Take(1));

        Assert.Contains("EXISTS", sql);
        Assert.Contains("notMatched", sql);
    }
}
