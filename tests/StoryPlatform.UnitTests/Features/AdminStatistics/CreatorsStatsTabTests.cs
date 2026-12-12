using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class CreatorsStatsTabTests
{
    private static readonly DateTime From = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddDays(6);
    private readonly InMemoryUnitOfWork _store = new();
    private readonly CreatorStatisticsService _creatorStatistics;
    private readonly AdminStatisticsService _sut;
    private int _nextSessionId = 1;

    public CreatorsStatsTabTests()
    {
        SeedCreator(50, "ech_con", CreatorTier.Partner, AccountStatus.Active);
        SeedCreator(51, "lotus", CreatorTier.Standard, AccountStatus.Suspended);
        SeedCreator(52, "fox", CreatorTier.Standard, AccountStatus.Active);
        _store.Seed(new UserAccount { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new ChildProfile { Id = 10, OwnerUserId = 1, Status = ChildProfileStatus.Active });
        _store.Seed(new SubscriptionPlan { Id = 2, Name = "Reading", PlanType = PlanType.Reading, PriceVnd = 49000 });
        _store.Seed(new UserSubscription
        {
            UserId = 1, PlanId = 2, Status = SubscriptionStatus.Active,
            StartAt = From, EndAt = To.AddDays(1), PaymentId = 1
        });
        _store.Seed(new PaymentTransaction
        {
            Id = 1, PlanId = 2, PayerUserId = 1, TransactionCode = "CREATORSTATS1", Amount = 49000,
            Status = PaymentStatus.Paid, CreatedAt = From, PaidAt = From, ExpiresAt = From.AddMinutes(15)
        });
        SeedStory(100, 50, From.AddDays(-30));
        SeedStory(101, 51, From.AddDays(-30));
        _store.Seed(new Story
        {
            Id = 102, AuthorUserId = 50, Scope = StoryScope.Creator, Status = StoryStatus.Draft, CreatedAt = From
        });
        _store.Seed(new ReadingProgress { ChildProfileId = 10, StoryId = 100, IsFavorited = true });
        Completed(100, From.AddDays(1).AddMinutes(1));
        Completed(101, From.AddDays(4).AddHours(2));
        Opened(100, From.AddHours(2));
        Opened(101, From.AddDays(-1));
        _creatorStatistics = new CreatorStatisticsService(_store, new RevenueStatisticsService(_store));
        _sut = new AdminStatisticsService(_store, _creatorStatistics);
    }

    [Fact]
    public async Task AiCredits_PreserveV1TotalsAndSourceBreakdown()
    {
        SeedAiCredits();
        var prior = From.AddDays(-1);
        _store.Seed(new CreditLot { Source = CreditSource.Trial, Total = 8, CreatedAt = prior, CreditType = CreditType.AI });
        var creators = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To, Compare = true });

        Assert.Equal(5m, creators.Summary["aiCreditsGranted"].Value);
        Assert.Equal(2m, creators.Summary["aiCreditsUsed"].Value);
        Assert.Equal(8m, creators.Summary["aiCreditsGranted"].Previous);
        Assert.Equal(8m, creators.PreviousSeries!.Sum(point => point.Values["aiCreditsGranted"]));
        var source = Assert.Single(creators.CreditsUsedBySource);
        Assert.Equal(("Trial", "Trial", 2m, (decimal?)1m), (source.Key, source.Label, source.Value, source.Share));
    }

    [Fact]
    public async Task AiCredits_UnaffectedByTierFilter()
    {
        SeedAiCredits();

        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery
        {
            From = From, To = To, Tiers = [CreatorTier.Partner]
        });

        Assert.Equal(5m, result.Summary["aiCreditsGranted"].Value);
        Assert.Equal(2m, result.Summary["aiCreditsUsed"].Value);
        Assert.Equal(5m, result.Series[0].Values["aiCreditsGranted"]);
        Assert.Equal(2m, result.Series[1].Values["aiCreditsUsed"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Series_HasExactKeys(bool compare)
    {
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To, Compare = compare });

        Assert.All(result.Series, AssertKeys);
        if (compare)
        {
            Assert.All(Assert.IsType<List<StatSeriesPointDto>>(result.PreviousSeries), AssertKeys);
        }
        else
        {
            Assert.Null(result.PreviousSeries);
        }

        static void AssertKeys(StatSeriesPointDto point) =>
            Assert.Equal(new[] { "aiCreditsGranted", "aiCreditsUsed", "storiesCreated", "validReads", "views" },
                point.Values.Keys.Order(StringComparer.Ordinal));
    }

    private void SeedAiCredits()
    {
        var lot = _store.Seed(new CreditLot
        {
            Source = CreditSource.Trial, Total = 5, CreatedAt = From, CreditType = CreditType.AI
        });
        _store.Seed(new CreditUsage
        {
            LotId = lot.Id, Amount = 2, CreatedAt = From.AddDays(1), Reason = CreditUsageReason.StoryRequest
        });
    }

    [Fact]
    public async Task DefaultFilters_SummaryMatchesAdminOverview()
    {
        var monthEnd = From.AddDays(29);
        var overview = await _creatorStatistics.GetAdminOverviewAsync(From, monthEnd);
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = monthEnd });
        var expected = new Dictionary<string, decimal>
        {
            ["totalCreators"] = overview.TotalCreators,
            ["activeCreators"] = overview.ActiveCreators,
            ["partnerCreators"] = overview.PartnerCreators,
            ["creatorsWithActivity"] = overview.CreatorsWithActivity,
            ["storiesCreated"] = overview.StoriesCreated,
            ["publishedStories"] = overview.PublishedStories,
            ["views"] = overview.Views,
            ["favorites"] = overview.Favorites,
            ["validReads"] = overview.ValidReads,
            ["estimatedEarnings"] = overview.EstimatedEarningsVnd,
            ["creatorFund"] = overview.CreatorFundVnd
        };
        Assert.Equal(expected.Count + 2, result.Summary.Count);
        Assert.Contains("aiCreditsGranted", result.Summary.Keys);
        Assert.Contains("aiCreditsUsed", result.Summary.Keys);
        Assert.All(expected, metric => Assert.Equal(metric.Value, result.Summary[metric.Key].Value));
    }

    [Fact]
    public async Task AdminOverview_UnchangedAfterRefactor()
    {
        var overview = await _creatorStatistics.GetAdminOverviewAsync(From, To);

        Assert.Equal((From, To), (overview.PeriodStart, overview.PeriodEnd));
        Assert.Equal((3, 2, 1, 2), (overview.TotalCreators, overview.ActiveCreators, overview.PartnerCreators,
            overview.CreatorsWithActivity));
        Assert.Equal((1, 2, 3, 1, 2, 2), (overview.StoriesCreated, overview.PublishedStories, overview.Views,
            overview.Favorites, overview.CompletedReadings, overview.ValidReads));
        Assert.Equal((14700L, 14700L), (overview.CreatorFundVnd, overview.EstimatedEarningsVnd));
        Assert.Equal(new[] { 50, 51, 52 }, overview.Creators.Select(row => row.CreatorUserId));
        Assert.Equal(new[] { 7350L, 7350L, 0L }, overview.Creators.Select(row => row.EstimatedEarningsVnd));
    }

    [Fact]
    public async Task TierFilter_DoesNotChangeIndividualEarnings()
    {
        var all = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To });
        var filtered = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To, Tiers = [CreatorTier.Partner] });

        var partner = Assert.Single(filtered.Creators.Items);
        Assert.Equal(50, partner.CreatorUserId);
        Assert.Equal(7350L, partner.EstimatedEarningsVnd);
        Assert.Equal(all.Creators.Items.Single(row => row.CreatorUserId == 50).EstimatedEarningsVnd, partner.EstimatedEarningsVnd);
        Assert.Equal(all.Summary["creatorFund"].Value, filtered.Summary["creatorFund"].Value);
        Assert.Equal(1m, filtered.Summary["validReads"].Value);
        Assert.Equal(1m, filtered.Series.Sum(point => point.Values["validReads"]));
        var tier = Assert.Single(filtered.ByTier);
        Assert.Equal(("Partner", "Partner", 1m), (tier.Key, tier.Label, tier.Value));
    }

    [Fact]
    public async Task Search_FiltersTableOnly()
    {
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To, Search = "ECH" });

        Assert.Equal("ech_con", Assert.Single(result.Creators.Items).Username);
        Assert.Equal(1, result.Creators.TotalCount);
        Assert.Equal(3m, result.Summary["totalCreators"].Value);
    }

    [Fact]
    public async Task SortAndPaging()
    {
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery
        {
            From = From, To = To, SortBy = CreatorSortBy.Views, SortDir = SortDirection.Asc, PageSize = 2, PageIndex = 2
        });

        Assert.Equal(50, Assert.Single(result.Creators.Items).CreatorUserId);
        Assert.Equal(3, result.Creators.TotalCount);
    }

    [Fact]
    public async Task PageBeyondLast_EmptyItemsWithTotal()
    {
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery
        {
            From = From, To = To, PageIndex = int.MaxValue, PageSize = 101
        });

        Assert.Empty(result.Creators.Items);
        Assert.Equal(3, result.Creators.TotalCount);
        Assert.Equal(100, result.Creators.PageSize);
    }

    [Fact]
    public async Task Series_ValidReadsPerBucket()
    {
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To });

        Assert.Equal(Enumerable.Range(0, 7).Select(day => From.AddDays(day)), result.Series.Select(point => point.BucketStart));
        Assert.Equal(new[] { 0m, 1m, 0m, 0m, 1m, 0m, 0m }, result.Series.Select(point => point.Values["validReads"]));
        Assert.Equal(new[] { 2m, 0m, 0m, 0m, 1m, 0m, 0m }, result.Series.Select(point => point.Values["views"]));
        Assert.Equal(new[] { 1m, 0m, 0m, 0m, 0m, 0m, 0m }, result.Series.Select(point => point.Values["storiesCreated"]));
    }

    [Fact]
    public async Task Compare_SnapshotMetricsHaveNoPrevious()
    {
        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery { From = From, To = To, Compare = true });

        Assert.Null(result.Summary["favorites"].Previous);
        Assert.Null(result.Summary["activeCreators"].Previous);
        Assert.Equal(1m, result.Summary["views"].Previous);
    }

    private void SeedCreator(int id, string username, CreatorTier tier, AccountStatus status) =>
        _store.Seed(new UserAccount { Id = id, Username = username, Role = UserRole.ContentCreator, CreatorTier = tier, Status = status });

    private void SeedStory(int id, int authorId, DateTime createdAt)
    {
        _store.Seed(new Story
        {
            Id = id, AuthorUserId = authorId, Scope = StoryScope.Creator, Status = StoryStatus.Ready,
            IsPublished = true, CreatedAt = createdAt, PublishedAt = createdAt
        });
        _store.Seed(new StoryVersion { Id = id, StoryId = id, VersionNo = 1, IsCurrent = true });
        _store.Seed(new StoryScene { Id = id, StoryVersionId = id, SceneIndex = 0 });
    }

    private void Completed(int storyId, DateTime completedAt) => _store.Seed(new ReadingSession
    {
        Id = _nextSessionId++, StoryId = storyId, StoryVersionId = storyId, ChildProfileId = 10,
        Status = SessionStatus.Completed, StartedAt = completedAt.AddMinutes(-3),
        CompletedAt = completedAt, TimeSpentSeconds = 180
    });

    private void Opened(int storyId, DateTime startedAt) => _store.Seed(new ReadingSession
    {
        Id = _nextSessionId++, StoryId = storyId, ChildProfileId = 10, Status = SessionStatus.Abandoned, StartedAt = startedAt
    });

    // Mỗi dòng thêm dữ liệu để khóa đang sắp xếp cho thứ hạng khác thứ tự Id (50, 51, 52).
    [Theory]
    [InlineData(CreatorSortBy.EstimatedEarnings, new[] { 51, 50, 52 })]
    [InlineData(CreatorSortBy.ValidReads, new[] { 51, 50, 52 })]
    [InlineData(CreatorSortBy.Views, new[] { 51, 50, 52 })]
    [InlineData(CreatorSortBy.StoriesCreated, new[] { 52, 50, 51 })]
    [InlineData(CreatorSortBy.Favorites, new[] { 51, 50, 52 })]
    public async Task SortBy_EachKey_OrdersDescendingByThatKey(CreatorSortBy sortBy, int[] expected)
    {
        switch (sortBy)
        {
            case CreatorSortBy.EstimatedEarnings or CreatorSortBy.ValidReads:
                Completed(101, From.AddDays(2).AddHours(1)); // thêm một lượt đọc hợp lệ cho truyện của 51
                break;
            case CreatorSortBy.Views:
                Opened(101, From.AddDays(2));
                Opened(101, From.AddDays(3));
                break;
            case CreatorSortBy.StoriesCreated:
                foreach (var id in new[] { 300, 301 })
                {
                    _store.Seed(new Story
                    {
                        Id = id, AuthorUserId = 52, Scope = StoryScope.Creator, Status = StoryStatus.Draft, CreatedAt = From.AddDays(1)
                    });
                }
                break;
            case CreatorSortBy.Favorites:
                foreach (var childId in new[] { 11, 12 })
                {
                    _store.Seed(new ChildProfile { Id = childId, OwnerUserId = 1, Status = ChildProfileStatus.Active });
                    _store.Seed(new ReadingProgress { ChildProfileId = childId, StoryId = 101, IsFavorited = true });
                }
                break;
        }

        var result = await _sut.GetCreatorsAsync(new CreatorsStatsQuery
        {
            From = From, To = To, SortBy = sortBy, SortDir = SortDirection.Desc, PageSize = 100
        });

        Assert.Equal(expected, result.Creators.Items.Select(row => row.CreatorUserId));
    }
}
