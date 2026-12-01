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
        Transaction(2, MidPeriod);
        Transaction(3, MidPeriod, payer: 2);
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
    public async Task ConfirmationManual_CountsOnlyMarkedPaid()
    {
        Transaction(2, MidPeriod);
        var manual = Transaction(3, MidPeriod);
        _store.Seed(new AuditLog
        {
            ActorUserId = 9,
            Action = "PaymentMarkedPaidManually",
            EntityType = nameof(PaymentTransaction),
            EntityId = manual.Id,
            OccurredAt = MidPeriod
        });
        var query = Query();
        query.Confirmation = PaymentConfirmationFilter.Manual;

        var manualResult = await _sut.GetRevenueAsync(query);
        query.Confirmation = PaymentConfirmationFilter.Auto;
        var autoResult = await _sut.GetRevenueAsync(query);

        Assert.Equal(1m, manualResult.Summary["paidTransactions"].Value);
        Assert.Equal(1m, autoResult.Summary["paidTransactions"].Value);
        Assert.Equal(99000m, manualResult.Summary["manualPaidRevenue"].Value);
        Assert.Equal(49000m, autoResult.Summary["revenue"].Value);
    }

    [Fact]
    public async Task StatusesWithoutPaid_ZeroRevenueAndFlag()
    {
        Transaction(2, MidPeriod);
        Transaction(2, MidPeriod, status: PaymentStatus.Pending);
        Transaction(3, MidPeriod, status: PaymentStatus.Pending);
        var query = Query();
        query.Statuses = [PaymentStatus.Pending];

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal(0m, result.Summary["revenue"].Value);
        Assert.Equal(0m, result.Summary["paidTransactions"].Value);
        Assert.Equal(2m, result.Summary["pendingTransactions"].Value);
        Assert.True(result.RevenueExcludedByStatusFilter);
        Assert.All(result.Series, point => Assert.Equal(0m, point.Values["revenue"]));
    }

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
