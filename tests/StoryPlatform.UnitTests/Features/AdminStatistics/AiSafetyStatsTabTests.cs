using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class AiSafetyStatsTabTests
{
    private static readonly DateTime Day = new(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc);
    private readonly InMemoryUnitOfWork _store = new();

    [Fact]
    public async Task ApprovalRate()
    {
        var empty = await GetStats();
        Assert.Equal(0m, empty.Summary["approvalRate"].Value);
        Assert.Null(empty.PreviousSeries);

        StoryStatus[] statuses = [StoryStatus.Approved, StoryStatus.MediaProcessing, StoryStatus.Ready,
            StoryStatus.Approved, StoryStatus.MediaProcessing, StoryStatus.Ready, StoryStatus.Rejected,
            StoryStatus.Rejected, StoryStatus.ContentReview];
        for (var index = 0; index < statuses.Length; index++)
        {
            AddStory(index + 1, statuses[index]);
        }
        AddStory(10, StoryStatus.Ready, source: StorySource.Manual);
        AddStory(11, StoryStatus.Rejected).CreatedAt = Day.AddDays(-1);

        var result = await GetStats(compare: true);
        string[] keys = ["aiStoriesCreated", "approvalRate", "avgReviewHours", "contentReports",
            "guardrailBlocked", "humanApproved"];
        var current = Assert.Single(result.Series);
        var previous = Assert.Single(result.PreviousSeries!);
        Assert.Equal(keys, result.Summary.Keys.OrderBy(key => key));
        Assert.Equal(keys, current.Values.Keys.OrderBy(key => key));
        Assert.Equal(keys, previous.Values.Keys.OrderBy(key => key));
        Assert.Equal(9m, result.Summary["aiStoriesCreated"].Value);
        Assert.Equal(6m, result.Summary["humanApproved"].Value);
        Assert.Equal(75m, result.Summary["approvalRate"].Value);
        Assert.Equal(75m, current.Values["approvalRate"]);
        Assert.Equal(1m, previous.Values["aiStoriesCreated"]);
        Assert.Equal(0m, previous.Values["approvalRate"]);
    }

    [Fact]
    public async Task GuardrailBlocked_CountsEverySource_PipelineOnlyAi()
    {
        AddRequest(AddStory(1), "Block");
        AddRequest(AddStory(2, source: StorySource.Manual), "Block");
        AddRequest(AddStory(3), "Inconclusive");
        AddRequest(AddStory(4), "Error");

        var result = await GetStats();

        Assert.Equal(2m, result.Summary["guardrailBlocked"].Value);
        Assert.Equal(3m, result.Pipeline[0].Value);
    }

    [Fact]
    public async Task GuardrailBlocked_MissingStory_CountsOnlyWithoutScopeFilter()
    {
        _store.Seed(new StoryGenerationRequest { StoryId = 99, CreatedAt = Day, GuardrailDecision = "Block" });

        Assert.Equal(1m, (await GetStats()).Summary["guardrailBlocked"].Value);
        Assert.Equal(0m, (await GetStats(scopes: [StoryScope.Parent])).Summary["guardrailBlocked"].Value);
    }

    [Fact]
    public async Task AvgReviewHours_SkipsInvalidRows()
    {
        Assert.Equal(0m, (await GetStats()).Summary["avgReviewHours"].Value);
        AddReview(4);
        AddReview(10, ModerationItemType.GrayZoneStory);
        AddReview(-2);
        AddReview(20, ModerationItemType.ContentReport);
        AddReview(12).DecidedAt = Day.AddDays(1);

        var result = await GetStats();

        Assert.Equal(7m, result.Summary["avgReviewHours"].Value);
        Assert.Equal(7m, Assert.Single(result.Series).Values["avgReviewHours"]);
    }

    [Fact]
    public async Task SampleSizes_CountDecidedStoriesAndTimedReviews()
    {
        var empty = await GetStats();
        Assert.Equal((0m, 0m), (empty.SampleSizes["approvalRate"].Value, empty.SampleSizes["avgReviewHours"].Value));

        AddStory(1, StoryStatus.Ready);
        AddStory(2, StoryStatus.Rejected);
        AddStory(3, StoryStatus.ContentReview);
        AddStory(4, StoryStatus.Rejected).CreatedAt = Day.AddDays(-1);
        AddReview(4);
        AddReview(-2);
        AddReview(20, ModerationItemType.ContentReport);

        var result = await GetStats(compare: true);

        Assert.Equal((2m, 1m), (result.SampleSizes["approvalRate"].Value, result.SampleSizes["approvalRate"].Previous));
        Assert.Equal((1m, 0m), (result.SampleSizes["avgReviewHours"].Value, result.SampleSizes["avgReviewHours"].Previous));
    }

    [Fact]
    public async Task Pipeline_FiveSteps_CurrentStatus()
    {
        AddRequest(AddStory(1, StoryStatus.Ready), "Allow");
        AddRequest(AddStory(2, StoryStatus.Ready), "Block");
        AddRequest(AddStory(3, StoryStatus.Rejected), "Allow");
        AddRequest(AddStory(4, StoryStatus.OutlineReview), "Allow");

        var result = await GetStats();

        Assert.Equal(new[]
        {
            ("requested", "Yêu cầu tạo truyện", 4m),
            ("guardrailPassed", "Qua kiểm tra an toàn tự động", 3m),
            ("reachedHumanReview", "Đến bước người duyệt", 2m),
            ("humanApproved", "Được người duyệt", 1m),
            ("ready", "Sẵn sàng cho bé", 1m)
        }, result.Pipeline.Select(step => (step.Key, step.Label, step.Value)));
    }

    [Fact]
    public async Task ByReportReason_AlwaysSixRows()
    {
        AddReport(AddStory(1));

        var result = await GetStats();

        Assert.Equal(6, result.ByReportReason.Count);
        Assert.Equal(Enum.GetNames<ContentReportReason>(), result.ByReportReason.Select(row => row.Key));
        Assert.All(result.ByReportReason, row => Assert.Equal(row.Key, row.Label));
        Assert.Equal(1m, result.ByReportReason.Sum(row => row.Value));
    }

    [Fact]
    public async Task ByReviewOutcome_OnlyNonZero()
    {
        AddReview(4).Status = ModerationItemStatus.Approved;
        AddReview(4, ModerationItemType.ContentReport).Status = ModerationItemStatus.Rejected;
        AddReview(4).DecidedAt = null;

        var result = await GetStats();

        Assert.Equal(new[] { ("Approved", "Approved", 1m), ("Rejected", "Rejected", 1m) },
            result.ByReviewOutcome.Select(row => (row.Key, row.Label, row.Value)));
    }

    [Fact]
    public async Task ByAgeBand_EmptyStringToUnknown()
    {
        AddStory(1).AgeBand = "";
        AddStory(2).AgeBand = null!;
        AddStory(3).AgeBand = "9-10";

        var result = await GetStats();

        Assert.Equal(new[] { ("9-10", "9-10", 1m), ("unknown", "unknown", 2m) },
            result.ByAgeBand.Select(row => (row.Key, row.Label, row.Value)));
    }

    [Fact]
    public async Task ScopesFilter_AppliesToStoriesRequestsAndReviews()
    {
        var parent = AddStory(1);
        var creator = AddStory(2, StoryStatus.Ready, scope: StoryScope.Creator);
        var manual = AddStory(3, source: StorySource.Manual);
        AddRequest(parent, "Block");
        AddRequest(creator, "Block");
        AddRequest(manual, "Block");
        AddReview(4, story: manual);
        AddReview(20, story: creator).Status = ModerationItemStatus.Rejected;
        AddReview(10);
        AddReport(parent);
        AddReport(creator);
        AddReport(manual);

        var result = await GetStats(scopes: [StoryScope.Parent]);

        Assert.Equal(1m, result.Summary["aiStoriesCreated"].Value);
        Assert.Equal(2m, result.Summary["guardrailBlocked"].Value);
        Assert.Equal(1m, result.Pipeline[0].Value);
        Assert.Equal(7m, result.Summary["avgReviewHours"].Value);
        Assert.Equal(2m, Assert.Single(result.ByReviewOutcome).Value);
        Assert.Equal(2m, result.Summary["contentReports"].Value);
    }

    private Task<AiSafetyStatsTabDto> GetStats(bool compare = false, List<StoryScope>? scopes = null) =>
        new AdminStatisticsService(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)))
            .GetAiSafetyAsync(new AiSafetyStatsQuery { From = Day, To = Day, Compare = compare, Scopes = scopes ?? [] });

    private Story AddStory(int id, StoryStatus status = StoryStatus.Draft, StorySource source = StorySource.Ai,
        StoryScope scope = StoryScope.Parent) =>
        _store.Seed(new Story { Id = id, CreatedAt = Day, Status = status, Source = source, Scope = scope });

    private void AddRequest(Story story, string decision) =>
        _store.Seed(new StoryGenerationRequest
        {
            StoryId = story.Id, Story = story, CreatedAt = Day, GuardrailDecision = decision
        });

    private ModerationItem AddReview(int hours, ModerationItemType type = ModerationItemType.PublicStoryReview,
        Story? story = null) =>
        _store.Seed(new ModerationItem
        {
            ItemType = type, CreatedAt = Day.AddHours(-hours), DecidedAt = Day, StoryId = story?.Id, Story = story
        });

    private void AddReport(Story story) =>
        _store.Seed(new ContentReport
        {
            StoryId = story.Id, Story = story, CreatedAt = Day, Reason = Enum.GetValues<ContentReportReason>()[0]
        });
}
