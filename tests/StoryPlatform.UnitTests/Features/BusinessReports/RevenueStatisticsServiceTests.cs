using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.BusinessReports;

public class RevenueStatisticsServiceTests
{
    private const int ReadingPlanId = 2;
    private const int CreativePlanId = 3;
    private const int AddOnPlanId = 4;

    // Kỳ báo cáo tính trọn ngày, gồm cả ngày kết thúc: 01/11 00:00 → hết ngày 30/11 (UTC).
    private static readonly DateTime PeriodStart = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime PeriodEnd = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MidPeriod = new(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _store = new();
    private readonly RevenueStatisticsService _sut;
    private int _nextId = 1;
    private int _nextCycleId = 1;

    private static DateTime Utc(int year, int month, int day, int hour = 0) =>
        new(year, month, day, hour, 0, 0, DateTimeKind.Utc);

    private void Cycle(PaymentTransaction payment, DateTime startAt, DateTime endAt, SubscriptionStatus status = SubscriptionStatus.Active) =>
        _store.Seed(new UserSubscription
        {
            Id = _nextCycleId++, UserId = payment.PayerUserId, PlanId = payment.PlanId,
            PaymentId = payment.Id, StartAt = startAt, EndAt = endAt, Status = status
        });

    private void ClosedPeriod(DateTime start, DateTime end, CreatorFundBasis basis) =>
        _store.Seed(new CreatorEarningPeriod { PeriodStart = start, PeriodEnd = end, FundBasis = basis });

    public RevenueStatisticsServiceTests()
    {
        _store.Seed(new SubscriptionPlan { Id = 1, Name = "Personal", PlanType = PlanType.Legacy, PriceVnd = 49000, AiCredits = 50, IsActive = false });
        _store.Seed(new SubscriptionPlan { Id = ReadingPlanId, Name = "Gói Đọc", PlanType = PlanType.Reading, PriceVnd = 49000, AiCredits = 0 });
        _store.Seed(new SubscriptionPlan { Id = CreativePlanId, Name = "Gói Sáng tạo", PlanType = PlanType.Creative, PriceVnd = 99000, AiCredits = 4 });
        _store.Seed(new SubscriptionPlan { Id = AddOnPlanId, Name = "Add-on", PlanType = PlanType.AddOn, PriceVnd = 29000, AiCredits = 2 });
        _sut = new RevenueStatisticsService(_store);
    }

    private PaymentTransaction Paid(int planId, int payerUserId, DateTime paidAt, int? amount = null) =>
        Transaction(planId, payerUserId, PaymentStatus.Paid, createdAt: paidAt.AddMinutes(-3), paidAt, amount);

    private PaymentTransaction Transaction(
        int planId, int payerUserId, PaymentStatus status, DateTime createdAt, DateTime? paidAt = null, int? amount = null)
    {
        var id = _nextId++;
        return _store.Seed(new PaymentTransaction
        {
            Id = id,
            PlanId = planId,
            PayerUserId = payerUserId,
            TransactionCode = $"SEPAYREV{id:D7}",
            Amount = amount ?? _store.Items<SubscriptionPlan>().Single(plan => plan.Id == planId).PriceVnd,
            Status = status,
            CreatedAt = createdAt,
            PaidAt = paidAt,
            ExpiresAt = createdAt.AddMinutes(15)
        });
    }

    private void MarkedPaidByAdmin(PaymentTransaction transaction) => _store.Seed(new AuditLog
    {
        ActorUserId = 9, Action = "PaymentMarkedPaidManually", EntityType = nameof(PaymentTransaction),
        EntityId = transaction.Id, OccurredAt = transaction.PaidAt ?? MidPeriod
    });

    private void Lot(CreditSource source, int total, DateTime createdAt) => _store.Seed(new CreditLot
    {
        UserId = 1, Source = source, Total = total, Remaining = total, CreatedAt = createdAt
    });

    private void Usage(int amount, CreditUsageReason reason, DateTime createdAt) => _store.Seed(new CreditUsage
    {
        UserId = 1, LotId = 1, Amount = amount, Reason = reason, CreatedAt = createdAt
    });

    [Fact]
    public async Task GetAsync_CountsOnlyPaidTransactionsByPaidAtUsingStoredAmount()
    {
        Paid(ReadingPlanId, 1, MidPeriod);
        Paid(CreativePlanId, 1, MidPeriod.AddDays(2));
        Paid(CreativePlanId, 2, PeriodStart);                              // đúng 00:00 ngày đầu kỳ
        Paid(CreativePlanId, 4, PeriodEnd.AddHours(23).AddMinutes(30));    // cuối ngày cuối kỳ: vẫn thuộc kỳ
        Paid(AddOnPlanId, 3, MidPeriod);
        Paid(CreativePlanId, 5, PeriodStart.AddSeconds(-1));               // ngay trước kỳ
        Paid(CreativePlanId, 5, PeriodEnd.AddDays(1));                     // 00:00 ngày sau kỳ
        Transaction(CreativePlanId, 6, PaymentStatus.MismatchAmount, MidPeriod);
        Transaction(CreativePlanId, 6, PaymentStatus.Pending, MidPeriod);
        Transaction(CreativePlanId, 6, PaymentStatus.Expired, MidPeriod);
        // Tạo trong kỳ nhưng trả sau kỳ: không tính vào doanh thu của kỳ này.
        Transaction(ReadingPlanId, 7, PaymentStatus.Paid, createdAt: PeriodEnd, paidAt: PeriodEnd.AddDays(3));

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((375000L, 5), (result.TotalRevenueVnd, result.PaidTransactionCount));
        Assert.Equal((PeriodStart, PeriodEnd), (result.PeriodStart, result.PeriodEnd));
    }

    [Fact]
    public async Task GetAsync_UsesAmountStoredOnTransaction_NotTheCurrentPlanPrice()
    {
        Paid(CreativePlanId, 1, MidPeriod);
        _store.Items<SubscriptionPlan>().Single(plan => plan.Id == CreativePlanId).PriceVnd = 120000;

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal(99000L, result.TotalRevenueVnd);
    }

    [Fact]
    public async Task GetAsync_CountsTransactionsByStatus()
    {
        Paid(ReadingPlanId, 1, MidPeriod);
        Paid(CreativePlanId, 2, MidPeriod);
        Transaction(CreativePlanId, 3, PaymentStatus.Pending, MidPeriod);
        Transaction(CreativePlanId, 3, PaymentStatus.Expired, MidPeriod);
        Transaction(AddOnPlanId, 3, PaymentStatus.Expired, PeriodEnd.AddHours(20));
        Transaction(CreativePlanId, 4, PaymentStatus.MismatchAmount, MidPeriod);
        Transaction(CreativePlanId, 5, PaymentStatus.Pending, PeriodStart.AddDays(-2));   // tạo trước kỳ
        Transaction(CreativePlanId, 5, PaymentStatus.Expired, PeriodEnd.AddDays(1));      // tạo sau kỳ

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal(
            (2, 1, 2, 1),
            (result.TransactionsByStatus.Paid, result.TransactionsByStatus.Pending,
                result.TransactionsByStatus.Expired, result.TransactionsByStatus.MismatchAmount));
    }

    [Fact]
    public async Task GetAsync_BreaksRevenueDownByPlanAndPlanType()
    {
        Paid(ReadingPlanId, 1, MidPeriod);
        Paid(CreativePlanId, 2, MidPeriod);
        Paid(CreativePlanId, 3, MidPeriod, amount: 120000);   // mua sau khi gói đổi giá
        Paid(AddOnPlanId, 2, MidPeriod);
        _store.Seed(new SubscriptionPlan { Id = 5, Name = "Gói Sáng tạo Tết", PlanType = PlanType.Creative, PriceVnd = 79000, AiCredits = 4 });
        Paid(5, 4, MidPeriod);

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal(
            ["2:Gói Đọc:Reading:1:49000", "3:Gói Sáng tạo:Creative:2:219000", "4:Add-on:AddOn:1:29000", "5:Gói Sáng tạo Tết:Creative:1:79000"],
            result.RevenueByPlan.Select(row => $"{row.PlanId}:{row.PlanName}:{row.PlanType}:{row.TransactionCount}:{row.RevenueVnd}"));
        Assert.Equal(
            ["Reading:1:49000", "Creative:3:298000", "AddOn:1:29000", "CreatorMonthly:0:0", "CreatorPack:0:0"],
            result.RevenueByPlanType.Select(row => $"{row.PlanType}:{row.TransactionCount}:{row.RevenueVnd}"));
    }

    [Fact]
    public async Task GetAsync_LegacyPlanRevenue_IsListedUnderItsOwnType()
    {
        Paid(1, 1, MidPeriod);

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Contains(result.RevenueByPlanType, row => row.PlanType == "Legacy" && row.RevenueVnd == 49000);
        Assert.Equal(0L, result.CreatorFundVnd);
    }

    [Fact]
    public async Task GetAsync_CountsBuyingAndRepeatBuyingParents()
    {
        Paid(ReadingPlanId, 1, MidPeriod);
        Paid(AddOnPlanId, 1, MidPeriod.AddDays(1));           // phụ huynh 1: hai lần trong kỳ
        Paid(ReadingPlanId, 2, PeriodStart.AddDays(-20));     // phụ huynh 2: một lần trước kỳ
        Paid(ReadingPlanId, 2, MidPeriod);                    //              và một lần trong kỳ
        Paid(CreativePlanId, 3, MidPeriod);                   // phụ huynh 3: lần đầu
        Paid(CreativePlanId, 3, PeriodEnd.AddDays(5));        //              lần hai sau kỳ: chưa tính là mua lại
        Paid(CreativePlanId, 4, PeriodStart.AddDays(-40));    // phụ huynh 4: chỉ mua trước kỳ
        Paid(CreativePlanId, 4, PeriodStart.AddDays(-10));
        Transaction(CreativePlanId, 5, PaymentStatus.Pending, MidPeriod);   // chưa trả thì không phải người mua

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((3, 2), (result.BuyingParents, result.RepeatBuyingParents));
    }

    [Fact]
    public async Task GetAsync_AdminMarkedPaid_IsIncludedInRevenueAndCountedSeparately()
    {
        Paid(CreativePlanId, 1, MidPeriod);
        MarkedPaidByAdmin(Paid(AddOnPlanId, 2, MidPeriod));
        MarkedPaidByAdmin(Paid(ReadingPlanId, 3, PeriodStart.AddDays(-3)));   // xác nhận tay nhưng ngoài kỳ

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal(128000L, result.TotalRevenueVnd);
        Assert.Equal((1, 29000L), (result.ManuallyMarkedPaidCount, result.ManuallyMarkedPaidRevenueVnd));
    }

    [Fact]
    public async Task GetAsync_ReportsCreditsGrantedAndUsedInThePeriod()
    {
        Lot(CreditSource.Cycle, 4, MidPeriod);
        Lot(CreditSource.Cycle, 4, MidPeriod.AddDays(3));
        Lot(CreditSource.AddOn, 2, MidPeriod);
        Lot(CreditSource.Trial, 1, PeriodStart);
        Lot(CreditSource.AdminAdjust, 3, PeriodEnd.AddHours(22));
        Lot(CreditSource.Cycle, 4, PeriodStart.AddDays(-1));
        Lot(CreditSource.Cycle, 4, PeriodEnd.AddDays(1));
        Lot(CreditSource.RefundGrace, 1, MidPeriod); // Lượt trả lại, đã tính ở lô gốc.
        Usage(1, CreditUsageReason.StoryRequest, MidPeriod);
        Usage(1, CreditUsageReason.StoryRequest, PeriodEnd.AddHours(23));
        Usage(2, CreditUsageReason.AdminDeduction, MidPeriod);
        Usage(1, CreditUsageReason.StoryRequest, PeriodStart.AddMinutes(-1));
        Usage(1, CreditUsageReason.StoryRequest, PeriodEnd.AddDays(1));

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((14, 4), (result.CreditsGranted, result.CreditsUsed));
        Assert.Equal(
            ["Trial:1", "Cycle:8", "AddOn:2", "AdminAdjust:3"],
            result.CreditsGrantedBySource.Select(row => $"{row.Source}:{row.Credits}"));
    }

    [Theory]
    [InlineData(49000, 99000, 24600)]   // 14.700 + 9.900
    [InlineData(33333, 0, 9999)]        // 9.999,9 làm tròn xuống
    [InlineData(0, 11111, 1111)]        // 1.111,1 làm tròn xuống
    [InlineData(0, 0, 0)]
    public async Task GetAsync_CreatorFund_Is30PercentOfReadingPlus10PercentOfCreative_RoundedDown(
        int readingAmount, int creativeAmount, long expectedFund)
    {
        if (readingAmount > 0) Cycle(Paid(ReadingPlanId, 1, MidPeriod, readingAmount), PeriodStart, PeriodEnd.AddDays(1));
        if (creativeAmount > 0) Cycle(Paid(CreativePlanId, 2, MidPeriod, creativeAmount), PeriodStart, PeriodEnd.AddDays(1));
        Paid(AddOnPlanId, 3, MidPeriod);                                    // Add-on không vào quỹ
        Transaction(ReadingPlanId, 4, PaymentStatus.MismatchAmount, MidPeriod);   // lệch tiền không vào quỹ

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal(expectedFund, result.CreatorFundVnd);
        Assert.Equal((0.30m, 0.10m), (result.ReadingFundRate, result.CreativeFundRate));
    }

    [Fact]
    public async Task GetAsync_CreatorPackRevenue_IsReportedButNotCountedAsParentsBuyingOrInTheCreatorFund()
    {
        _store.Seed(new SubscriptionPlan { Id = 5, Name = "Gói nhà sáng tạo", PlanType = PlanType.CreatorPack, Audience = PlanAudience.Creator, PriceVnd = 99000, AiCredits = 6, SubmitCredits = 20 });
        Cycle(Paid(ReadingPlanId, 1, MidPeriod), PeriodStart, PeriodEnd.AddDays(1));
        Paid(5, 50, MidPeriod);
        Paid(5, 50, MidPeriod.AddDays(1));

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((247000L, 3), (result.TotalRevenueVnd, result.PaidTransactionCount));
        Assert.Contains(result.RevenueByPlanType, row => row.PlanType == "CreatorPack" && row.TransactionCount == 2 && row.RevenueVnd == 198000);
        Assert.Equal((1, 0), (result.BuyingParents, result.RepeatBuyingParents));
        Assert.Equal(14700L, result.CreatorFundVnd);
    }

    [Fact]
    public async Task GetAsync_CreditsGrantedAndUsed_CountAiCreditsOnly()
    {
        Lot(CreditSource.CreatorMonthly, 2, MidPeriod);
        _store.Seed(new CreditLot { UserId = 50, CreditType = CreditType.Submit, Source = CreditSource.CreatorMonthly, Total = 5, Remaining = 5, CreatedAt = MidPeriod });
        Usage(1, CreditUsageReason.StoryRequest, MidPeriod);
        Usage(1, CreditUsageReason.PublicSubmission, MidPeriod);

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((2, 1), (result.CreditsGranted, result.CreditsUsed));
    }

    [Fact]
    public async Task GetAsync_EmptyPeriod_ReturnsZeroesWithEveryPlanTypeListed()
    {
        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((0L, 0, 0, 0, 0, 0, 0L), (
            result.TotalRevenueVnd, result.PaidTransactionCount, result.BuyingParents, result.RepeatBuyingParents,
            result.CreditsGranted, result.CreditsUsed, result.CreatorFundVnd));
        Assert.Empty(result.RevenueByPlan);
        Assert.Equal(
            ["Reading:0:0", "Creative:0:0", "AddOn:0:0", "CreatorMonthly:0:0", "CreatorPack:0:0"],
            result.RevenueByPlanType.Select(row => $"{row.PlanType}:{row.TransactionCount}:{row.RevenueVnd}"));
    }

    [Fact]
    public async Task GetAsync_SingleDayPeriod_CoversThatWholeDay()
    {
        Paid(ReadingPlanId, 1, MidPeriod.Date.AddHours(23));
        Paid(ReadingPlanId, 2, MidPeriod.Date.AddDays(1));

        var result = await _sut.GetAsync(MidPeriod, MidPeriod);

        Assert.Equal(1, result.PaidTransactionCount);
    }

    [Fact]
    public async Task GetAsync_PeriodEndBeforeStart_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetAsync(PeriodEnd, PeriodStart));
    }

    [Fact]
    public async Task GetAsync_UsesConfiguredFundRates()
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 20, CreativeFundPercent = 5 });
        Cycle(Paid(ReadingPlanId, 1, MidPeriod, 100000), PeriodStart, PeriodEnd.AddDays(1));
        Cycle(Paid(CreativePlanId, 2, MidPeriod, 100000), PeriodStart, PeriodEnd.AddDays(1));

        var result = await new RevenueStatisticsService(_store, new PlanSettingsProvider(_store)).GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((25000L, 0.20m, 0.05m), (result.CreatorFundVnd, result.ReadingFundRate, result.CreativeFundRate));
    }

    [Fact]
    public async Task CreatorFund_CycleInsidePeriod_CountsWholeShare()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 1));
        Cycle(payment, Utc(2026, 11, 1), Utc(2026, 12, 1));
        Assert.Equal(14700L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_CycleSpanningTwoPeriods_SplitsByTime()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 25));
        Cycle(payment, Utc(2026, 11, 25), Utc(2026, 12, 25));
        var november = await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30));
        var december = await _sut.GetAsync(Utc(2026, 12, 1), Utc(2026, 12, 31));
        Assert.Equal((2940L, 49000L), (november.CreatorFundVnd, november.TotalRevenueVnd));
        Assert.Equal((11760L, 0L), (december.CreatorFundVnd, december.TotalRevenueVnd));
    }

    [Fact]
    public async Task CreatorFund_SumsExactSharesAndRoundsDownOnce()
    {
        var a = Paid(ReadingPlanId, 1, Utc(2026, 11, 25)); Cycle(a, Utc(2026, 11, 25), Utc(2026, 12, 25));
        var b = Paid(CreativePlanId, 2, Utc(2026, 11, 10)); Cycle(b, Utc(2026, 11, 10), Utc(2026, 12, 10));
        var c = Paid(ReadingPlanId, 3, Utc(2026, 12, 5)); Cycle(c, Utc(2026, 12, 5), Utc(2027, 1, 5));
        Assert.Equal(27533L, (await _sut.GetAsync(Utc(2026, 12, 1), Utc(2026, 12, 31))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_PeriodWithReadsButNoPaymentsInPeriod_IsNotZero()
    {
        var a = Paid(ReadingPlanId, 1, Utc(2026, 11, 25)); Cycle(a, Utc(2026, 11, 25), Utc(2026, 12, 25));
        var b = Paid(CreativePlanId, 2, Utc(2026, 11, 10)); Cycle(b, Utc(2026, 11, 10), Utc(2026, 12, 10));
        Assert.Equal(6560L, (await _sut.GetAsync(Utc(2026, 12, 1), Utc(2026, 12, 8))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_EarlyRenewal_CountsInTheCycleMonths()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 20));
        Cycle(payment, Utc(2026, 12, 25), Utc(2027, 1, 25), SubscriptionStatus.Scheduled);
        Assert.Equal(0L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
        Assert.Equal(3319L, (await _sut.GetAsync(Utc(2026, 12, 1), Utc(2026, 12, 31))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_SupersededCycle_KeepsOriginalDates()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 10, 20));
        Cycle(payment, Utc(2026, 11, 1), Utc(2026, 12, 1), SubscriptionStatus.Superseded);
        Assert.Equal(14700L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_PaidWithoutSubscriptionRow_UsesOneMonthFromPaidAt()
    {
        Paid(ReadingPlanId, 1, Utc(2026, 11, 16));
        Assert.Equal(7350L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
    }

    [Fact]
    public async Task Calculator_PaymentInsideClosedPaidAtPeriod_StaysAtPaidAt()
    {
        ClosedPeriod(Utc(2026, 11, 1), Utc(2026, 11, 30), CreatorFundBasis.PaidAt);
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 25)); Cycle(payment, Utc(2026, 11, 25), Utc(2026, 12, 25));
        Assert.Equal(14700L, await CalculateFund(Utc(2026, 11, 1), Utc(2026, 12, 1)));
        Assert.Equal(0L, await CalculateFund(Utc(2026, 12, 1), Utc(2027, 1, 1)));
    }

    [Fact]
    public async Task Calculator_SubRangeOfClosedPaidAtPeriod_KeepsPaymentOnPaidAtDay()
    {
        ClosedPeriod(Utc(2026, 11, 1), Utc(2026, 11, 30), CreatorFundBasis.PaidAt);
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 17, 9)); Cycle(payment, Utc(2026, 11, 17, 9), Utc(2026, 12, 17, 9));
        Assert.Equal(14700L, await CalculateFund(Utc(2026, 11, 15), Utc(2026, 11, 21)));
        Assert.Equal(0L, await CalculateFund(Utc(2026, 11, 21), Utc(2026, 12, 1)));
    }

    [Fact]
    public async Task Calculator_PaymentInsideClosedCycleDaysPeriod_StillSplitsByTime()
    {
        ClosedPeriod(Utc(2026, 11, 1), Utc(2026, 11, 30), CreatorFundBasis.CycleDays);
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 25)); Cycle(payment, Utc(2026, 11, 25), Utc(2026, 12, 25));
        Assert.Equal(2940L, await CalculateFund(Utc(2026, 11, 1), Utc(2026, 12, 1)));
        Assert.Equal(11760L, await CalculateFund(Utc(2026, 12, 1), Utc(2027, 1, 1)));
    }

    private Task<long> CalculateFund(DateTime from, DateTime toExclusive) =>
        CreatorFundCalculator.CalculateAsync(_store, new PlanSettings(),
            _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id), from, toExclusive, includePlan: null);

    [Fact]
    public async Task CreatorFund_CalculateMany_MatchesCalculateForEachWindow()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 25));
        Cycle(payment, Utc(2026, 11, 25), Utc(2026, 12, 25));
        ClosedPeriod(Utc(2026, 11, 1), Utc(2026, 11, 30), CreatorFundBasis.PaidAt);
        var plans = _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id);
        var windows = new[]
        {
            (Utc(2026, 11, 25), Utc(2026, 11, 26)),
            (Utc(2026, 11, 23), Utc(2026, 11, 30)),
            (Utc(2026, 11, 1), Utc(2026, 12, 1)),
            (Utc(2026, 12, 1), Utc(2027, 1, 1))
        };

        var actual = await CreatorFundCalculator.CalculateManyAsync(
            _store, new PlanSettings(), plans, windows);

        var expected = new List<long>();
        foreach (var (from, toExclusive) in windows)
            expected.Add(await CreatorFundCalculator.CalculateAsync(_store, new PlanSettings(), plans, from, toExclusive));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task CalculateWithClosedPeriods_ManyWindows_MatchesSingleWindow()
    {
        _store.Seed(new CreatorEarningPeriod { PeriodStart = Utc(2026, 11, 16), PeriodEnd = Utc(2026, 11, 30), CreatorFundVnd = 50_000 });
        _store.Seed(new CreatorEarningPeriod { PeriodStart = Utc(2026, 11, 1), PeriodEnd = Utc(2026, 11, 15), CreatorFundVnd = 30_000 });
        _store.Seed(new CreatorEarningPeriod { PeriodStart = Utc(2026, 12, 1), PeriodEnd = Utc(2026, 12, 31), CreatorFundVnd = 999_999, IsDeleted = true });
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 25));
        Cycle(payment, Utc(2026, 11, 25), Utc(2026, 12, 25));
        var plans = _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id);
        (DateTime, DateTime)[] windows =
        [
            (Utc(2026, 11, 10), Utc(2026, 11, 20)),
            (Utc(2026, 11, 25), Utc(2026, 12, 5)),
            (Utc(2026, 11, 1), Utc(2026, 12, 1)),
            (Utc(2026, 12, 1), Utc(2027, 1, 1))
        ];

        var actual = await CreatorFundCalculator.CalculateWithClosedPeriodsAsync(_store, new PlanSettings(), plans, windows);

        var december = await CreatorFundCalculator.CalculateAsync(
            _store, new PlanSettings(), plans, Utc(2026, 12, 1), Utc(2027, 1, 1));
        var firstDecemberDays = await CreatorFundCalculator.CalculateAsync(
            _store, new PlanSettings(), plans, Utc(2026, 12, 1), Utc(2026, 12, 5));
        // 10–15/11 là 6/15 kỳ đầu, 16–19/11 là 4/15 kỳ sau; 25–30/11 là 6/15 kỳ sau.
        Assert.Equal(new[] { 12_000L + 13_333L, 20_000L + firstDecemberDays, 80_000L, december }, actual);
        Assert.True(december > 0);
        foreach (var (window, index) in windows.Select((window, index) => (window, index)))
        {
            Assert.Equal(actual[index], Assert.Single(await CreatorFundCalculator.CalculateWithClosedPeriodsAsync(
                _store, new PlanSettings(), plans, [window])));
        }
    }

    [Fact]
    public async Task CreatorFund_ExcludesNonFundPlansAndUnpaid()
    {
        _store.Seed(new SubscriptionPlan { Id = 5, Name = "Creator", PlanType = PlanType.CreatorPack, PriceVnd = 99000 });
        var addon = Paid(AddOnPlanId, 1, Utc(2026, 11, 5)); Cycle(addon, Utc(2026, 11, 1), Utc(2026, 12, 1));
        var creator = Paid(5, 2, Utc(2026, 11, 5)); Cycle(creator, Utc(2026, 11, 1), Utc(2026, 12, 1));
        var unpaid = Transaction(ReadingPlanId, 3, PaymentStatus.MismatchAmount, Utc(2026, 11, 5)); Cycle(unpaid, Utc(2026, 11, 1), Utc(2026, 12, 1));
        Assert.Equal(0L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_UsesConfiguredRates()
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 20, CreativeFundPercent = 5 });
        var reading = Paid(ReadingPlanId, 1, Utc(2026, 11, 1), 100000); Cycle(reading, Utc(2026, 11, 1), Utc(2026, 12, 1));
        var creative = Paid(CreativePlanId, 2, Utc(2026, 11, 1), 100000); Cycle(creative, Utc(2026, 11, 1), Utc(2026, 12, 1));
        var result = await new RevenueStatisticsService(_store, new PlanSettingsProvider(_store)).GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30));
        Assert.Equal(25000L, result.CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_InvalidCycle_IsIgnored()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 10)); Cycle(payment, Utc(2026, 11, 10), Utc(2026, 11, 10));
        Assert.Equal(0L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_SingleDayPeriod_GetsOneDayOfTheCycle()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 1)); Cycle(payment, Utc(2026, 11, 1), Utc(2026, 12, 1));
        Assert.Equal(490L, (await _sut.GetAsync(Utc(2026, 11, 10), Utc(2026, 11, 10))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_DuplicateSubscriptionRows_CountsPaymentOnce()
    {
        var payment = Paid(ReadingPlanId, 1, Utc(2026, 11, 1));
        Cycle(payment, Utc(2026, 11, 1), Utc(2026, 12, 1));
        Cycle(payment, Utc(2026, 11, 1), Utc(2026, 12, 1));
        Assert.Equal(14700L, (await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30))).CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_FullyClosedPeriod_UsesStoredFund_EvenAfterRateChange()
    {
        ClosedPeriod(Utc(2026, 11, 1), Utc(2026, 11, 30), CreatorFundBasis.CycleDays);
        _store.Items<CreatorEarningPeriod>().Single().CreatorFundVnd = 88500;
        var payment = Paid(CreativePlanId, 1, Utc(2026, 11, 15), 297000);
        Cycle(payment, Utc(2026, 11, 1), Utc(2026, 12, 1));
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, CreativeFundPercent = 20 });

        var result = await new RevenueStatisticsService(_store, new PlanSettingsProvider(_store))
            .GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30));

        Assert.Equal(88500L, result.CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_PartlyClosedPeriod_ProratesStoredFundByDays()
    {
        var period = _store.Seed(new CreatorEarningPeriod
        {
            PeriodStart = Utc(2026, 11, 8), PeriodEnd = Utc(2026, 12, 7), CreatorFundVnd = 3000
        });

        var result = await _sut.GetAsync(Utc(2026, 12, 1), Utc(2026, 12, 31));

        Assert.Equal(700L, result.CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_TwoClosedPeriodsInRange_AddsBothStoredFunds()
    {
        // Seed ngược thứ tự thời gian: dịch vụ phải xếp theo ngày bắt đầu kỳ.
        _store.Seed(new CreatorEarningPeriod { PeriodStart = Utc(2026, 11, 16), PeriodEnd = Utc(2026, 11, 30), CreatorFundVnd = 50_000 });
        _store.Seed(new CreatorEarningPeriod { PeriodStart = Utc(2026, 11, 1), PeriodEnd = Utc(2026, 11, 15), CreatorFundVnd = 30_000 });

        var result = await _sut.GetAsync(Utc(2026, 11, 1), Utc(2026, 11, 30));

        Assert.Equal(80_000L, result.CreatorFundVnd);
    }

    [Fact]
    public async Task CreatorFund_MixedRange_AddsCalculatedUnclosedDays()
    {
        var period = _store.Seed(new CreatorEarningPeriod
        {
            PeriodStart = Utc(2026, 11, 1), PeriodEnd = Utc(2026, 11, 30), CreatorFundVnd = 88500
        });
        var october = Paid(ReadingPlanId, 1, Utc(2026, 10, 5));
        Cycle(october, Utc(2026, 10, 1), Utc(2026, 11, 1));
        var december = Paid(CreativePlanId, 2, Utc(2026, 12, 5));
        Cycle(december, Utc(2026, 12, 1), Utc(2027, 1, 1));
        var plans = _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id);
        var expectedOctober = await CreatorFundCalculator.CalculateAsync(_store, new PlanSettings(), plans,
            Utc(2026, 10, 1), Utc(2026, 11, 1), includePlan: null);
        var expectedDecember = await CreatorFundCalculator.CalculateAsync(_store, new PlanSettings(), plans,
            Utc(2026, 12, 1), Utc(2027, 1, 1), includePlan: null);

        var result = await _sut.GetAsync(Utc(2026, 10, 1), Utc(2026, 12, 31));

        Assert.Equal(88500L + expectedOctober + expectedDecember, result.CreatorFundVnd);
    }

    [Fact]
    public async Task GetAsync_MissingPeriod_ThrowsBadRequestInsteadOfOutOfRange()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetAsync(default, default));

        Assert.Equal(ReportPeriodTests.InvalidPeriodMessage, error.Message);
    }

    // ---------- Bộ gói tháng 2026-12-25 ----------

    private PaymentTransaction PaidReadingAddOn(DateTime paidAt, int? fundPercent)
    {
        _store.Seed(new SubscriptionPlan { Id = 9, Name = "Thêm lượt đọc", PlanType = PlanType.AddOn, PriceVnd = 19000, AddOnLibraryStories = 20 });
        var payment = Paid(9, 1, paidAt);
        payment.AddOnFundPercent = fundPercent;
        return payment;
    }

    private Task<long> FundAsync(DateTime from, DateTime toExclusive) => CreatorFundCalculator.CalculateAsync(
        _store, new PlanSettings { ReadingFundPercent = 30, CreativeFundPercent = 20 },
        _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id), from, toExclusive);

    [Fact]
    public async Task CreatorFund_ReadingAddOn_CountsWholeShareOnPaidDate()
    {
        var payment = PaidReadingAddOn(Utc(2026, 11, 28), 30);
        _store.Seed(new UserAddOn { UserId = 1, PaymentId = payment.Id, LibraryStories = 20, StartAt = Utc(2026, 11, 28), ExpiresAt = Utc(2027, 1, 10) });

        Assert.Equal((5700L, 0L),
            (await FundAsync(Utc(2026, 11, 1), Utc(2026, 12, 1)), await FundAsync(Utc(2026, 12, 1), Utc(2027, 1, 1))));
    }

    [Fact]
    public async Task CreatorFund_AddOnWithoutPercent_IsExcluded()
    {
        PaidReadingAddOn(MidPeriod, null);

        Assert.Equal(0L, await FundAsync(Utc(2026, 11, 1), Utc(2026, 12, 1)));
    }

    [Fact]
    public async Task CreatorFund_CreatorMonthly_IsExcluded_FamilyPlanUsesReadingRate()
    {
        _store.Seed(new SubscriptionPlan { Id = 6, Name = "Gói Đọc Gia đình", PlanType = PlanType.Reading, PriceVnd = 89000 });
        _store.Seed(new SubscriptionPlan { Id = 7, Name = "Gói Creator", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator, PriceVnd = 129000 });
        Cycle(Paid(7, 5, Utc(2026, 11, 1)), Utc(2026, 11, 1), Utc(2026, 12, 1));
        Cycle(Paid(6, 1, Utc(2026, 11, 1)), Utc(2026, 11, 1), Utc(2026, 12, 1));

        Assert.Equal(26700L, await FundAsync(Utc(2026, 11, 1), Utc(2026, 12, 1)));
    }

    private PaymentTransaction PaidCycle(int planId, int amount, int? cyclePercent, DateTime startAt, DateTime endAt)
    {
        var payment = Paid(planId, 1, startAt, amount);
        payment.CycleFundPercent = cyclePercent;
        Cycle(payment, startAt, endAt);
        return payment;
    }

    private Task<long> FundAtRatesAsync(int reading, int creative, DateTime from, DateTime toExclusive) => CreatorFundCalculator.CalculateAsync(
        _store, new PlanSettings { ReadingFundPercent = reading, CreativeFundPercent = creative },
        _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id), from, toExclusive);

    [Theory]
    [InlineData(CreativePlanId, 20, 20000)]
    [InlineData(ReadingPlanId, 30, 30000)]
    [InlineData(CreativePlanId, 0, 0)]
    [InlineData(ReadingPlanId, 0, 0)]
    [InlineData(CreativePlanId, null, 15000)]
    [InlineData(ReadingPlanId, null, 25000)]
    public async Task CreatorFund_MonthlyPlan_UsesSnapshotRate_OrConfiguredRateWhenMissing(int planId, int? cyclePercent, long expected)
    {
        PaidCycle(planId, 100000, cyclePercent, Utc(2026, 11, 1), Utc(2026, 12, 1));

        Assert.Equal(expected, await FundAtRatesAsync(25, 15, Utc(2026, 11, 1), Utc(2026, 12, 1)));
    }

    [Fact]
    public async Task CreatorFund_CycleSpanningTwoPeriods_IsUnchangedAfterRateChange()
    {
        // 31 ngày: 12 ngày trong tháng 12, 19 ngày trong tháng 1.
        PaidCycle(CreativePlanId, 149000, 20, Utc(2026, 12, 20), Utc(2027, 1, 20));

        Assert.Equal((11535L, 18264L, 29800L),
            (await FundAtRatesAsync(30, 15, Utc(2026, 12, 1), Utc(2027, 1, 1)),
             await FundAtRatesAsync(30, 15, Utc(2027, 1, 1), Utc(2027, 2, 1)),
             await FundAtRatesAsync(30, 15, Utc(2026, 12, 1), Utc(2027, 2, 1))));
    }

    [Fact]
    public async Task CreatorFund_SnapshotRate_AppliesWithoutCycleRow_AndInPaidAtPeriods()
    {
        var october = Paid(CreativePlanId, 1, Utc(2026, 10, 10), 100000);
        october.CycleFundPercent = 20;
        var november = Paid(CreativePlanId, 2, Utc(2026, 11, 1), 100000);
        november.CycleFundPercent = 20;
        ClosedPeriod(Utc(2026, 10, 1), Utc(2026, 10, 31), CreatorFundBasis.PaidAt);

        Assert.Equal((20000L, 20000L),
            (await FundAtRatesAsync(30, 15, Utc(2026, 10, 1), Utc(2026, 11, 1)),
             await FundAtRatesAsync(30, 15, Utc(2026, 11, 1), Utc(2026, 12, 1))));
    }

    [Fact]
    public async Task CreatorFund_ByPlan_AddsEachTransactionAtItsOwnRate()
    {
        PaidCycle(CreativePlanId, 100000, 20, Utc(2026, 11, 1), Utc(2026, 12, 1));
        PaidCycle(CreativePlanId, 100000, 15, Utc(2026, 11, 1), Utc(2026, 12, 1));

        var byPlan = await CreatorFundCalculator.CalculateByPlanAsync(
            _store, new PlanSettings { ReadingFundPercent = 30, CreativeFundPercent = 10 },
            _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id), (Utc(2026, 11, 1), Utc(2026, 12, 1)));

        Assert.Equal(35000L, byPlan[CreativePlanId]);
    }

    [Fact]
    public async Task CreatorFund_ByPlan_IncludesReadingAddOn()
    {
        PaidReadingAddOn(MidPeriod, 30);

        var byPlan = await CreatorFundCalculator.CalculateByPlanAsync(
            _store, new PlanSettings(), _store.Items<SubscriptionPlan>().ToDictionary(plan => plan.Id),
            (Utc(2026, 11, 1), Utc(2026, 12, 1)));

        Assert.Equal((9, 5700L), (Assert.Single(byPlan).Key, byPlan[9]));
    }

    [Fact]
    public async Task GetAsync_CreatorMonthlyRevenue_IsReportedButNotCountedAsParentsBuying()
    {
        _store.Seed(new SubscriptionPlan { Id = 7, Name = "Gói Creator", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator, PriceVnd = 129000 });
        Paid(7, 5, MidPeriod);

        var result = await _sut.GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal((129000L, 0), (result.TotalRevenueVnd, result.BuyingParents));
        Assert.Contains(result.RevenueByPlanType, row => row.PlanType == "CreatorMonthly" && row.RevenueVnd == 129000);
    }
}
