using Moq;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class ContentStatsTabTests
{
    private static readonly DateTime From = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddDays(29);
    private readonly InMemoryUnitOfWork _store = new();
    private readonly AdminStatisticsService _sut;

    public ContentStatsTabTests()
    {
        _sut = new AdminStatisticsService(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)));
    }

    [Fact]
    public async Task SourceAi_MatchesLegacyBusinessReportCounts()
    {
        AddStory(1, StoryStatus.Approved);
        AddStory(2, StoryStatus.MediaProcessing);
        AddStory(3, StoryStatus.Ready, createdAt: To.AddHours(23));
        AddStory(4, StoryStatus.Rejected);
        AddStory(5, StoryStatus.Draft);
        AddStory(6, StoryStatus.Approved, StorySource.Manual);
        AddStory(7, StoryStatus.Rejected, createdAt: To.AddDays(1));
        AddStory(8, StoryStatus.Approved, createdAt: From.AddTicks(-1));
        var legacyService = new BusinessReportService(_store, Mock.Of<IAuditLogWriter>(),
            new RevenueStatisticsService(_store), new UserAccountStatisticsService(_store),
            accessPolicy: Mock.Of<IAccessPolicy>());
        var legacy = await legacyService.GenerateAsync(1,
            new GenerateBusinessReportRequestDto { PeriodStart = From, PeriodEnd = To });

        var result = await _sut.GetContentAsync(new ContentStatsQuery { From = From, To = To, Sources = [StorySource.Ai] });

        Assert.Equal(legacy.StoriesGenerated, result.Summary["storiesCreated"].Value);
        Assert.Equal(legacy.StoriesApproved, result.Summary["storiesApproved"].Value);
        Assert.Equal(legacy.StoriesRejected, result.Summary["storiesRejected"].Value);
    }

    [Fact]
    public async Task DefaultFilters_IncludeManualStories()
    {
        AddStory(1);
        AddStory(2);
        AddStory(3, source: StorySource.Manual);

        var result = await _sut.GetContentAsync(Query());

        Assert.Equal(3m, result.Summary["storiesCreated"].Value);
    }

    [Fact]
    public async Task StoryInTwoCategories_CountedOncePerCategoryOnceInTotal()
    {
        AddStory(1);
        AddCategory(1, "Adventure");
        AddCategory(2, "Animals");
        LinkCategory(1, 1);
        LinkCategory(1, 2);

        var result = await _sut.GetContentAsync(Query());

        Assert.Equal(1m, result.Summary["storiesCreated"].Value);
        Assert.Collection(result.ByCategory,
            row => Assert.Equal(("Adventure", 1m, (decimal?)1m), (row.Label, row.Value, row.Share)),
            row => Assert.Equal(("Animals", 1m, (decimal?)1m), (row.Label, row.Value, row.Share)));
    }

    [Fact]
    public async Task StatusGroupFilter_InReviewIncludesAllReviewStatuses()
    {
        AddStory(1, StoryStatus.OutlineReview);
        AddStory(2, StoryStatus.ContentReview);
        AddStory(3, StoryStatus.MediaReview);
        AddStory(4, StoryStatus.Ready);
        var query = Query();
        query.StoryStatuses = [StoryStatusGroup.InReview];

        var result = await _sut.GetContentAsync(query);

        Assert.Equal(3m, result.Summary["storiesCreated"].Value);
        Assert.Equal(3m, result.Summary["storiesInReview"].Value);
    }

    [Fact]
    public async Task ReadingSessions_IgnoreStatusFilterButFollowCategory()
    {
        AddStory(1, StoryStatus.Ready, createdAt: From.AddDays(-1));
        AddCategory(1, "Adventure");
        AddCategory(2, "Animals");
        LinkCategory(1, 1);
        AddReading(1);
        var query = Query();
        query.StoryStatuses = [StoryStatusGroup.Rejected];

        var result = await _sut.GetContentAsync(query);

        Assert.Equal(1m, result.Summary["readingSessionsCompleted"].Value);
        Assert.Equal(1, Assert.Single(result.TopStories).StoryId);
        Assert.Equal(1m, result.Series[0].Values["readingSessionsCompleted"]);

        query.CategoryIds = [2];
        result = await _sut.GetContentAsync(query);

        Assert.Equal(0m, result.Summary["readingSessionsCompleted"].Value);
        Assert.Empty(result.TopStories);
    }

    [Fact]
    public async Task TopStories_MaxTenOrderedByReads()
    {
        for (var id = 1; id <= 12; id++)
        {
            AddStory(id);
            for (var read = 0; read < id; read++)
            {
                AddReading(id);
            }
        }

        var result = await _sut.GetContentAsync(Query());

        Assert.Equal(10, result.TopStories.Count);
        Assert.Equal(12, result.TopStories[0].CompletedReadings);
        Assert.Equal(Enumerable.Range(3, 10).Reverse(), result.TopStories.Select(story => story.StoryId));
        Assert.Equal(string.Empty, result.TopStories[0].Title);
    }

    [Fact]
    public async Task ApprovalRate_ZeroWhenNoDecisions()
    {
        AddStory(1);

        var result = await _sut.GetContentAsync(Query());

        Assert.Equal(0m, result.Summary["approvalRate"].Value);
    }

    [Fact]
    public async Task CategoryOptions_IncludeInactive()
    {
        AddCategory(1, "Adventure");
        AddCategory(2, "Animals", isActive: false);
        var query = Query();
        query.CategoryIds = [999];

        var result = await _sut.GetContentAsync(query);

        Assert.Equal(2, result.CategoryOptions.Count);
        var inactive = Assert.Single(result.CategoryOptions, option => option.Id == 2);
        Assert.False(inactive.IsActive);
        Assert.Equal("Animals", inactive.Name);
        Assert.Equal(ContentCategoryGroup.Genre.ToString(), inactive.Type);
    }

    private static ContentStatsQuery Query() => new() { From = From, To = To };

    private void AddStory(int id, StoryStatus status = StoryStatus.Draft,
        StorySource source = StorySource.Ai, DateTime? createdAt = null) =>
        _store.Seed(new Story { Id = id, Status = status, Source = source, CreatedAt = createdAt ?? From });

    private void AddCategory(int id, string name, bool isActive = true) =>
        _store.Seed(new ContentCategory { Id = id, DisplayName = name, IsActive = isActive });

    private void LinkCategory(int storyId, int categoryId) =>
        _store.Seed(new StoryCategory { StoryId = storyId, ContentCategoryId = categoryId });

    private void AddReading(int storyId) =>
        _store.Seed(new ReadingSession
        {
            StoryId = storyId, Status = SessionStatus.Completed, StartedAt = From.AddHours(-1), CompletedAt = From
        });
}
