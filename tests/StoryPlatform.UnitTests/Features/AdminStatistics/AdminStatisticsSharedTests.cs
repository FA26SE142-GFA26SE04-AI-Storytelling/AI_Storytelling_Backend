using StoryPlatform.Application.Features.AdminStatistics;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class AdminStatisticsSharedTests
{
    [Fact]
    public void Build_CompareFalse_PreviousSeriesIsNull()
    {
        var window = StatBuckets.Resolve(Utc(12, 1), Utc(12, 1));
        var result = StatSeries.Build(window, null, StatGroupBy.Day, _ => new() { ["count"] = 0m });

        Assert.Null(result.PreviousSeries);
        Assert.Equal(0m, Assert.Single(result.Series).Values["count"]);
    }

    [Fact]
    public void Build_Week_MidWeekStart_PreviousSeriesHasOwnBuckets()
    {
        var window = StatBuckets.Resolve(Utc(11, 26), Utc(12, 9));
        var previous = StatBuckets.Previous(window);
        DateTime[] events = [Utc(11, 12), Utc(11, 15), Utc(11, 25), Utc(11, 26), Utc(12, 9)];
        Dictionary<string, decimal> Values(StatWindow bucket) => new()
        {
            ["count"] = events.Count(bucket.Contains),
            ["days"] = bucket.Days
        };

        var result = StatSeries.Build(window, previous, StatGroupBy.Week, Values);

        Assert.Equal(new[] { (Utc(11, 26), Utc(11, 29)), (Utc(11, 30), Utc(12, 6)), (Utc(12, 7), Utc(12, 9)) },
            result.Series.Select(point => (point.BucketStart, point.BucketEnd)));
        var previousSeries = Assert.IsType<List<StatSeriesPointDto>>(result.PreviousSeries);
        Assert.Equal(new[] { (Utc(11, 12), Utc(11, 15)), (Utc(11, 16), Utc(11, 22)), (Utc(11, 23), Utc(11, 25)) },
            previousSeries.Select(point => (point.BucketStart, point.BucketEnd)));
        Assert.All(result.Series.Concat(previousSeries),
            point => Assert.Equal(new[] { "count", "days" }, point.Values.Keys.OrderBy(key => key)));
        Assert.Equal(new[] { 2m, 0m, 1m }, previousSeries.Select(point => point.Values["count"]));
        var summary = StatBuckets.Metric(Values(window)["count"], Values(previous)["count"]);
        Assert.Equal(summary.Previous, previousSeries.Sum(point => point.Values["count"]));
    }

    [Fact]
    public void CountCompletedReadings_UsesCompletedAt_NotStartedAt()
    {
        var from = Utc(12, 1);
        var window = StatBuckets.Resolve(from, from);
        ReadingSession[] sessions =
        [
            new() { StartedAt = from.AddMinutes(-10), CompletedAt = from.AddMinutes(10), Status = SessionStatus.Completed },
            new() { StartedAt = from, CompletedAt = window.ToExclusive, Status = SessionStatus.Completed },
            new() { StartedAt = from, CompletedAt = from, Status = SessionStatus.Abandoned }
        ];

        Assert.Equal(1, StatSeries.CountCompletedReadings(sessions, window));
    }

    [Fact]
    public void CountActiveChildren_DistinctChildrenAnyStatus()
    {
        var from = Utc(12, 1);
        var window = StatBuckets.Resolve(from, from);
        ReadingSession[] sessions =
        [
            new() { ChildProfileId = 1, StartedAt = from, Status = SessionStatus.Completed },
            new() { ChildProfileId = 1, StartedAt = from, Status = SessionStatus.Abandoned },
            new() { ChildProfileId = 2, StartedAt = from, Status = SessionStatus.Started },
            new() { ChildProfileId = 3, StartedAt = window.ToExclusive, Status = SessionStatus.Started }
        ];

        Assert.Equal(2, StatSeries.CountActiveChildren(sessions, window));
    }

    [Fact]
    public void CountNewParents_FiltersRoleAndPeriod()
    {
        var from = Utc(12, 1);
        var window = StatBuckets.Resolve(from, from);
        UserAccount[] users =
        [
            new() { Role = UserRole.User, CreatedAt = from },
            new() { Role = UserRole.User, CreatedAt = window.ToExclusive },
            new() { Role = UserRole.ContentCreator, CreatedAt = from }
        ];

        Assert.Equal(1, StatSeries.CountNewParents(users, window));
    }

    [Fact]
    public void Rate_ZeroDenominator_ReturnsZero() => Assert.Equal(0m, StatSeries.Rate(1, 0));

    [Fact]
    public void Rate_RoundsAwayFromZero()
    {
        Assert.Equal(12.5m, StatSeries.Rate(1, 8));
        Assert.Equal(33.3m, StatSeries.Rate(1, 3));
        Assert.Equal(6.3m, StatSeries.Rate(1, 16));
    }

    [Fact]
    public async Task ActiveParents_UnchangedAfterExtraction()
    {
        var from = Utc(12, 1);
        var store = new InMemoryUnitOfWork();
        for (var id = 1; id <= 6; id++)
        {
            store.Seed(new UserAccount
            {
                Id = id, Role = UserRole.User, CreatedAt = from.AddDays(-10),
                LastLoginAt = id switch { 2 => from, 5 => from.AddDays(3), _ => null }
            });
        }

        store.Seed(new RefreshToken { UserAccountId = 1, IssuedAt = from });
        store.Seed(new RefreshToken { UserAccountId = 1, IssuedAt = from.AddDays(1) });
        store.Seed(new RefreshToken { UserAccountId = 4, IssuedAt = from.AddDays(-1) });
        store.Seed(new RefreshToken { UserAccountId = 5, IssuedAt = from.AddDays(-4) });
        var activeChild = store.Seed(new ChildProfile
        {
            Id = 10, OwnerUserId = 3, CreatedAt = from, Status = ChildProfileStatus.Active
        });
        var deletedChild = store.Seed(new ChildProfile
        {
            Id = 11, OwnerUserId = 6, CreatedAt = from, Status = ChildProfileStatus.Deleted
        });
        store.Seed(new ReadingSession
        {
            ChildProfileId = activeChild.Id, ChildProfile = activeChild, StartedAt = from.AddDays(1)
        });
        store.Seed(new ReadingSession
        {
            ChildProfileId = activeChild.Id, ChildProfile = activeChild, StartedAt = from.AddDays(3)
        });
        store.Seed(new ReadingSession
        {
            ChildProfileId = deletedChild.Id, ChildProfile = deletedChild, StartedAt = from.AddDays(2)
        });

        var service = new AdminStatisticsService(store,
            new CreatorStatisticsService(store, new RevenueStatisticsService(store)));
        var result = await service.GetOverviewAsync(new AdminStatisticsQueryDto
        {
            From = from, To = from.AddDays(2), GroupBy = StatGroupBy.Day,
            Compare = true
        });

        // Current: token (1), login (2), child session (3). Previous: token (4).
        Assert.Equal(3m, result.Summary["activeParents"].Value);
        Assert.Equal(1m, result.Summary["activeParents"].Previous);
        Assert.Equal(new[] { 2m, 2m, 0m }, result.Series.Select(point => point.Values["activeParents"]));
    }

    private static DateTime Utc(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);

    // ---------- Thiếu ngày bắt đầu / kết thúc ----------

    public static TheoryData<string, bool, bool> MissingDateCases()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var tab in new[] { "overview", "revenue", "creators", "learning", "aiSafety", "aiCost", "aiErrors" })
        {
            data.Add(tab, true, false);
            data.Add(tab, false, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(MissingDateCases))]
    public async Task EveryTab_WithoutFromOrTo_IsBadRequest(string tab, bool hasFrom, bool hasTo)
    {
        var store = new InMemoryUnitOfWork();
        var sut = new AdminStatisticsService(store, new CreatorStatisticsService(store, new RevenueStatisticsService(store)));
        var from = hasFrom ? Utc(12, 1) : default;
        var to = hasTo ? Utc(12, 7) : default;

        Task call = tab switch
        {
            "overview" => sut.GetOverviewAsync(new AdminStatisticsQueryDto { From = from, To = to }),
            "revenue" => sut.GetRevenueAsync(new RevenueStatsQuery { From = from, To = to }),
            "creators" => sut.GetCreatorsAsync(new CreatorsStatsQuery { From = from, To = to }),
            "learning" => sut.GetLearningAsync(new LearningStatsQuery { From = from, To = to }),
            "aiCost" => sut.GetAiCostAsync(new AiCostStatsQuery { From = from, To = to }),
            "aiErrors" => sut.GetAiErrorsAsync(new AiErrorStatsQuery { From = from, To = to }),
            _ => sut.GetAiSafetyAsync(new AiSafetyStatsQuery { From = from, To = to })
        };

        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.BadRequestException>(() => call);
        Assert.Equal("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.", error.Message);
    }
}
