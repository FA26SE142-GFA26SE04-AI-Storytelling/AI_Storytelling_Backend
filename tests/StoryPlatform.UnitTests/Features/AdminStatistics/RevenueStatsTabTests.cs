using StoryPlatform.Application.Features.AdminStatistics;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class RevenueStatsTabTests
{
    private static readonly DateTime From = new(2026, 11, 1);
    private static readonly DateTime To = new(2026, 11, 30);
    private static readonly DateTime MidPeriod = new(2026, 11, 15);
    private readonly InMemoryUnitOfWork _store = new();
    private readonly AdminStatisticsService _sut;
    private int _nextId = 1;

    public RevenueStatsTabTests()
    {
        _store.Seed(new SubscriptionPlan { Id = 1, Name = "Personal", PlanType = PlanType.Legacy, PriceVnd = 49000, IsActive = false });
        _store.Seed(new SubscriptionPlan { Id = 2, Name = "Gói Đọc", PlanType = PlanType.Reading, PriceVnd = 49000 });
        _store.Seed(new SubscriptionPlan { Id = 3, Name = "Gói Sáng tạo", PlanType = PlanType.Creative, PriceVnd = 99000 });
        _store.Seed(new SubscriptionPlan { Id = 4, Name = "Add-on", PlanType = PlanType.AddOn, PriceVnd = 29000 });
        _sut = new AdminStatisticsService(_store, new CreatorStatisticsStub());
    }

    private static RevenueStatsQuery Query() => new() { From = From, To = To };

    private PaymentTransaction Transaction(int planId, DateTime at, int payer = 1, PaymentStatus status = PaymentStatus.Paid)
    {
        var id = _nextId++;
        return _store.Seed(new PaymentTransaction
        {
            Id = id,
            PlanId = planId,
            PayerUserId = payer,
            TransactionCode = $"SEPAYREV{id:D7}",
            Amount = _store.Items<SubscriptionPlan>().Single(plan => plan.Id == planId).PriceVnd,
            Status = status,
            CreatedAt = status == PaymentStatus.Paid ? at.AddMinutes(-3) : at,
            PaidAt = status == PaymentStatus.Paid ? at : null,
            ExpiresAt = at.AddMinutes(15)
        });
    }

    [Fact]
    public async Task DefaultFilters_MatchLegacyRevenueStatistics()
    {
        Transaction(2, From.AddDays(-40));
        var reading = Transaction(2, MidPeriod);
        var creative = Transaction(3, MidPeriod, payer: 2);
        _store.Seed(new UserSubscription
        {
            UserId = reading.PayerUserId, PlanId = reading.PlanId, PaymentId = reading.Id,
            Status = SubscriptionStatus.Active, StartAt = From, EndAt = To.AddDays(1)
        });
        _store.Seed(new UserSubscription
        {
            UserId = creative.PayerUserId, PlanId = creative.PlanId, PaymentId = creative.Id,
            Status = SubscriptionStatus.Active, StartAt = From, EndAt = To.AddDays(1)
        });
        Transaction(4, To.AddHours(23), payer: 3);
        Transaction(3, MidPeriod, status: PaymentStatus.Pending);
        Transaction(3, To.AddDays(1), payer: 2);

        var legacy = await new RevenueStatisticsService(_store).GetAsync(From, To);
        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(legacy.TotalRevenueVnd, result.Summary["revenue"].Value);
        Assert.Equal(legacy.PaidTransactionCount, result.Summary["paidTransactions"].Value);
        Assert.Equal(legacy.BuyingParents, result.Summary["buyingParents"].Value);
        Assert.Equal(legacy.RepeatBuyingParents, result.Summary["repeatBuyingParents"].Value);
        Assert.Equal(legacy.CreatorFundVnd, result.Summary["creatorFund"].Value);
    }

    [Fact]
    public async Task PlanTypeFilter_KeepsOnlyThatType()
    {
        Transaction(2, MidPeriod);
        Transaction(3, MidPeriod);
        var query = Query();
        query.PlanTypes = [PlanType.Creative];

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal(99000m, result.Summary["revenue"].Value);
        Assert.Equal(1m, result.Summary["paidTransactions"].Value);
    }

    [Fact]
    public async Task CreatorFund_FollowsCycleDays()
    {
        var paidAt = new DateTime(2026, 11, 25);
        var payment = Transaction(2, paidAt);
        _store.Seed(new UserSubscription
        {
            UserId = payment.PayerUserId, PlanId = payment.PlanId, PaymentId = payment.Id,
            StartAt = paidAt, EndAt = new DateTime(2026, 12, 25)
        });
        var query = new RevenueStatsQuery
        {
            From = new DateTime(2026, 12, 1), To = new DateTime(2026, 12, 31), Compare = true
        };

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal(11760m, result.Summary["creatorFund"].Value);
        Assert.Equal(2940m, result.Summary["creatorFund"].Previous);
    }

    [Fact]
    public async Task CreatorFund_MatchesRevenueStatisticsService()
    {
        SeedCyclePayment(2, new DateTime(2026, 11, 25), new DateTime(2026, 12, 25), 1);
        SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 2);
        SeedCyclePayment(2, new DateTime(2026, 12, 5), new DateTime(2027, 1, 5), 3);
        var from = new DateTime(2026, 12, 1);
        var to = new DateTime(2026, 12, 31);

        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery { From = from, To = to });
        var revenue = await new RevenueStatisticsService(_store).GetAsync(from, to);

        Assert.Equal(27533, result.Summary["creatorFund"].Value);
        Assert.Equal(revenue.CreatorFundVnd, result.Summary["creatorFund"].Value);
    }

    [Fact]
    public async Task CreatorFund_RespectsPlanTypeFilter()
    {
        SeedCyclePayment(2, new DateTime(2026, 11, 25), new DateTime(2026, 12, 25), 1);
        SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 2);
        SeedCyclePayment(2, new DateTime(2026, 12, 5), new DateTime(2027, 1, 5), 3);
        var from = new DateTime(2026, 12, 1);
        var to = new DateTime(2026, 12, 31);

        var creative = await _sut.GetRevenueAsync(new RevenueStatsQuery
        {
            From = from, To = to, PlanTypes = [PlanType.Creative]
        });
        var addOn = await _sut.GetRevenueAsync(new RevenueStatsQuery
        {
            From = from, To = to, PlanTypes = [PlanType.AddOn]
        });

        Assert.Equal(2970m, creative.Summary["creatorFund"].Value);
        Assert.Equal(0m, addOn.Summary["creatorFund"].Value);
    }

    private void SeedCyclePayment(int planId, DateTime startAt, DateTime endAt, int payer)
    {
        var payment = Transaction(planId, startAt, payer);
        _store.Seed(new UserSubscription
        {
            UserId = payment.PayerUserId, PlanId = payment.PlanId, PaymentId = payment.Id,
            StartAt = startAt, EndAt = endAt
        });
    }

    [Fact]
    public async Task RepeatRate()
    {
        Transaction(2, From.AddDays(-1));
        Transaction(2, From);
        Transaction(2, From.AddDays(1), payer: 2);
        Transaction(2, From.AddDays(1), payer: 3);
        Transaction(2, From.AddDays(1), payer: 4);

        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(25.0m, result.Summary["repeatRate"].Value);
        Assert.Equal(100m, result.Series[0].Values["repeatRate"]);
        Assert.Equal(0m, result.Series[1].Values["repeatRate"]);
        Assert.Equal(0m, result.Series[2].Values["repeatRate"]);
    }

    [Fact]
    public async Task Summary_DoesNotContainOperationalKeys()
    {
        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(new[]
        {
            "averageOrderValue", "buyingParents", "creatorFund", "paidTransactions",
            "repeatBuyingParents", "repeatRate", "revenue"
        }, result.Summary.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Series_HasExactKeys()
    {
        var result = await _sut.GetRevenueAsync(Query());

        Assert.Null(result.PreviousSeries);
        Assert.All(result.Series, AssertSeriesKeys);
    }

    [Fact]
    public async Task PreviousSeries_WhenCompare()
    {
        var query = Query();
        query.GroupBy = StatGroupBy.Week;
        query.Compare = true;
        var priorStart = From.AddDays(-30);
        Transaction(2, priorStart.AddDays(-1));
        Transaction(2, priorStart);

        var result = await _sut.GetRevenueAsync(query);

        var points = Assert.IsType<List<StatSeriesPointDto>>(result.PreviousSeries);
        Assert.Equal(priorStart, points[0].BucketStart);
        Assert.Equal(priorStart.AddDays(2), points[0].BucketEnd);
        Assert.Equal(100m, points[0].Values["repeatRate"]);
        Assert.Equal(49000m, points[0].Values["averageOrderValue"]);
        Assert.All(points, AssertSeriesKeys);
    }

    private static void AssertSeriesKeys(StatSeriesPointDto point) =>
        Assert.Equal(new[] { "averageOrderValue", "buyingParents", "paidTransactions", "repeatRate", "revenue" },
            point.Values.Keys.Order(StringComparer.Ordinal));

    [Fact]
    public async Task Series_WeekBuckets_SumEqualsSummary()
    {
        Transaction(2, new DateTime(2026, 11, 27));
        Transaction(3, new DateTime(2026, 12, 1));
        var query = new RevenueStatsQuery
        {
            From = new DateTime(2026, 11, 26),
            To = new DateTime(2026, 12, 3),
            GroupBy = StatGroupBy.Week
        };

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal("week", result.GroupBy);
        Assert.Collection(result.Series,
            point =>
            {
                Assert.Equal(query.From, point.BucketStart);
                Assert.Equal(new DateTime(2026, 11, 29), point.BucketEnd);
                Assert.Equal(49000m, point.Values["revenue"]);
            },
            point =>
            {
                Assert.Equal(new DateTime(2026, 11, 30), point.BucketStart);
                Assert.Equal(query.To, point.BucketEnd);
                Assert.Equal(99000m, point.Values["revenue"]);
            });
        Assert.Equal(result.Summary["revenue"].Value, result.Series.Sum(point => point.Values["revenue"]));
    }

    [Fact]
    public async Task Compare_FillsPreviousAndChange()
    {
        Transaction(2, new DateTime(2026, 10, 2));
        Transaction(3, MidPeriod);
        var query = Query();
        query.Compare = true;

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal(99000m, result.Summary["revenue"].Value);
        Assert.Equal(49000m, result.Summary["revenue"].Previous);
        Assert.Equal(102.0m, result.Summary["revenue"].ChangePercent);
        Assert.NotNull(result.PreviousPeriod);
        Assert.Equal(new DateTime(2026, 10, 2), result.PreviousPeriod.From);
        Assert.Equal(new DateTime(2026, 10, 31), result.PreviousPeriod.To);
        Assert.Equal(To, result.Period.To);
    }

    [Fact]
    public async Task ByPlanType_AlwaysListsSellingTypes()
    {
        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(new[] { "Reading", "Creative", "AddOn", "CreatorPack" }, result.ByPlanType.Select(row => row.Key));
        Assert.All(result.ByPlanType, row => Assert.Equal(0m, row.Value));
    }

    [Fact]
    public async Task UnknownPlanId_ReturnsZeros()
    {
        Transaction(2, MidPeriod);
        var query = Query();
        query.PlanIds = [999];

        var result = await _sut.GetRevenueAsync(query);

        Assert.All(result.Summary.Values, metric => Assert.Equal(0m, metric.Value));
    }

    [Fact]
    public async Task PlanOptions_ListsAllPlansIncludingInactive()
    {
        var query = Query();
        query.PlanIds = [2];

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal(4, result.PlanOptions.Count);
        Assert.False(Assert.Single(result.PlanOptions, plan => plan.Id == 1).IsActive);
    }

    [Fact]
    public async Task AverageOrderValue_ZeroWhenNoPaid()
    {
        Transaction(2, MidPeriod, status: PaymentStatus.Pending);

        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(0m, result.Summary["averageOrderValue"].Value);
    }

    private sealed class CreatorStatisticsStub : ICreatorStatisticsService
    {
        public Task<CreatorReadingStatisticsDto> GetReadingAsync(int creatorUserId, DateTime periodStart, DateTime periodEnd, int? storyId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CreatorRevenueStatisticsDto> GetRevenueAsync(int creatorUserId, DateTime periodStart, DateTime periodEnd, int? storyId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CreatorContentStatisticsDto> GetContentAsync(int creatorUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, PartnerProgressDto>> GetPartnerProgressAsync(IReadOnlyCollection<int> creatorUserIds, DateTime now, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CreatorPeriodEarningsDto> GetPeriodEarningsAsync(DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AdminCreatorStatisticsDto> GetAdminOverviewAsync(DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AdminCreatorActivity> GetAdminActivityAsync(DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
