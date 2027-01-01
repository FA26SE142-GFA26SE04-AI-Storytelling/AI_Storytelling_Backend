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

    [Theory]
    [InlineData("2026-11-01", "2026-11-30")] // trọn kỳ chốt
    [InlineData("2026-11-16", "2026-11-30")] // một phần kỳ chốt
    [InlineData("2026-11-16", "2026-12-15")] // ngày đã chốt và chưa chốt
    public async Task CreatorFund_ClosedPeriod_MatchesRevenueStatisticsService(string fromText, string toText)
    {
        var from = DateTime.Parse(fromText);
        var to = DateTime.Parse(toText);
        ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 88501, 60000);
        SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 1);
        var revenue = new RevenueStatisticsService(_store);

        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery { From = from, To = to, Compare = true });

        var days = (to - from).Days + 1;
        Assert.Equal((await revenue.GetAsync(from, to)).CreatorFundVnd, result.Summary["creatorFund"].Value);
        Assert.Equal((await revenue.GetAsync(from.AddDays(-days), from.AddDays(-1))).CreatorFundVnd,
            result.Summary["creatorFund"].Previous);
    }

    [Fact]
    public async Task CreatorFund_ClosedPeriod_SeriesUsesStoredFund()
    {
        ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 88501, 60000);
        SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 1);
        var revenue = new RevenueStatisticsService(_store);

        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery
        {
            From = new DateTime(2026, 11, 16), To = new DateTime(2026, 12, 15), GroupBy = StatGroupBy.Week
        });

        foreach (var point in result.Series)
        {
            Assert.Equal((await revenue.GetAsync(point.BucketStart, point.BucketEnd)).CreatorFundVnd,
                point.Values["creatorFund"]);
        }
    }

    [Fact]
    public async Task CreatorFund_PlanFilter_IgnoresStoredFund()
    {
        SeedCyclePayment(3, new DateTime(2026, 11, 1), new DateTime(2026, 12, 1), 1);
        var query = new RevenueStatsQuery
        {
            From = new DateTime(2026, 11, 1), To = new DateTime(2026, 11, 30), PlanIds = [3]
        };
        var before = (await _sut.GetRevenueAsync(query)).Summary["creatorFund"].Value;

        ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 1, 1);

        Assert.True(before > 1);
        Assert.Equal(before, (await _sut.GetRevenueAsync(query)).Summary["creatorFund"].Value);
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

    [Fact]
    public async Task Revenue_Summary_PlatformProfitIsRevenueMinusCreatorFund()
    {
        SeedCyclePayment(2, new DateTime(2026, 11, 25), new DateTime(2026, 12, 25), 1);
        SeedCyclePayment(4, new DateTime(2026, 12, 5), new DateTime(2027, 1, 5), 2);

        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery
        {
            From = new DateTime(2026, 12, 1), To = new DateTime(2026, 12, 31), Compare = true
        });

        Assert.Equal(result.Summary["revenue"].Value - result.Summary["creatorFund"].Value,
            result.Summary["platformProfit"].Value);
        Assert.Equal(result.Summary["revenue"].Previous - result.Summary["creatorFund"].Previous,
            result.Summary["platformProfit"].Previous);
    }

    [Fact]
    public async Task Revenue_PlanFilter_AddOnOnly_ProfitEqualsRevenue()
    {
        Transaction(2, MidPeriod);
        Transaction(4, MidPeriod, payer: 2);

        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery
        {
            From = From, To = To, PlanTypes = [PlanType.AddOn]
        });

        Assert.Equal(result.Summary["revenue"].Value, result.Summary["platformProfit"].Value);
    }

    [Fact]
    public async Task Revenue_NoSalesButActiveCycles_ProfitIsNegative()
    {
        SeedCyclePayment(2, new DateTime(2026, 10, 25), new DateTime(2026, 11, 25), 1);

        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery { From = From, To = To });

        Assert.Equal(0m, result.Summary["revenue"].Value);
        Assert.True(result.Summary["creatorFund"].Value > 0);
        Assert.Equal(-result.Summary["creatorFund"].Value, result.Summary["platformProfit"].Value);
    }

    [Fact]
    public async Task Revenue_Series_EachPointHasCreatorFundAndProfit()
    {
        SeedCyclePayment(2, new DateTime(2026, 10, 25), new DateTime(2026, 12, 25), 1);
        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery
        {
            From = new DateTime(2026, 11, 1), To = new DateTime(2026, 11, 30), Compare = true
        });

        Assert.All(result.Series.Concat(result.PreviousSeries!), point =>
        {
            Assert.Contains("creatorFund", point.Values.Keys);
            Assert.Contains("undistributedFund", point.Values.Keys);
            Assert.Equal(point.Values["revenue"] - point.Values["creatorFund"] + point.Values["undistributedFund"], point.Values["platformProfit"]);
        });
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
            "platformProfit", "repeatBuyingParents", "repeatRate", "revenue", "undistributedFund"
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
        Assert.Equal(new[] { "averageOrderValue", "buyingParents", "creatorFund", "paidTransactions", "platformProfit", "repeatRate", "revenue", "undistributedFund" },
            point.Values.Keys.Order(StringComparer.Ordinal));

    [Fact]
    public async Task Revenue_ClosedPeriodRetainedFund_IsProratedAndAddedToProfit()
    {
        ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 300000, 240000);
        Transaction(2, MidPeriod);
        var result = await _sut.GetRevenueAsync(Query());
        Assert.Equal(60000m, result.Summary["undistributedFund"].Value);
        Assert.Equal(result.Summary["revenue"].Value - result.Summary["creatorFund"].Value + 60000m,
            result.Summary["platformProfit"].Value);
    }

    [Fact]
    public async Task Revenue_ClosedPeriodSubrange_UsesOnlyOverlappingDays()
    {
        ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 300000, 240000);
        var result = await _sut.GetRevenueAsync(new RevenueStatsQuery { From = new DateTime(2026, 11, 16), To = To });
        Assert.Equal(30000m, result.Summary["undistributedFund"].Value);
    }

    [Fact]
    public async Task Revenue_ClosedPeriodWithNoDistributedEarnings_RetainsWholeFund()
    {
        ClosedPeriod(From, To, 300000, 0);
        var result = await _sut.GetRevenueAsync(Query());
        Assert.Equal(300000m, result.Summary["undistributedFund"].Value);
    }

    [Fact]
    public async Task Revenue_PlanFilterDisablesRetainedFundInSummaryAndSeries()
    {
        ClosedPeriod(From, To, 300000, 240000);
        var query = Query(); query.GroupBy = StatGroupBy.Week; query.PlanIds = [2];
        var result = await _sut.GetRevenueAsync(query);
        Assert.Equal(0m, result.Summary["undistributedFund"].Value);
        Assert.All(result.Series, point => Assert.Equal(0m, point.Values["undistributedFund"]));
    }

    [Fact]
    public async Task Revenue_DeletedClosedPeriodIsIgnored()
    {
        var period = ClosedPeriod(From, To, 300000, 240000); period.IsDeleted = true;
        var result = await _sut.GetRevenueAsync(Query());
        Assert.Equal(0m, result.Summary["undistributedFund"].Value);
    }

    [Fact]
    public async Task Revenue_NoClosedPeriodsHasZeroRetainedAndAddsKeyToComparedSummaryAndPreviousSeries()
    {
        var query = Query(); query.Compare = true; query.GroupBy = StatGroupBy.Week;
        var result = await _sut.GetRevenueAsync(query);
        Assert.Equal(0m, result.Summary["undistributedFund"].Value);
        Assert.NotNull(result.Summary["undistributedFund"].Previous);
        Assert.All(result.PreviousSeries!, point => Assert.Contains("undistributedFund", point.Values.Keys));
    }

    [Fact]
    public async Task Revenue_PayoutsIgnorePlanFilterAndExcludeCancelledAndOutOfRangePayouts()
    {
        var october = ClosedPeriod(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31), 300000, 240000, closedAt: From.AddDays(7));
        Entry(20, CreatorBalanceEntryType.PeriodEarning, 100000, From.AddDays(7), period: october);
        Entry(21, CreatorBalanceEntryType.PeriodEarning, 20000, From.AddDays(7), period: october);
        Entry(20, CreatorBalanceEntryType.Payout, -60000, MidPeriod);
        var cancelled = Entry(21, CreatorBalanceEntryType.Payout, -20000, MidPeriod);
        cancelled.CancelledAt = MidPeriod.AddDays(1);
        Entry(21, CreatorBalanceEntryType.PayoutReversal, 20000, MidPeriod.AddDays(1));
        Entry(22, CreatorBalanceEntryType.PeriodEarning, 10000, From.AddDays(-30));
        Entry(22, CreatorBalanceEntryType.Payout, -10000, To.AddDays(2));
        var query = Query(); query.PlanIds = [4];

        var filteredResult = await _sut.GetRevenueAsync(query);
        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal((60000, 1, 1), (result.CreatorPayouts.PaidOutVnd, result.CreatorPayouts.PayoutCount, result.CreatorPayouts.CreatorsPaid));
        // 20: 100.000 − 60.000; 21: 20.000 − 20.000 + 20.000 (lần chi bị hủy); 22: lần chi sau cuối kỳ chưa tính.
        Assert.Equal(40000 + 20000 + 10000, result.CreatorPayouts.OutstandingBalanceVnd);
        Assert.Equal(3, result.CreatorPayouts.CreatorsWithBalance);
        Assert.Equivalent(result.CreatorPayouts, filteredResult.CreatorPayouts);
    }

    [Fact]
    public async Task Revenue_Payouts_FollowTransferDate_EvenWhenRecordedAfterPeriod()
    {
        Entry(20, CreatorBalanceEntryType.PeriodEarning, 60000, From);
        // Chuyển khoản ngày cuối kỳ, hai ngày sau mới ghi nhận.
        Entry(20, CreatorBalanceEntryType.Payout, -60000, To.AddDays(2)).TransferredOn = To.Date;

        var current = (await _sut.GetRevenueAsync(Query())).CreatorPayouts;
        var next = (await _sut.GetRevenueAsync(new RevenueStatsQuery { From = To.Date.AddDays(1), To = To.Date.AddDays(10) })).CreatorPayouts;

        Assert.Equal((60000, 1, 1), (current.PaidOutVnd, current.PayoutCount, current.CreatorsPaid));
        Assert.Equal((0, 0, 0), (next.PaidOutVnd, next.PayoutCount, next.CreatorsPaid));
        // Số dư vẫn theo sổ: tới cuối kỳ lần chi chưa được ghi nhận.
        Assert.Equal((60000, 0), (current.OutstandingBalanceVnd, next.OutstandingBalanceVnd));
    }

    [Fact]
    public async Task Revenue_Payouts_CountParentsWithinAuthors()
    {
        // Đã nhận tiền rồi xóa tài khoản: vẫn là phụ huynh.
        _store.Seed(new UserAccount { Id = 20, Role = UserRole.User, IsDeleted = true });
        _store.Seed(new UserAccount { Id = 21, Role = UserRole.ContentCreator });
        _store.Seed(new UserAccount { Id = 23, Role = UserRole.User });
        foreach (var authorId in new[] { 20, 21, 22, 23 })
            Entry(authorId, CreatorBalanceEntryType.PeriodEarning, 100000, From);
        // 22 không còn tài khoản: vẫn là tác giả, nhưng không đoán là phụ huynh.
        foreach (var authorId in new[] { 20, 21, 22 })
            Entry(authorId, CreatorBalanceEntryType.Payout, -60000, MidPeriod);

        var payouts = (await _sut.GetRevenueAsync(Query())).CreatorPayouts;

        Assert.Equal((3, 1), (payouts.CreatorsPaid, payouts.ParentsPaid));
        Assert.Equal((4, 2), (payouts.CreatorsWithBalance, payouts.ParentsWithBalance));
    }

    [Fact]
    public async Task Revenue_OutstandingBalance_FollowsLedgerUntilWindowEnd()
    {
        Entry(20, CreatorBalanceEntryType.PeriodEarning, 100000, From.AddDays(-20));
        var payout = Entry(20, CreatorBalanceEntryType.Payout, -60000, MidPeriod);

        Assert.Equal(40000, (await _sut.GetRevenueAsync(Query())).CreatorPayouts.OutstandingBalanceVnd);

        payout.CancelledAt = MidPeriod.AddDays(1);
        Entry(20, CreatorBalanceEntryType.PayoutReversal, 60000, MidPeriod.AddDays(1));
        Entry(20, CreatorBalanceEntryType.PeriodEarning, 50000, To.AddDays(5));

        var result = await _sut.GetRevenueAsync(Query());
        Assert.Equal(100000, result.CreatorPayouts.OutstandingBalanceVnd);
        Assert.Equal(0, result.CreatorPayouts.PaidOutVnd);
    }

    [Fact]
    public async Task Revenue_PlanWithOnlyActiveCycleFundIsListedWithNegativeProfitAndNullMargin()
    {
        var payment = Transaction(2, new DateTime(2026, 10, 25));
        _store.Seed(new UserSubscription { UserId = payment.PayerUserId, PlanId = payment.PlanId, PaymentId = payment.Id,
            StartAt = new DateTime(2026, 10, 25), EndAt = new DateTime(2026, 12, 25), Status = SubscriptionStatus.Active });
        var result = await _sut.GetRevenueAsync(Query());
        var row = Assert.Single(result.PlanDetails);
        Assert.Equal(0, row.RevenueVnd);
        Assert.Null(row.MarginPercent);
        Assert.True(row.ProfitVnd < 0);
    }

    [Fact]
    public async Task Revenue_TransactionHealthRateIsNullWhenNoTransactionsWereCreatedInWindow()
    {
        var result = await _sut.GetRevenueAsync(Query());
        Assert.Null(result.TransactionHealth.PaymentSuccessRate);
    }

    [Fact]
    public async Task Revenue_ClosedEarnings_CountPeriodsClosedInWindow()
    {
        ClosedPeriod(new DateTime(2026, 10, 1), new DateTime(2026, 10, 31), 300000, 240000, closedAt: From.AddDays(7));
        ClosedPeriod(From, To, 500000, 500000);

        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(240000, result.CreatorPayouts.ClosedEarningsVnd);
        Assert.Equal(300000, result.CreatorPayouts.ClosedFundVnd);
        Assert.Equal(60000, result.CreatorPayouts.RetainedFundVnd);
    }

    [Fact]
    public async Task Revenue_PlanDetails_ProfitMarginOrderAndFilter()
    {
        SeedCyclePayment(2, From, To.AddDays(1), 1);
        Transaction(3, MidPeriod, payer: 2);
        Transaction(4, MidPeriod, payer: 3);
        Transaction(4, MidPeriod.AddDays(1), payer: 3);

        var result = await _sut.GetRevenueAsync(Query());

        Assert.Equal(new[] { 3, 4, 2 }, result.PlanDetails.Select(row => row.PlanId));
        var addOn = result.PlanDetails.Single(row => row.PlanId == 4);
        Assert.Equal((2, 58000L, 0L, 58000L, 100m), (addOn.PaidTransactions, addOn.RevenueVnd, addOn.CreatorFundVnd, addOn.ProfitVnd, addOn.MarginPercent));
        var reading = result.PlanDetails.Single(row => row.PlanId == 2);
        Assert.Equal("Reading", reading.PlanType);
        Assert.True(reading.CreatorFundVnd > 0);
        Assert.Equal(reading.RevenueVnd - reading.CreatorFundVnd, reading.ProfitVnd);
        Assert.Equal(Math.Round(reading.ProfitVnd * 100m / reading.RevenueVnd, 1), reading.MarginPercent);

        var query = Query(); query.PlanIds = [2];
        var filtered = await _sut.GetRevenueAsync(query);
        Assert.Equal(2, Assert.Single(filtered.PlanDetails).PlanId);
    }

    [Fact]
    public async Task CreatorFund_ByPlan_SumsToTotalWithinRounding()
    {
        SeedCyclePayment(2, new DateTime(2026, 11, 25), new DateTime(2026, 12, 25), 1);
        SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 2);
        SeedCyclePayment(2, new DateTime(2026, 12, 5), new DateTime(2027, 1, 5), 3);
        var plans = _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id);
        var window = (From: new DateTime(2026, 12, 1), ToExclusive: new DateTime(2027, 1, 1));

        var total = await CreatorFundCalculator.CalculateAsync(_store, new PlanSettings(), plans, window.From, window.ToExclusive);
        var byPlan = await CreatorFundCalculator.CalculateByPlanAsync(_store, new PlanSettings(), plans, window);

        Assert.Equal(new[] { 2, 3 }, byPlan.Keys.Order());
        Assert.InRange(total - byPlan.Values.Sum(), 0, byPlan.Count - 1);
    }

    [Fact]
    public async Task Revenue_TransactionHealth_MatchesRevenueStatisticsService()
    {
        var paid = Transaction(2, MidPeriod);
        Transaction(3, MidPeriod, payer: 2);
        _store.Seed(new AuditLog { Action = "PaymentMarkedPaidManually", EntityType = nameof(PaymentTransaction), EntityId = paid.Id });
        Transaction(3, MidPeriod, status: PaymentStatus.Pending);
        Transaction(3, MidPeriod, status: PaymentStatus.Expired);
        Transaction(4, MidPeriod, status: PaymentStatus.MismatchAmount);
        Transaction(4, To.AddDays(3), status: PaymentStatus.Pending);

        var legacy = await new RevenueStatisticsService(_store).GetAsync(From, To);
        var health = (await _sut.GetRevenueAsync(Query())).TransactionHealth;

        Assert.Equal((legacy.TransactionsByStatus.Paid, legacy.TransactionsByStatus.Pending, legacy.TransactionsByStatus.Expired,
                legacy.TransactionsByStatus.MismatchAmount, legacy.ManuallyMarkedPaidCount, legacy.ManuallyMarkedPaidRevenueVnd),
            (health.Paid, health.Pending, health.Expired, health.MismatchAmount, health.ManuallyMarkedPaid, health.ManuallyMarkedPaidVnd));
        Assert.Equal(29000, health.MismatchAmountVnd);
        Assert.Equal(40m, health.PaymentSuccessRate);

        var query = Query(); query.PlanTypes = [PlanType.AddOn];
        var filtered = (await _sut.GetRevenueAsync(query)).TransactionHealth;
        Assert.Equal((0, 0, 0, 1), (filtered.Paid, filtered.Pending, filtered.Expired, filtered.MismatchAmount));
    }

    private CreatorEarningPeriod ClosedPeriod(DateTime from, DateTime to, long fund, long distributed, DateTime? closedAt = null) =>
        _store.Seed(new CreatorEarningPeriod { Id = _nextId++, PeriodStart = from, PeriodEnd = to, CreatorFundVnd = fund,
            DistributedVnd = distributed, ClosedAt = closedAt ?? to.AddDays(8), TotalValidReads = distributed == 0 ? 0 : 1 });

    private CreatorBalanceEntry Entry(int creatorId, CreatorBalanceEntryType type, long amount, DateTime at,
        CreatorEarningPeriod? period = null) =>
        _store.Seed(new CreatorBalanceEntry
        {
            Id = _nextId++, CreatorUserId = creatorId, Type = type, AmountVnd = amount, CreatedAt = at,
            EarningPeriodId = period?.Id, TransferredOn = type == CreatorBalanceEntryType.Payout ? at : null
        });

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

        Assert.Equal(new[] { "Reading", "Creative", "AddOn", "CreatorMonthly", "CreatorPack" }, result.ByPlanType.Select(row => row.Key));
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

    [Fact]
    public async Task Transactions_ListPaidInWindowNewestFirst_FollowingPlanFilter()
    {
        var older = Transaction(3, MidPeriod, payer: 1);
        var newest = Transaction(3, To.AddHours(23), payer: 2);
        Transaction(2, MidPeriod);
        Transaction(3, MidPeriod, status: PaymentStatus.Pending);
        Transaction(3, From.AddSeconds(-1));
        Transaction(3, To.AddDays(1));
        var query = Query();
        query.PlanIds = [3];

        var result = await _sut.GetRevenueAsync(query);

        Assert.Equal([newest.Id, older.Id], result.Transactions.Items.Select(item => item.Id));
        Assert.Equal(result.Summary["paidTransactions"].Value, result.Transactions.TotalCount);
        Assert.Equal(result.Summary["revenue"].Value, result.Transactions.Items.Sum(item => item.AmountVnd));
        var row = result.Transactions.Items[0];
        Assert.Equal((newest.PaidAt, "Gói Sáng tạo", "Creative", 99000), (row.PaidAt, row.PlanName, row.PlanType, row.AmountVnd));
    }

    [Fact]
    public async Task Transactions_KeepsNewest100ButCountsAll()
    {
        for (var i = 0; i < 101; i++) Transaction(2, From.AddMinutes(i));

        var transactions = (await _sut.GetRevenueAsync(Query())).Transactions;

        Assert.Equal(101, transactions.TotalCount);
        Assert.Equal(100, transactions.Items.Count);
        Assert.DoesNotContain(transactions.Items, item => item.PaidAt == From);
    }

    [Fact]
    public async Task Transactions_PayerNames_OnlyWhenRequested()
    {
        _store.Seed(new UserAccount { Id = 1, Username = "lan", FullName = "Nguyễn Lan" });
        _store.Seed(new UserAccount { Id = 2, Username = "minh", FullName = " ", IsDeleted = true });
        Transaction(2, MidPeriod, payer: 1);
        Transaction(2, MidPeriod.AddDays(1), payer: 2);

        var hidden = (await _sut.GetRevenueAsync(Query())).Transactions;
        var visible = (await _sut.GetRevenueAsync(Query(), includePayers: true)).Transactions;

        Assert.False(hidden.PayersVisible);
        Assert.All(hidden.Items, item => Assert.Null(item.PayerName));
        Assert.True(visible.PayersVisible);
        Assert.Equal(["minh", "Nguyễn Lan"], visible.Items.Select(item => item.PayerName));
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
