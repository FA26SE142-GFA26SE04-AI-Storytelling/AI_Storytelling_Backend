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

    // Kho giữ lại tệp đã tải lên, để kiểm việc nghe lại không tạo giọng lần hai.
    private sealed class KeepingStorage : StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage
    {
        private readonly Dictionary<string, StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> _files = [];
        public async Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            _files[storagePath] = new(buffer.ToArray(), mimeType);
            return storagePath;
        }
        public Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> ReadAsync(string storagePath, CancellationToken cancellationToken = default) =>
            _files.TryGetValue(storagePath, out var file) ? Task.FromResult(file) : throw new HttpRequestException("404");
        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) =>
            Task.FromResult($"https://media.test/{storagePath}");
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static StoryReviewServiceTests.FakeUnitOfWork SeedDraft()
    {
        var uow = Seed();
        var version = uow.Items<StoryVersion>().Single();
        version.Title = "Thỏ và cà rốt";
        version.Content = "Thỏ ra vườn.\n\n  Thỏ gặp Gấu. \nHai bạn cùng ăn.";
        version.Lesson = "Biết chia sẻ.";
        version.LessonMessage = "Bé nhớ chia sẻ nhé.";
        return uow;
    }

    [Fact]
    public async Task DraftNarration_ReadsTheCurrentDraftWithTheStoryVoice_AndTheLessonWithTheLessonVoice()
    {
        var tts = new RecordingTtsProvider();
        var uow = SeedDraft();
        var service = Create(uow, tts: tts, storage: new KeepingStorage());

        for (var i = 0; i < 5; i++)
            Assert.StartsWith("https://media.test/1/draft-narration/", (await service.GetDraftNarrationAsync(1, 1, new(10, i))).AudioUrl);

        Assert.Equal(["Thỏ và cà rốt", "Thỏ ra vườn.", "Thỏ gặp Gấu.", "Hai bạn cùng ăn.", "Bé nhớ chia sẻ nhé."], tts.Inputs);
        Assert.Equal(["Bé nhớ chia sẻ nhé."], tts.DirectedInputs);
        Assert.Empty(uow.Items<MediaAsset>());
    }

    [Fact]
    public async Task DraftNarration_ListeningAgainReusesTheAudio_AndEditedTextIsReadAgain()
    {
        var tts = new RecordingTtsProvider();
        var uow = SeedDraft();
        var service = Create(uow, tts: tts, storage: new KeepingStorage());

        var first = await service.GetDraftNarrationAsync(1, 1, new(10, 1));
        var again = await service.GetDraftNarrationAsync(1, 1, new(10, 1));
        uow.Items<StoryVersion>().Single().Content = "Thỏ ra đồng.";
        var edited = await service.GetDraftNarrationAsync(1, 1, new(10, 1));

        Assert.Equal(first, again);
        Assert.NotEqual(first.AudioUrl, edited.AudioUrl);
        Assert.Equal(["Thỏ ra vườn.", "Thỏ ra đồng."], tts.Inputs);
    }

    // Giọng trả WAV, có hoặc không kèm mốc từng chữ.
    private sealed class DraftTts(string? timings) : StoryPlatform.Application.Features.MediaGeneration.Interfaces.ITtsProvider
    {
        public int Calls;
        public string ConfigurationFingerprint => "draft-timing-voice";
        public Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia([1, 2, 3], "audio/wav",
                timings is null ? null : new Dictionary<string, string> { ["wordTimingsJson"] = timings }));
        }
    }

    [Fact]
    public async Task DraftNarration_ReturnsTheWordTimings_FirstTimeAndWhenListeningAgain()
    {
        const string timings = "[{\"word\":\"Sóc\",\"start\":0,\"end\":0.4}]";
        var uow = SeedDraft();
        uow.Items<StoryVersion>().Single().Content = "Sóc nhặt hạt dẻ.";
        var tts = new DraftTts(timings);
        var aligner = new FakeWordAligner("Sóc", "nhặt", "hạt", "dẻ");
        var service = Create(uow, tts: tts, storage: new KeepingStorage(), aligner: aligner);

        Assert.Equal(timings, (await service.GetDraftNarrationAsync(1, 1, new(10, 1))).WordTimings);
        Assert.Equal(timings, (await service.GetDraftNarrationAsync(1, 1, new(10, 1))).WordTimings);
        Assert.Equal((1, 0), (tts.Calls, aligner.Calls));
    }

    [Fact]
    public async Task DraftNarration_SavedAudioWithoutTimings_IsAlignedOnce_WithoutReadingAgain()
    {
        var uow = SeedDraft();
        uow.Items<StoryVersion>().Single().Content = "Nhím con qua cầu.";
        var tts = new DraftTts(null);
        var aligner = new FakeWordAligner("Nhím", "con", "qua", "cầu");
        var service = Create(uow, tts: tts, storage: new KeepingStorage(), aligner: aligner);

        Assert.Null((await service.GetDraftNarrationAsync(1, 1, new(10, 1))).WordTimings);
        var again = await service.GetDraftNarrationAsync(1, 1, new(10, 1));
        Assert.Contains("\"start\":1.5", again.WordTimings);
        Assert.Equal(again, await service.GetDraftNarrationAsync(1, 1, new(10, 1)));
        Assert.Equal((1, 1), (tts.Calls, aligner.Calls));
    }

    [Fact]
    public async Task DraftNarration_AlignmentFailure_StillReturnsTheAudio()
    {
        var uow = SeedDraft();
        uow.Items<StoryVersion>().Single().Content = "Rùa đi chậm rãi.";
        var service = Create(uow, tts: new DraftTts(null), storage: new KeepingStorage(),
            aligner: new ScriptedWordAligner(() => throw new HttpRequestException("503")));

        await service.GetDraftNarrationAsync(1, 1, new(10, 1));
        var again = await service.GetDraftNarrationAsync(1, 1, new(10, 1));

        Assert.StartsWith("https://media.test/1/draft-narration/", again.AudioUrl);
        Assert.Null(again.WordTimings);
    }

    [Fact]
    public async Task DraftNarration_RejectsAStaleVersion_AMissingPart_AndSomeoneElse_WithoutCallingTts()
    {
        var tts = new RecordingTtsProvider();
        var uow = SeedDraft();
        uow.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var service = Create(uow, tts: tts, storage: new KeepingStorage());

        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => service.GetDraftNarrationAsync(1, 1, new(9, 1)));
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.BadRequestException>(() => service.GetDraftNarrationAsync(1, 1, new(10, 5)));
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ForbiddenException>(() => service.GetDraftNarrationAsync(2, 1, new(10, 1)));
        Assert.Empty(tts.Inputs);
    }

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

        Assert.Equal(["Bài học từ truyện. Thỏ đã chia cà rốt."], tts.Inputs);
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
        var service = Create(uow, tts: new FailingTextTtsProvider("Bài học từ truyện. Thỏ đã chia cà rốt."));

        for (var attempt = 0; attempt < 3; attempt++) Assert.True(await service.BackfillLessonAudioAsync());
        Assert.False(await service.BackfillLessonAudioAsync());

        var asset = Assert.Single(LessonAudio(uow));
        Assert.Equal((3, MediaStatus.Failed), (asset.AttemptCount, asset.Status));
    }

    [Fact]
    public async Task BackfillLessonAudio_KeepsOnlyTheTimingsOfTheWordsOnScreen()
    {
        var uow = Seed();
        SeedLesson(uow);
        string[] words = ["Bài", "học", "từ", "truyện", "Thỏ", "đã", "chia", "cà", "rốt"];
        var json = System.Text.Json.JsonSerializer.Serialize(words.Select((word, i) => new { word, start = i, end = i + 1 }));

        Assert.True(await Create(uow, tts: new TimedTtsProvider(json)).BackfillLessonAudioAsync());

        using var saved = System.Text.Json.JsonDocument.Parse(Assert.Single(LessonAudio(uow)).WordTimings!);
        Assert.Equal(words[4..], saved.RootElement.EnumerateArray().Select(x => x.GetProperty("word").GetString()));
        Assert.Equal(4, saved.RootElement[0].GetProperty("start").GetInt32());
        // Thiếu mốc thì không đoán, tránh tô nhầm chữ.
        Assert.Null(LessonAudioParts.TimingsWithoutIntro("""[{"word":"Thỏ","start":1}]""", "Thỏ đã chia cà rốt."));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackfillLessonAudio_ReplacesARecordingWithoutTheIntro_OnlyWhenTheNewOneIsReady(bool newRecordingFails)
    {
        var uow = Seed();
        var version = SeedLesson(uow);
        var old = new MediaAsset
        {
            Id = 7001, StoryVersionId = 10, Type = MediaType.LessonAudio, IsCurrent = true, AttemptCount = 1,
            AudioPartKey = "lesson:" + LessonAudioParts.KeyFor(version.LessonMessage!)[LessonAudioParts.KeyPrefix.Length..],
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, Url = "1/old.mp3"
        };
        uow.Seed(old);
        Assert.Same(old, await LessonAudioParts.FindAsync(uow, 10, version.LessonMessage!, default));

        Assert.True(await Create(uow, tts: newRecordingFails
            ? new FailingTextTtsProvider("Bài học từ truyện. Thỏ đã chia cà rốt.") : new RecordingTtsProvider()).BackfillLessonAudioAsync());

        var found = await LessonAudioParts.FindAsync(uow, 10, version.LessonMessage!, default);
        Assert.Equal(newRecordingFails, ReferenceEquals(old, found));
        Assert.Equal(newRecordingFails, old.IsCurrent);
        Assert.False(old.IsDeleted);
        Assert.Equal("1/old.mp3", old.Url);
        Assert.NotNull(found);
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
        Assert.Contains("lesson-intro:", sql);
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
