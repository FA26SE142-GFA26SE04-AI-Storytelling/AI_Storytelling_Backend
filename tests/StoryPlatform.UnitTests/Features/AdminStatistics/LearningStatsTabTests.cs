using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class LearningStatsTabTests
{
    private static readonly DateTime Day = new(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc);
    private readonly InMemoryUnitOfWork _store = new();

    [Fact]
    public async Task CompletedReadingsAndActiveChildren_EqualOverview()
    {
        var session = Read(story: new Story { Id = 2, IsDeleted = true });
        session.StartedAt = Day.AddDays(-1);
        Read(session.ChildProfile).Status = SessionStatus.Started;
        Read(new ChildProfile { Id = 2, Status = ChildProfileStatus.Deleted });
        var service = Service();
        var query = Query(compare: true);
        var overview = await service.GetOverviewAsync(query);
        var learning = await service.GetLearningAsync(query);

        string[] keys = ["activeChildren", "avgMinutesPerChild", "completedReadings", "quizAccuracy", "quizAnswers", "wordsCollected"];
        Assert.Equal(keys, learning.Summary.Keys.Order());
        Assert.Equal(keys, Assert.Single(learning.Series).Values.Keys.Order());
        Assert.Equal(keys, Assert.Single(learning.PreviousSeries!).Values.Keys.Order());
        Assert.Empty(learning.TopStories);
        foreach (var key in new[] { "completedReadings", "activeChildren" })
        {
            Assert.Equal(1m, learning.Summary[key].Value);
            Assert.Equal(overview.Summary[key].Value, learning.Summary[key].Value);
            Assert.Equal(overview.Summary[key].Previous, learning.Summary[key].Previous);
            Assert.Equal(overview.Series[0].Values[key], learning.Series[0].Values[key]);
            Assert.Equal(overview.PreviousSeries![0].Values[key], learning.PreviousSeries![0].Values[key]);
        }
    }

    [Fact]
    public async Task AvgMinutesPerChild()
    {
        Assert.Equal(0m, (await Service().GetLearningAsync(Query())).Summary["avgMinutesPerChild"].Value);
        var first = Read();
        first.TimeSpentSeconds = 900;
        Read(new ChildProfile { Id = 2 }).TimeSpentSeconds = 600;
        var result = await Service().GetLearningAsync(Query());

        Assert.Equal(12.5m, result.Summary["avgMinutesPerChild"].Value);
        Assert.Equal(12.5m, Assert.Single(result.Series).Values["avgMinutesPerChild"]);
        Assert.Null(result.PreviousSeries);
    }

    [Fact]
    public async Task QuizAccuracy_IgnoresUngraded()
    {
        var session = Read();
        session.StartedAt = Day.AddDays(-2);
        session.CompletedAt = session.StartedAt;
        Answer(session, true, true, true, false, null, null);
        var result = await Service().GetLearningAsync(Query());

        Assert.Equal(75m, result.Summary["quizAccuracy"].Value);
        Assert.Equal(75m, Assert.Single(result.Series).Values["quizAccuracy"]);
        Assert.Equal(4m, Assert.Single(result.Series).Values["quizAnswers"]);
    }

    [Theory]
    [InlineData(49, 100, "0-49")]
    [InlineData(499, 1000, "0-49")] // Floor 49.9% to 49 before selecting the band.
    [InlineData(50, 100, "50-69")]
    [InlineData(69, 100, "50-69")]
    [InlineData(70, 100, "70-89")]
    [InlineData(89, 100, "70-89")]
    [InlineData(90, 100, "90-100")]
    public async Task QuizScoreBands_Boundaries(int correct, int graded, string expectedBand)
    {
        Answer(Read(), Enumerable.Range(0, graded).Select(index => (bool?)(index < correct)).ToArray());
        Answer(Read(), null, null);
        var result = await Service().GetLearningAsync(Query());

        Assert.Equal(new[] { "0-49", "50-69", "70-89", "90-100" }, result.QuizScoreBands.Select(row => row.Key));
        Assert.All(result.QuizScoreBands, row =>
        {
            Assert.Equal(row.Key, row.Label);
            Assert.Equal(row.Key == expectedBand ? 1m : 0m, row.Value);
        });
    }

    [Fact]
    public async Task ByFeeling_IncludesNone()
    {
        Read().Feeling = StoryFeeling.VeryLike;
        Read();
        var result = await Service().GetLearningAsync(Query());

        Assert.Equal(new[] { ("VeryLike", 1m), ("Like", 0m), ("Neutral", 0m), ("Dislike", 0m), ("None", 1m) },
            result.ByFeeling.Select(row => (row.Key, row.Value)));
        Assert.All(result.ByFeeling, row => Assert.Equal(row.Key, row.Label));
    }

    [Fact]
    public async Task Filters_AgeBandsAndStorySources()
    {
        var young = new ChildProfile { Id = 1, AgeBand = AgeBand.Age_6_8 };
        var older = new ChildProfile { Id = 2, AgeBand = AgeBand.Age_9_10 };
        var ai = new Story { Id = 31, Source = StorySource.Ai };
        var manual = new Story { Id = 32, Source = StorySource.Manual };
        var included = Read(young, ai);
        included.TimeSpentSeconds = 600;
        Answer(included, true);
        Answer(Read(older, ai), false);
        Answer(Read(young, manual), false);
        Collect(young, ai);
        Collect(older, ai);
        Collect(young, manual);
        Collect(young, ai).RemovedAt = Day;
        var query = Query();
        query.AgeBands.Add(AgeBand.Age_6_8);
        query.StorySources.Add(StorySource.Ai);
        var result = await Service().GetLearningAsync(query);

        Assert.Equal(new[] { 1m, 10m, 1m, 100m, 1m, 1m },
            result.Summary.OrderBy(metric => metric.Key).Select(metric => metric.Value.Value));
        Assert.All(result.Summary, metric => Assert.Equal(metric.Value.Value, result.Series[0].Values[metric.Key]));
        var age = Assert.Single(result.ByAgeBand);
        Assert.Equal(("Age_6_8", "6-8", 1m), (age.Key, age.Label, age.Value));
        Assert.Equal(1m, result.ByFeeling.Single(row => row.Key == "None").Value);
        Assert.Equal(1m, result.QuizScoreBands.Single(row => row.Key == "90-100").Value);
        Assert.Equal(1m, result.QuizScoreBands.Sum(row => row.Value));
        Assert.Equal(ai.Id, Assert.Single(result.TopStories).StoryId);
    }

    [Fact]
    public async Task TopStories_TieBreakByStoryIdAsc_Max10()
    {
        var child = new ChildProfile { Id = 1 };
        for (var id = 12; id >= 1; id--)
        {
            Read(child, new Story { Id = id });
        }

        Read(child, new Story { Id = 12 });
        var result = await Service().GetLearningAsync(Query());

        Assert.Equal(new[] { 12 }.Concat(Enumerable.Range(1, 9)), result.TopStories.Select(story => story.StoryId));
        Assert.Equal(2, result.TopStories[0].CompletedReadings);
    }

    [Theory]
    [InlineData(StoryScope.Creator, UserRole.ContentCreator, "Lan Anh", "lananh", "Lan Anh")]
    [InlineData(StoryScope.Creator, UserRole.ContentCreator, "  ", "lananh", "lananh")]
    [InlineData(StoryScope.Creator, UserRole.User, "Tên Thật", "phuhuynh1", "Phụ huynh")]
    [InlineData(StoryScope.Parent, UserRole.User, "Tên Thật", "phuhuynh1", null)]
    public async Task TopStories_AuthorName(
        StoryScope scope, UserRole role, string fullName, string username, string? expected)
    {
        var author = _store.Seed(new UserAccount { Id = 9, Role = role, FullName = fullName, Username = username });
        Read(story: new Story { Id = 1, Scope = scope, AuthorUserId = author.Id });

        var result = await Service().GetLearningAsync(Query());

        Assert.Equal(expected, Assert.Single(result.TopStories).AuthorName);
    }

    [Fact]
    public async Task TopStories_MissingAuthor_ReturnsNull()
    {
        Read(story: new Story { Id = 1, Scope = StoryScope.Creator, AuthorUserId = 99 });

        var result = await Service().GetLearningAsync(Query());

        Assert.Null(Assert.Single(result.TopStories).AuthorName);
    }

    private ReadingSession Read(ChildProfile? child = null, Story? story = null)
    {
        child ??= new ChildProfile { Id = 1, AgeBand = AgeBand.Age_6_8 };
        story ??= new Story { Id = 1 };
        if (!_store.Items<Story>().Any(existing => existing.Id == story.Id))
        {
            _store.Seed(story);
        }

        return _store.Seed(new ReadingSession
        {
            ChildProfile = child, ChildProfileId = child.Id, Story = story, StoryId = story.Id,
            StartedAt = Day, CompletedAt = Day, Status = SessionStatus.Completed
        });
    }

    private void Answer(ReadingSession session, params bool?[] answers)
    {
        foreach (var answer in answers)
        {
            _store.Seed(new QuizAttempt
            {
                ReadingSession = session, ReadingSessionId = session.Id, AnsweredAt = Day, IsCorrect = answer
            });
        }
    }

    private VocabularyNotebookEntry Collect(ChildProfile child, Story story)
    {
        var version = _store.Seed(new StoryVersion { Story = story, StoryId = story.Id });
        var vocabulary = _store.Seed(new StoryVocabulary { StoryVersion = version, StoryVersionId = version.Id });
        return _store.Seed(new VocabularyNotebookEntry
        {
            ChildProfile = child, ChildProfileId = child.Id, StoryVocabulary = vocabulary,
            StoryVocabularyId = vocabulary.Id, CollectedAt = Day
        });
    }

    private static LearningStatsQuery Query(bool compare = false) => new() { From = Day, To = Day, Compare = compare };

    private AdminStatisticsService Service() =>
        new(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)));
}
