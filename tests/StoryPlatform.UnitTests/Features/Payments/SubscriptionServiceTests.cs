using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Payments.Services;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.UnitTests.Features.ReadingSessions;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.UnitTests.Features.SystemSettings;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Payments;

public class SubscriptionServiceTests
{
    private const int UserId = 1;
    private const int ReadingPlanId = 2;
    private const int CreativePlanId = 3;
    private const int AddOnPlanId = 4;

    private static readonly DateTime Now = new(2026, 11, 10, 3, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly SubscriptionService _sut;
    private int _nextPaymentId = 100;

    public SubscriptionServiceTests()
    {
        _store.Seed(new UserAccount { Id = UserId, Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new SubscriptionPlan { Id = 1, Name = "Personal", PlanType = PlanType.Legacy, PriceVnd = 49000, AiCredits = 50, IsActive = false });
        _store.Seed(new SubscriptionPlan { Id = ReadingPlanId, Name = "Gói Đọc", PlanType = PlanType.Reading, PriceVnd = 49000, AiCredits = 0 });
        _store.Seed(new SubscriptionPlan { Id = CreativePlanId, Name = "Gói Sáng tạo", PlanType = PlanType.Creative, PriceVnd = 99000, AiCredits = 4 });
        _store.Seed(new SubscriptionPlan { Id = AddOnPlanId, Name = "Add-on", PlanType = PlanType.AddOn, PriceVnd = 29000, AiCredits = 2 });
        _notifications
            .Setup(service => service.CreateAsync(
                It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationDto());

        _sut = CreateSut(new TokenQuotaService(_store));
    }

    private SubscriptionService CreateSut(ITokenQuotaService quota, ISystemSettingsProvider? settings = null) =>
        new(_store, quota, _notifications.Object, NullLogger<SubscriptionService>.Instance,
            new PlanBenefitService(_store, new PlanSettingsProvider(_store), new ManualTimeProvider(Now)),
            new PlanUsageService(_store), settings);

    private SubscriptionService WithReminderDays(int days) => CreateSut(new TokenQuotaService(_store),
        new StubSystemSettings((SystemSettingKeys.SubscriptionRenewalReminderDaysBefore, days)));

    private void VerifyReminders(Times times) => _notifications.Verify(service => service.CreateAsync(
        UserId, NotificationType.SubscriptionExpiring, It.IsAny<string?>(), It.IsAny<CancellationToken>()), times);

    private SubscriptionPlan Plan(int id) => _store.Items<SubscriptionPlan>().Single(plan => plan.Id == id);

    private PaymentTransaction PaidTransaction(int planId, DateTime? paidAt = null) => _store.Seed(new PaymentTransaction
    {
        Id = _nextPaymentId++,
        PlanId = planId,
        PayerUserId = UserId,
        Amount = Plan(planId).PriceVnd,
        Status = PaymentStatus.Paid,
        PaidAt = paidAt ?? Now
    });

    private UserSubscription SeedSubscription(int planId, SubscriptionStatus status, DateTime startAt, DateTime endAt) =>
        _store.Seed(new UserSubscription
        {
            UserId = UserId,
            PlanId = planId,
            Status = status,
            StartAt = startAt,
            EndAt = endAt,
            PaymentId = _nextPaymentId++
        });

    private CreditLot SeedLot(CreditSource source, int remaining, DateTime? expiresAt) => _store.Seed(new CreditLot
    {
        UserId = UserId,
        CreditType = CreditType.AI,
        Source = source,
        Total = remaining,
        Remaining = remaining,
        ExpiresAt = expiresAt
    });

    private IReadOnlyList<UserSubscription> Subscriptions => _store.Items<UserSubscription>();
    private IReadOnlyList<CreditLot> Lots => _store.Items<CreditLot>();

    // ---------- ApplyPaidTransactionAsync: Gói Đọc / Gói Sáng tạo ----------

    [Fact]
    public async Task RenewReading_WhenLibraryExhausted_StartsNewCycleImmediately()
    {
        var current = SeedCurrentCycle(ReadingPlanId, 24);
        var oldWindow = (current.StartAt, current.EndAt);
        var payment = PaidTransaction(ReadingPlanId);

        await _sut.ApplyPaidTransactionAsync(payment, Plan(ReadingPlanId), Now);

        Assert.Equal(SubscriptionStatus.Superseded, current.Status);
        Assert.Equal(oldWindow, (current.StartAt, current.EndAt));
        var next = Subscriptions.Single(item => item.PaymentId == payment.Id);
        Assert.Equal((SubscriptionStatus.Active, Now, Now.AddMonths(1)), (next.Status, next.StartAt, next.EndAt));
    }

    [Fact]
    public Task RenewReading_WhenLibraryNotExhausted_StaysScheduled() => AssertRenewalStaysScheduled(10, null);

    [Fact]
    public Task RenewReading_AdminOverrideAboveUsage_IsNotExhausted() => AssertRenewalStaysScheduled(24, 40);

    private async Task AssertRenewalStaysScheduled(int used, int? limitOverride)
    {
        var current = SeedCurrentCycle(ReadingPlanId, used);
        _store.Items<UserAccount>().Single().WeeklyNewLibraryStoriesOverride = limitOverride;
        var payment = PaidTransaction(ReadingPlanId);

        await _sut.ApplyPaidTransactionAsync(payment, Plan(ReadingPlanId), Now);

        Assert.Equal(SubscriptionStatus.Active, current.Status);
        var next = Subscriptions.Single(item => item.PaymentId == payment.Id);
        Assert.Equal((SubscriptionStatus.Scheduled, current.EndAt), (next.Status, next.StartAt));
    }

    [Fact]
    public async Task ActivateNext_ShiftsLaterScheduledCycles()
    {
        var current = SeedCurrentCycle(ReadingPlanId, 24);
        var first = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, current.EndAt, current.EndAt.AddMonths(1));
        var second = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, first.EndAt, first.EndAt.AddMonths(1));

        await _store.BeginTransactionAsync();
        Assert.True(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));

        Assert.Equal(SubscriptionStatus.Active, first.Status);
        Assert.Equal((SubscriptionStatus.Scheduled, first.EndAt, first.EndAt.AddMonths(1)),
            (second.Status, second.StartAt, second.EndAt));
        Assert.Equal(new[] { "begin", "lock:-1000000001" }, _store.Calls);
    }

    [Fact]
    public async Task ActivateNext_CreativePlan_DoesNothing()
    {
        var current = SeedCurrentCycle(CreativePlanId, 24);
        var next = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, current.EndAt, current.EndAt.AddMonths(1));

        await _store.BeginTransactionAsync();
        Assert.False(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));

        Assert.Equal((SubscriptionStatus.Active, SubscriptionStatus.Scheduled), (current.Status, next.Status));
    }

    [Fact]
    public async Task ActivateNext_NoScheduledCycle_ReturnsFalse()
    {
        var current = SeedCurrentCycle(ReadingPlanId, 24);

        await _store.BeginTransactionAsync();
        Assert.False(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));

        Assert.Equal(SubscriptionStatus.Active, current.Status);
    }

    [Fact]
    public async Task ActivateNext_GrantsCycleCreditsOnce()
    {
        var current = SeedCurrentCycle(ReadingPlanId, 24);
        var payment = PaidTransaction(ReadingPlanId);
        payment.AiCredits = 3;
        var next = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, current.EndAt, current.EndAt.AddMonths(1));
        next.PaymentId = payment.Id;

        await _store.BeginTransactionAsync();
        Assert.True(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));
        Assert.False(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));

        var lot = Assert.Single(Lots);
        Assert.Equal((CreditSource.Cycle, 3, (int?)payment.Id, (DateTime?)next.EndAt),
            (lot.Source, lot.Total, lot.PaymentId, lot.ExpiresAt));
    }

    private UserSubscription SeedCurrentCycle(int planId, int used)
    {
        var current = SeedSubscription(planId, SubscriptionStatus.Active, Now.AddDays(-1), Now.AddDays(29));
        current.Plan = Plan(planId);
        _store.Seed(new PaymentTransaction
        {
            Id = current.PaymentId, PayerUserId = UserId, PlanId = planId,
            NewLibraryStoriesLimit = planId == ReadingPlanId ? 24 : null, LibraryLimitRule = LibraryLimitRule.Opens
        });
        _store.Seed(new ChildProfile { Id = 1, OwnerUserId = UserId });
        _store.Seed(new Story { Id = 1, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready });
        for (var i = 0; i < used; i++)
        {
            _store.Seed(new ReadingSession { Id = i + 1, ChildProfileId = 1, StoryId = 1, StartedAt = Now.AddHours(-1) });
        }
        return current;
    }

    [Fact]
    public async Task Apply_Creative_NoCurrentPlan_StartsCycleAndGrantsCredits()
    {
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        var subscription = Assert.Single(Subscriptions);
        Assert.Equal(
            (SubscriptionStatus.Active, Now, new DateTime(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc), transaction.Id, CreativePlanId),
            (subscription.Status, subscription.StartAt, subscription.EndAt, subscription.PaymentId, subscription.PlanId));
        var lot = Assert.Single(Lots);
        Assert.Equal(
            (CreditSource.Cycle, 4, 4, (DateTime?)subscription.EndAt, (int?)transaction.Id),
            (lot.Source, lot.Total, lot.Remaining, lot.ExpiresAt, lot.PaymentId));
    }

    [Fact]
    public async Task Apply_Reading_NoCurrentPlan_StartsCycleWithoutCredits()
    {
        var transaction = PaidTransaction(ReadingPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(ReadingPlanId), Now);

        var subscription = Assert.Single(Subscriptions);
        Assert.Equal((SubscriptionStatus.Active, Now.AddMonths(1)), (subscription.Status, subscription.EndAt));
        Assert.Empty(Lots);
    }

    [Fact]
    public async Task Apply_UsesPaidAtAsCycleStart()
    {
        var paidAt = Now.AddMinutes(-7);
        var transaction = PaidTransaction(ReadingPlanId, paidAt);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(ReadingPlanId), Now);

        var subscription = Assert.Single(Subscriptions);
        Assert.Equal((paidAt, paidAt.AddMonths(1)), (subscription.StartAt, subscription.EndAt));
    }

    [Fact]
    public async Task Apply_Creative_WhileCreativeActive_SchedulesAfterCurrentEnd()
    {
        var currentEnd = Now.AddDays(5);
        var current = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, currentEnd.AddMonths(-1), currentEnd);
        var cycleLot = SeedLot(CreditSource.Cycle, 2, currentEnd);
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        var scheduled = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(
            (SubscriptionStatus.Scheduled, currentEnd, currentEnd.AddMonths(1)),
            (scheduled.Status, scheduled.StartAt, scheduled.EndAt));
        Assert.Equal(SubscriptionStatus.Active, current.Status);
        Assert.Equal(2, Assert.Single(Lots).Remaining);
        Assert.Equal(currentEnd, cycleLot.ExpiresAt);
    }

    [Fact]
    public async Task Apply_Reading_WhileCreativeActive_SchedulesDowngradeAfterCurrentEnd()
    {
        var currentEnd = Now.AddDays(12);
        var current = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, currentEnd.AddMonths(-1), currentEnd);
        var transaction = PaidTransaction(ReadingPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(ReadingPlanId), Now);

        var scheduled = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(
            (SubscriptionStatus.Scheduled, ReadingPlanId, currentEnd, currentEnd.AddMonths(1)),
            (scheduled.Status, scheduled.PlanId, scheduled.StartAt, scheduled.EndAt));
        Assert.Equal(SubscriptionStatus.Active, current.Status);
    }

    [Fact]
    public async Task Apply_Renewal_WithExistingScheduled_AppendsToEndOfChain()
    {
        var firstEnd = Now.AddDays(5);
        var secondEnd = firstEnd.AddMonths(1);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, firstEnd.AddMonths(-1), firstEnd);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, firstEnd, secondEnd);
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        var appended = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(
            (SubscriptionStatus.Scheduled, secondEnd, secondEnd.AddMonths(1)),
            (appended.Status, appended.StartAt, appended.EndAt));
    }

    [Fact]
    public async Task Apply_Creative_WhileReadingActive_UpgradesImmediately()
    {
        var readingEnd = Now.AddDays(10);
        var reading = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, readingEnd.AddMonths(-1), readingEnd);
        var addOnLot = SeedLot(CreditSource.AddOn, 1, readingEnd);
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        Assert.Equal(SubscriptionStatus.Superseded, reading.Status);
        var creative = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(
            (SubscriptionStatus.Active, Now, Now.AddMonths(1)),
            (creative.Status, creative.StartAt, creative.EndAt));
        var cycleLot = Lots.Single(lot => lot.Source == CreditSource.Cycle);
        Assert.Equal((4, (DateTime?)creative.EndAt), (cycleLot.Remaining, cycleLot.ExpiresAt));
        Assert.Equal((1, (DateTime?)creative.EndAt), (addOnLot.Remaining, addOnLot.ExpiresAt));
    }

    [Fact]
    public async Task Apply_Upgrade_DoesNotReviveExpiredAddOnLots()
    {
        var readingEnd = Now.AddDays(10);
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, readingEnd.AddMonths(-1), readingEnd);
        var oldExpiry = Now.AddDays(-20);
        var staleAddOn = SeedLot(CreditSource.AddOn, 2, oldExpiry);

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(CreativePlanId), Plan(CreativePlanId), Now);

        Assert.Equal(oldExpiry, staleAddOn.ExpiresAt);
    }

    [Fact]
    public async Task Apply_Upgrade_ShiftsExistingScheduledRowsAfterNewCycle()
    {
        var readingEnd = Now.AddDays(10);
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, readingEnd.AddMonths(-1), readingEnd);
        var scheduled = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, readingEnd, readingEnd.AddMonths(1));
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        var creative = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(
            (SubscriptionStatus.Scheduled, creative.EndAt, creative.EndAt.AddMonths(1)),
            (scheduled.Status, scheduled.StartAt, scheduled.EndAt));
    }

    [Fact]
    public async Task Apply_PaidOnJan31_EndsOnLastDayOfFebruary_AndRenewalStartsExactlyThere()
    {
        var paidAt = new DateTime(2027, 1, 31, 10, 0, 0, DateTimeKind.Utc);
        var first = PaidTransaction(ReadingPlanId, paidAt);
        await _sut.ApplyPaidTransactionAsync(first, Plan(ReadingPlanId), paidAt);
        var renewal = PaidTransaction(ReadingPlanId, paidAt.AddDays(1));

        await _sut.ApplyPaidTransactionAsync(renewal, Plan(ReadingPlanId), paidAt.AddDays(1));

        var februaryEnd = new DateTime(2027, 2, 28, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(februaryEnd, Subscriptions.Single(item => item.PaymentId == first.Id).EndAt);
        var next = Subscriptions.Single(item => item.PaymentId == renewal.Id);
        Assert.Equal((februaryEnd, februaryEnd.AddMonths(1)), (next.StartAt, next.EndAt));
    }

    // ---------- ApplyPaidTransactionAsync: Add-on, Legacy ----------

    [Fact]
    public async Task Apply_AddOn_WithActivePlan_GrantsAiLotValid90Days()
    {
        var cycleEnd = Now.AddDays(14);
        var reading = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, cycleEnd.AddMonths(-1), cycleEnd);
        var transaction = PaidTransaction(AddOnPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        var lot = Assert.Single(Lots);
        Assert.Equal(
            (CreditSource.AddOn, 2, (DateTime?)Now.AddDays(90), (int?)transaction.Id),
            (lot.Source, lot.Remaining, lot.ExpiresAt, lot.PaymentId));
        Assert.Equal(cycleEnd, reading.EndAt);
        Assert.Single(Subscriptions);
    }

    [Fact]
    public async Task Apply_AddOn_NoActivePlan_GrantsAiLotValid90DaysFromPaidAt()
    {
        var transaction = PaidTransaction(AddOnPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        var lot = Assert.Single(Lots);
        Assert.Equal((CreditSource.AddOn, 2, (DateTime?)Now.AddDays(90)), (lot.Source, lot.Remaining, lot.ExpiresAt));
        Assert.Empty(Subscriptions);
    }

    [Fact]
    public async Task Apply_LegacyPlan_GrantsNonExpiringLegacyLot()
    {
        var transaction = PaidTransaction(1);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(1), Now);

        var lot = Assert.Single(Lots);
        Assert.Equal((CreditSource.Legacy, 50, (DateTime?)null), (lot.Source, lot.Remaining, lot.ExpiresAt));
        Assert.Empty(Subscriptions);
    }

    // ---------- Số lượt chốt trên giao dịch (sửa gói không đổi giao dịch đã tạo) ----------

    [Fact]
    public async Task Apply_UsesCreditsSnapshottedOnTheTransaction()
    {
        var transaction = PaidTransaction(CreativePlanId);
        transaction.AiCredits = 4;
        Plan(CreativePlanId).AiCredits = 10;

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        Assert.Equal(4, Assert.Single(Lots).Remaining);
    }

    [Fact]
    public async Task Apply_TransactionWithoutSnapshot_UsesPlanCredits()
    {
        var transaction = PaidTransaction(AddOnPlanId);
        Assert.Null(transaction.AiCredits);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        Assert.Equal(2, Assert.Single(Lots).Remaining);
    }

    [Fact]
    public async Task Advance_ScheduledCycle_UsesItsTransactionSnapshot()
    {
        var boundary = Now.AddHours(-1);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, boundary.AddMonths(-1), boundary);
        var renewal = PaidTransaction(CreativePlanId, boundary.AddDays(-3));
        renewal.AiCredits = 4;
        _store.Seed(new UserSubscription
        {
            UserId = UserId, PlanId = CreativePlanId, Status = SubscriptionStatus.Scheduled,
            StartAt = boundary, EndAt = boundary.AddMonths(1), PaymentId = renewal.Id
        });
        Plan(CreativePlanId).AiCredits = 10;

        await _sut.AdvanceCyclesAsync(UserId, Now);

        Assert.Equal(4, Lots.Single(lot => lot.PaymentId == renewal.Id).Remaining);
    }

    // ---------- ApplyPaidTransactionAsync: Gói Creator ----------

    [Fact]
    public async Task Apply_CreatorPack_GrantsAiAndSubmissionCreditsThatNeverExpire_Once()
    {
        _store.Seed(new SubscriptionPlan
        {
            Id = 5, Name = "Gói nhà sáng tạo", PlanType = PlanType.CreatorPack, Audience = PlanAudience.Creator,
            PriceVnd = 99000, AiCredits = 6, SubmitCredits = 20
        });
        var transaction = PaidTransaction(5);
        transaction.AiCredits = 6;
        transaction.SubmitCredits = 20;
        Plan(5).SubmitCredits = 30;   // sửa gói sau khi tạo giao dịch: giao dịch giữ số đã chốt

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(5), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(5), Now.AddMinutes(1));

        Assert.Equal(
            ["AI:CreatorPack:6:-", "Submit:CreatorPack:20:-"],
            Lots.OrderBy(lot => lot.CreditType).Select(lot =>
                $"{lot.CreditType}:{lot.Source}:{lot.Remaining}:{(lot.ExpiresAt == null ? "-" : "x")}"));
        Assert.All(Lots, lot => Assert.Equal(transaction.Id, lot.PaymentId));
        Assert.Empty(Subscriptions);
    }

    // ---------- ApplyPaidTransactionAsync: idempotent, transaction ----------

    [Theory]
    [InlineData(CreativePlanId)]
    [InlineData(ReadingPlanId)]
    [InlineData(AddOnPlanId)]
    public async Task Apply_SameTransactionTwice_AppliesOnce(int planId)
    {
        var transaction = PaidTransaction(planId);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(planId), Now);
        var subscriptionCount = Subscriptions.Count;
        var lotCount = Lots.Count;

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(planId), Now.AddMinutes(1));

        Assert.Equal((subscriptionCount, lotCount), (Subscriptions.Count, Lots.Count));
        Assert.DoesNotContain(Subscriptions, item => item.Status == SubscriptionStatus.Scheduled);
    }

    [Fact]
    public async Task Apply_RunsInsideTransactionWithAccountLockBeforeUserLock()
    {
        await _sut.ApplyPaidTransactionAsync(PaidTransaction(ReadingPlanId), Plan(ReadingPlanId), Now);

        Assert.Equal(["begin", "lock:-1000000001", $"lock:{UserId}", "commit"], _store.Calls);
    }

    [Fact]
    public async Task Apply_WhenGrantFails_RollsBackAndRethrows()
    {
        var quota = new Mock<ITokenQuotaService>();
        quota.Setup(service => service.GrantAsync(
                It.IsAny<int>(), It.IsAny<CreditSource>(), It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<int?>(),
                It.IsAny<CreditType>(),                 It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated grant failure"));
        var sut = CreateSut(quota.Object);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sut.ApplyPaidTransactionAsync(PaidTransaction(CreativePlanId), Plan(CreativePlanId), Now));

        Assert.Equal("simulated grant failure", error.Message);
        Assert.Equal("rollback", _store.Calls.Last());
        Assert.DoesNotContain("commit", _store.Calls);
    }

    // ---------- AdvanceCyclesAsync / GetActiveAsync ----------

    [Fact]
    public async Task Advance_ActivePastEnd_NoRenewal_Expires()
    {
        var expired = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddMonths(-1), Now.AddMinutes(-1));

        await _sut.AdvanceCyclesAsync(UserId, Now);

        Assert.Equal(SubscriptionStatus.Expired, expired.Status);
        Assert.Null(await _sut.GetActiveAsync(UserId, Now));
    }

    [Fact]
    public async Task Advance_ScheduledDue_ActivatesAndGrantsCycleCredits()
    {
        // Dùng giờ thật vì TokenQuotaService.GetMyQuotaAsync đọc DateTime.UtcNow.
        var now = DateTime.UtcNow;
        var boundary = now.AddHours(-1);
        var old = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, boundary.AddMonths(-1), boundary);
        var oldCycle = SeedLot(CreditSource.Cycle, 1, boundary);
        var oldAddOn = SeedLot(CreditSource.AddOn, 1, boundary);
        var next = SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, boundary, boundary.AddMonths(1));

        await _sut.AdvanceCyclesAsync(UserId, now);

        Assert.Equal((SubscriptionStatus.Expired, SubscriptionStatus.Active), (old.Status, next.Status));
        var newLot = Lots.Single(lot => lot.PaymentId == next.PaymentId);
        Assert.Equal((CreditSource.Cycle, 4, (DateTime?)next.EndAt), (newLot.Source, newLot.Remaining, newLot.ExpiresAt));
        // Lượt chu kỳ và Add-on của chu kỳ cũ không chuyển sang: giữ nguyên hạn cũ (đã qua).
        Assert.Equal((boundary, boundary), (oldCycle.ExpiresAt!.Value, oldAddOn.ExpiresAt!.Value));
        var quota = await new TokenQuotaService(_store).GetMyQuotaAsync(UserId);
        Assert.Equal(4, quota.TotalRemaining);
    }

    [Fact]
    public async Task Advance_Twice_GrantsCycleCreditsOnce()
    {
        var boundary = Now.AddHours(-1);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, boundary.AddMonths(-1), boundary);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, boundary, boundary.AddMonths(1));

        await _sut.AdvanceCyclesAsync(UserId, Now);
        await _sut.AdvanceCyclesAsync(UserId, Now.AddMinutes(15));

        Assert.Single(Lots);
    }

    [Fact]
    public async Task Advance_ScheduledReading_ActivatesWithoutCredits()
    {
        var boundary = Now.AddHours(-1);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, boundary.AddMonths(-1), boundary);
        var next = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, boundary, boundary.AddMonths(1));

        await _sut.AdvanceCyclesAsync(UserId, Now);

        Assert.Equal(SubscriptionStatus.Active, next.Status);
        Assert.Empty(Lots);
    }

    [Fact]
    public async Task Advance_WholeScheduledWindowAlreadyPassed_EndsExpired()
    {
        var firstEnd = Now.AddMonths(-3);
        var first = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, firstEnd.AddMonths(-1), firstEnd);
        var missed = SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, firstEnd, firstEnd.AddMonths(1));

        await _sut.AdvanceCyclesAsync(UserId, Now);

        Assert.Equal((SubscriptionStatus.Expired, SubscriptionStatus.Expired), (first.Status, missed.Status));
        Assert.Null(await _sut.GetActiveAsync(UserId, Now));
        var quota = await new TokenQuotaService(_store).GetMyQuotaAsync(UserId);
        Assert.Equal(0, quota.TotalRemaining);
    }

    [Fact]
    public async Task Advance_ActiveStillRunning_ChangesNothing()
    {
        var active = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-3), Now.AddDays(27));
        var scheduled = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, Now.AddDays(27), Now.AddDays(57));

        await _sut.AdvanceCyclesAsync(UserId, Now);

        Assert.Equal((SubscriptionStatus.Active, SubscriptionStatus.Scheduled), (active.Status, scheduled.Status));
    }

    [Fact]
    public async Task GetActiveAsync_ActiveRowPastEnd_ReturnsNull()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddMonths(-1), Now.AddSeconds(-1));

        Assert.Null(await _sut.GetActiveAsync(UserId, Now));
    }

    [Fact]
    public async Task GetActiveAsync_RunningCycle_ReturnsIt()
    {
        var active = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, Now.AddDays(-1), Now.AddDays(29));

        Assert.Same(active, await _sut.GetActiveAsync(UserId, Now));
    }

    // ---------- SweepAsync ----------

    [Fact]
    public async Task Sweep_AdvancesDueAccountsInsideTransactionWithLock()
    {
        var expired = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddMonths(-1), Now.AddMinutes(-1));

        var processed = await _sut.SweepAsync(Now);

        Assert.Equal(1, processed);
        Assert.Equal(SubscriptionStatus.Expired, expired.Status);
        Assert.Equal(["begin", $"lock:{UserId}", "commit"], _store.Calls);
    }

    [Fact]
    public async Task Sweep_ActiveEndingWithinThreeDays_SendsReminderOnce()
    {
        var endAt = Now.AddDays(3);
        var active = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);
        string? payload = null;
        _notifications
            .Setup(service => service.CreateAsync(
                UserId, NotificationType.SubscriptionExpiring, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((int _, NotificationType _, string? json, CancellationToken _) => payload = json)
            .ReturnsAsync(new NotificationDto());

        await _sut.SweepAsync(Now);
        await _sut.SweepAsync(Now.AddMinutes(15));

        _notifications.Verify(
            service => service.CreateAsync(
                UserId, NotificationType.SubscriptionExpiring, It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.Equal(Now, active.RenewalReminderSentAt);
        using var json = System.Text.Json.JsonDocument.Parse(payload!);
        Assert.Equal(active.Id, json.RootElement.GetProperty("subscriptionId").GetInt32());
        Assert.Equal("Gói Sáng tạo", json.RootElement.GetProperty("planName").GetString());
        Assert.Equal("2026-11-13T03:00:00Z", json.RootElement.GetProperty("endAt").GetString());
    }

    [Fact]
    public async Task Sweep_AlreadyRenewed_DoesNotRemind()
    {
        var endAt = Now.AddDays(2);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, endAt, endAt.AddMonths(1));

        await _sut.SweepAsync(Now);

        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Sweep_EndingInFourDays_DoesNotRemind()
    {
        var endAt = Now.AddDays(4);
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);

        await _sut.SweepAsync(Now);

        _notifications.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(7, 7, true)]
    [InlineData(7, 8, false)]
    [InlineData(0, 1, false)]
    public async Task Sweep_RemindsWithinTheConfiguredDays(int days, int daysLeft, bool reminded)
    {
        var endAt = Now.AddDays(daysLeft);
        var active = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);

        await WithReminderDays(days).SweepAsync(Now);

        VerifyReminders(reminded ? Times.Once() : Times.Never());
        Assert.Equal(reminded ? Now : (DateTime?)null, active.RenewalReminderSentAt);
    }

    [Fact]
    public async Task Sweep_RemindersOff_StillExpiresEndedPlans()
    {
        var ended = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddMonths(-1), Now.AddMinutes(-1));

        Assert.Equal(1, await WithReminderDays(0).SweepAsync(Now));

        Assert.Equal(SubscriptionStatus.Expired, ended.Status);
    }

    [Fact]
    public async Task Sweep_RaisingTheDaysAfterReminding_DoesNotRemindAgain()
    {
        var endAt = Now.AddDays(3);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);

        await WithReminderDays(3).SweepAsync(Now);
        await WithReminderDays(14).SweepAsync(Now.AddMinutes(15));

        VerifyReminders(Times.Once());
    }

    // ---------- Nhánh biên / lỗi ----------

    [Fact]
    public async Task ActivateNext_NoRunningCycle_ReturnsFalse()
    {
        var scheduled = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, Now.AddDays(3), Now.AddDays(3).AddMonths(1));

        await _store.BeginTransactionAsync();
        Assert.False(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));

        Assert.Equal(SubscriptionStatus.Scheduled, scheduled.Status);
    }

    [Fact]
    public async Task Apply_Renewal_WithTwoScheduledCycles_AppendsAfterTheLatest()
    {
        var firstEnd = Now.AddDays(5);
        var secondEnd = firstEnd.AddMonths(1);
        var thirdEnd = secondEnd.AddMonths(1);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Active, firstEnd.AddMonths(-1), firstEnd);
        SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, secondEnd, thirdEnd); // seed ngược thứ tự
        SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, firstEnd, secondEnd);
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        var appended = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(
            (SubscriptionStatus.Scheduled, thirdEnd, thirdEnd.AddMonths(1)),
            (appended.Status, appended.StartAt, appended.EndAt));
    }

    [Fact]
    public async Task Sweep_OneAccountFails_RollsBackItAndStillProcessesTheOthers()
    {
        const int OtherUserId = 2;
        _store.Seed(new UserAccount { Id = OtherUserId, Role = UserRole.User, Status = AccountStatus.Active });
        var failingStart = Now.AddMinutes(-1);
        var failing = SeedSubscription(CreativePlanId, SubscriptionStatus.Scheduled, failingStart, failingStart.AddMonths(1));
        var other = _store.Seed(new UserSubscription
        {
            UserId = OtherUserId, PlanId = ReadingPlanId, Status = SubscriptionStatus.Active,
            StartAt = Now.AddMonths(-1), EndAt = Now.AddMinutes(-1), PaymentId = _nextPaymentId++
        });
        var quota = new Mock<ITokenQuotaService>();
        quota.Setup(service => service.GrantAsync(
                UserId, It.IsAny<CreditSource>(), It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<int?>(),
                It.IsAny<CreditType>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated grant failure"));

        var processed = await CreateSut(quota.Object).SweepAsync(Now);

        Assert.Equal(1, processed);
        Assert.Equal(SubscriptionStatus.Expired, other.Status);
        Assert.Equal(["begin", $"lock:{UserId}", "rollback", "begin", $"lock:{OtherUserId}", "commit"], _store.Calls);
        Assert.NotEqual(SubscriptionStatus.Expired, failing.Status);
    }

    // ---------- Gói bổ sung có quyền lợi: UserAddOn (spec 2026-12-12, mục 5.4–5.5) ----------

    private IReadOnlyList<UserAddOn> AddOns => _store.Items<UserAddOn>();

    private PaymentTransaction PaidAddOn(int? aiCredits = 2, int? childProfiles = 1, int? libraryStories = 0, int? writingAssist = 0)
    {
        var transaction = PaidTransaction(AddOnPlanId);
        transaction.AiCredits = aiCredits;
        transaction.AddOnChildProfiles = childProfiles;
        transaction.AddOnLibraryStories = libraryStories;
        transaction.AddOnWritingAssistPerDay = writingAssist;
        return transaction;
    }

    [Fact]
    public async Task Apply_AddOnWithChildProfiles_CreatesUserAddOn()
    {
        var cycleEnd = Now.AddDays(14);
        var reading = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, cycleEnd.AddMonths(-1), cycleEnd);
        var transaction = PaidAddOn(childProfiles: 1, libraryStories: 20, writingAssist: 5);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        var addOn = Assert.Single(AddOns);
        Assert.Equal((UserId, transaction.Id, (int?)reading.Id, 1, 20, 5, Now, cycleEnd),
            (addOn.UserId, addOn.PaymentId, addOn.SubscriptionId, addOn.ChildProfiles, addOn.LibraryStories,
                addOn.WritingAssistPerDay, addOn.StartAt, addOn.ExpiresAt));
        Assert.Equal(2, Assert.Single(Lots).Remaining);
    }

    [Fact]
    public async Task Apply_AddOnUsesTransactionSnapshotNotPlan()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        Plan(AddOnPlanId).AddOnChildProfiles = 3;
        var transaction = PaidAddOn(childProfiles: 1);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        Assert.Equal(1, Assert.Single(AddOns).ChildProfiles);
    }

    [Fact]
    public async Task Apply_AddOnAiOnly_NoUserAddOn()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        var transaction = PaidAddOn(childProfiles: 0);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        Assert.Empty(AddOns);
        Assert.Single(Lots);
    }

    [Fact]
    public async Task Apply_AddOnLegacyTransactionNullColumns_NoUserAddOn()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        Plan(AddOnPlanId).AddOnChildProfiles = 1;
        var transaction = PaidAddOn(aiCredits: null, childProfiles: null, libraryStories: null, writingAssist: null);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        Assert.Empty(AddOns);
        Assert.Equal(2, Assert.Single(Lots).Remaining);
    }

    [Fact]
    public async Task Apply_AddOnWithoutAi_Twice_CreatesSingleUserAddOn()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        var transaction = PaidAddOn(aiCredits: 0, childProfiles: 1);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now.AddMinutes(1));

        Assert.Single(AddOns);
        Assert.Empty(Lots);
    }

    [Fact]
    public async Task Apply_AddOnNoActiveCycle_OneMonthNullSubscription()
    {
        var transaction = PaidAddOn(childProfiles: 1);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        var addOn = Assert.Single(AddOns);
        Assert.Equal(((int?)null, Now.AddMonths(1)), (addOn.SubscriptionId, addOn.ExpiresAt));
    }

    [Fact]
    public async Task Upgrade_ReadingToCreative_MovesUserAddOn()
    {
        var readingEnd = Now.AddDays(10);
        var reading = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, readingEnd.AddMonths(-1), readingEnd);
        var addOn = _store.Seed(new UserAddOn
        {
            UserId = UserId, PaymentId = 900, SubscriptionId = reading.Id, ChildProfiles = 1,
            StartAt = Now.AddDays(-2), ExpiresAt = readingEnd
        });
        var expired = _store.Seed(new UserAddOn
        {
            UserId = UserId, PaymentId = 901, SubscriptionId = 77, ChildProfiles = 1,
            StartAt = Now.AddDays(-40), ExpiresAt = Now.AddDays(-10)
        });
        var transaction = PaidTransaction(CreativePlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreativePlanId), Now);

        var creative = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal(((int?)creative.Id, creative.EndAt), (addOn.SubscriptionId, addOn.ExpiresAt));
        Assert.Equal(((int?)77, Now.AddDays(-10)), (expired.SubscriptionId, expired.ExpiresAt));
    }

    [Fact]
    public async Task EarlyRenewal_KeepsUserAddOn()
    {
        var cycleEnd = Now.AddDays(10);
        var creative = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, cycleEnd.AddMonths(-1), cycleEnd);
        var addOn = _store.Seed(new UserAddOn
        {
            UserId = UserId, PaymentId = 900, SubscriptionId = creative.Id, ChildProfiles = 1,
            StartAt = Now.AddDays(-2), ExpiresAt = cycleEnd
        });

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(CreativePlanId), Plan(CreativePlanId), Now);

        Assert.Equal(((int?)creative.Id, cycleEnd), (addOn.SubscriptionId, addOn.ExpiresAt));
    }

    [Fact]
    public async Task ActivateNextCycleIfLibraryExhausted_KeepsUserAddOnExpiry()
    {
        var current = SeedCurrentCycle(ReadingPlanId, 24);
        var next = SeedSubscription(ReadingPlanId, SubscriptionStatus.Scheduled, current.EndAt, current.EndAt.AddMonths(1));
        var addOn = _store.Seed(new UserAddOn
        {
            UserId = UserId, PaymentId = 900, SubscriptionId = current.Id, ChildProfiles = 1,
            StartAt = Now.AddHours(-2), ExpiresAt = current.EndAt
        });
        var oldEnd = current.EndAt;

        await _store.BeginTransactionAsync();
        Assert.True(await _sut.ActivateNextCycleIfLibraryExhaustedAsync(UserId, Now));

        Assert.Equal(SubscriptionStatus.Active, next.Status);
        Assert.Equal(((int?)current.Id, oldEnd), (addOn.SubscriptionId, addOn.ExpiresAt));
    }

    // ---------- Bộ gói tháng 2026-12-25 ----------

    private const int FamilyPlanId = 6;
    private const int CreatorMonthlyPlanId = 7;
    private const int SubmitPlanId = 8;
    private const int CreatorAddOnPlanId = 11;

    private void SeedMonthlyLineup()
    {
        _store.Seed(new SubscriptionPlan { Id = FamilyPlanId, Name = "Gói Đọc Gia đình", PlanType = PlanType.Reading, PriceVnd = 89000 });
        _store.Seed(new SubscriptionPlan { Id = CreatorMonthlyPlanId, Name = "Gói Creator", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator, PriceVnd = 129000, AiCredits = 3, SubmitCredits = 10 });
        _store.Seed(new SubscriptionPlan { Id = SubmitPlanId, Name = "Gói Gửi duyệt", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator, PriceVnd = 49000, SubmitCredits = 20 });
        _store.Seed(new SubscriptionPlan { Id = CreatorAddOnPlanId, Name = "Thêm lượt gửi duyệt", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 19000, SubmitCredits = 5 });
    }

    private IEnumerable<string> LotRows() => Lots
        .OrderBy(lot => lot.CreditType)
        .Select(lot => $"{lot.CreditType}:{lot.Source}:{lot.Remaining}:{lot.ExpiresAt:yyyy-MM-dd}");

    [Fact]
    public async Task Apply_CreatorMonthly_StartsCycleAndGrantsBothCredits_Once()
    {
        SeedMonthlyLineup();
        var transaction = PaidTransaction(CreatorMonthlyPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreatorMonthlyPlanId), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreatorMonthlyPlanId), Now);

        var cycle = Assert.Single(Subscriptions);
        Assert.Equal((SubscriptionStatus.Active, Now.AddMonths(1)), (cycle.Status, cycle.EndAt));
        Assert.Equal(["AI:Cycle:3:2026-12-10", "Submit:Cycle:10:2026-12-10"], LotRows());
    }

    [Fact]
    public async Task Apply_SubmitPlan_GrantsOnlySubmitCredits()
    {
        SeedMonthlyLineup();

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(SubmitPlanId), Plan(SubmitPlanId), Now);

        Assert.Equal(["Submit:Cycle:20:2026-12-10"], LotRows());
    }

    [Fact]
    public async Task Advance_ScheduledCreatorMonthly_GrantsBothCreditsFromTheTransaction()
    {
        SeedMonthlyLineup();
        var current = SeedSubscription(CreatorMonthlyPlanId, SubscriptionStatus.Active, Now.AddMonths(-1), Now.AddDays(2));
        var renewal = PaidTransaction(CreatorMonthlyPlanId);
        (renewal.AiCredits, renewal.SubmitCredits) = (3, 10);
        await _sut.ApplyPaidTransactionAsync(renewal, Plan(CreatorMonthlyPlanId), Now);
        Assert.Empty(Lots);
        (Plan(CreatorMonthlyPlanId).AiCredits, Plan(CreatorMonthlyPlanId).SubmitCredits) = (9, 99);

        await _sut.SweepAsync(current.EndAt.AddMinutes(1));

        Assert.Equal(["AI:Cycle:3:2026-12-12", "Submit:Cycle:10:2026-12-12"], LotRows());
        Assert.Equal(SubscriptionStatus.Expired, current.Status);
    }

    [Theory]
    [InlineData(ReadingPlanId, FamilyPlanId)]
    [InlineData(FamilyPlanId, CreativePlanId)]
    [InlineData(SubmitPlanId, CreatorMonthlyPlanId)]
    public async Task Apply_Upgrade_StartsImmediately(int currentPlanId, int newPlanId)
    {
        SeedMonthlyLineup();
        var current = SeedSubscription(currentPlanId, SubscriptionStatus.Active, Now.AddDays(-10), Now.AddDays(20));
        var transaction = PaidTransaction(newPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(newPlanId), Now);

        Assert.Equal(SubscriptionStatus.Superseded, current.Status);
        var started = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal((SubscriptionStatus.Active, Now, Now.AddMonths(1)), (started.Status, started.StartAt, started.EndAt));
    }

    [Theory]
    [InlineData(FamilyPlanId, ReadingPlanId)]
    [InlineData(CreativePlanId, FamilyPlanId)]
    [InlineData(CreatorMonthlyPlanId, SubmitPlanId)]
    [InlineData(CreatorMonthlyPlanId, CreatorMonthlyPlanId)]
    public async Task Apply_DowngradeOrRenewal_SchedulesAfterCurrentCycle(int currentPlanId, int newPlanId)
    {
        SeedMonthlyLineup();
        var current = SeedSubscription(currentPlanId, SubscriptionStatus.Active, Now.AddDays(-10), Now.AddDays(20));
        var transaction = PaidTransaction(newPlanId);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(newPlanId), Now);

        Assert.Equal(SubscriptionStatus.Active, current.Status);
        var next = Subscriptions.Single(item => item.PaymentId == transaction.Id);
        Assert.Equal((SubscriptionStatus.Scheduled, current.EndAt), (next.Status, next.StartAt));
        Assert.Empty(Lots);
    }

    [Fact]
    public async Task Apply_CreatorUpgrade_KeepsOldCycleLot_AndMovesAddOnSubmitLot()
    {
        SeedMonthlyLineup();
        var oldEnd = Now.AddDays(20);
        SeedSubscription(SubmitPlanId, SubscriptionStatus.Active, Now.AddDays(-10), oldEnd);
        var cycleLot = SeedLot(CreditSource.Cycle, 12, oldEnd);
        var addOnLot = SeedLot(CreditSource.AddOn, 5, oldEnd);
        cycleLot.CreditType = addOnLot.CreditType = CreditType.Submit;

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(CreatorMonthlyPlanId), Plan(CreatorMonthlyPlanId), Now);

        Assert.Equal((12, (DateTime?)oldEnd), (cycleLot.Remaining, cycleLot.ExpiresAt));
        Assert.Equal((5, (DateTime?)Now.AddMonths(1)), (addOnLot.Remaining, addOnLot.ExpiresAt));
    }

    [Fact]
    public async Task Apply_CreatorAddOn_GrantsSubmitLotExpiringWithTheCycle_Once()
    {
        SeedMonthlyLineup();
        SeedSubscription(SubmitPlanId, SubscriptionStatus.Active, Now.AddDays(-10), Now.AddDays(20));
        var transaction = PaidTransaction(CreatorAddOnPlanId);
        transaction.SubmitCredits = 5;

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreatorAddOnPlanId), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(CreatorAddOnPlanId), Now);

        Assert.Equal(["Submit:AddOn:5:2026-11-30"], LotRows());
        Assert.Empty(AddOns);
    }

    [Fact]
    public async Task Sweep_CreatorMonthlyEndingSoon_SendsReminder()
    {
        SeedMonthlyLineup();
        SeedSubscription(CreatorMonthlyPlanId, SubscriptionStatus.Active, Now.AddDays(-28), Now.AddDays(2));

        await _sut.SweepAsync(Now);

        _notifications.Verify(service => service.CreateAsync(
            UserId, NotificationType.SubscriptionExpiring, It.Is<string?>(payload => payload!.Contains("Creator")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------- Lượt AI mua thêm dùng 90 ngày ----------

    [Fact]
    public async Task Apply_AddOn_PaidEarlier_CountsFromPaidAt_AndReplayKeepsOneLot()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        var transaction = PaidTransaction(AddOnPlanId, paidAt: Now.AddDays(-3));

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now.AddDays(1));

        Assert.Equal((DateTime?)Now.AddDays(87), Assert.Single(Lots).ExpiresAt);
    }

    [Fact]
    public async Task Apply_AddOn_FiveUnits_GrantsOneLotOfFive_AndReplayDoesNothing()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        var transaction = PaidAddOn(aiCredits: 5, childProfiles: 0);
        transaction.Quantity = 5;

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now.AddDays(1));

        var lot = Assert.Single(Lots);
        Assert.Equal((5, 5, (DateTime?)Now.AddDays(90)), (lot.Total, lot.Remaining, lot.ExpiresAt));
    }

    [Fact]
    public async Task Apply_ReadAddOn_SixtyReads_AddsOneRow()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        var transaction = PaidAddOn(aiCredits: 0, childProfiles: 0, libraryStories: 60);
        transaction.Quantity = 3;

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        Assert.Equal(60, Assert.Single(AddOns).LibraryStories);
    }

    [Fact]
    public async Task Apply_AddOn_Mixed_OnlyAiCreditsLast90Days()
    {
        var cycleEnd = Now.AddDays(25);
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), cycleEnd);
        var transaction = PaidAddOn(libraryStories: 20);

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

        Assert.Equal((DateTime?)Now.AddDays(90), Assert.Single(Lots).ExpiresAt);
        Assert.Equal(cycleEnd, Assert.Single(AddOns).ExpiresAt);
    }

    [Fact]
    public async Task Apply_CreatorAiAddOn_StillExpiresWithTheCycle()
    {
        SeedMonthlyLineup();
        var cycleEnd = Now.AddDays(20);
        SeedSubscription(CreatorMonthlyPlanId, SubscriptionStatus.Active, Now.AddDays(-10), cycleEnd);
        _store.Seed(new SubscriptionPlan { Id = 90, Name = "Thêm lượt AI", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 39000, AiCredits = 1 });

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(90), Plan(90), Now);

        Assert.Equal((DateTime?)cycleEnd, Assert.Single(Lots).ExpiresAt);
    }

    [Fact]
    public async Task Apply_Upgrade_DoesNotShortenLongerAddOnLot()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-20), Now.AddDays(10));
        var lot = SeedLot(CreditSource.AddOn, 1, Now.AddDays(80));

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(CreativePlanId), Plan(CreativePlanId), Now);

        Assert.Equal((1, (DateTime?)Now.AddDays(80)), (lot.Remaining, lot.ExpiresAt));
    }

    // ---------- Lượt gửi duyệt phụ huynh mua thêm dùng 90 ngày (spec 2026-12-26-parent-submit-addon) ----------

    private const int ParentSubmitAddOnPlanId = 12;

    private PaymentTransaction PaidSubmitAddOn(int submits = 15)
    {
        _store.Seed(new SubscriptionPlan
        {
            Id = ParentSubmitAddOnPlanId, Name = "Thêm lượt gửi duyệt truyện", PlanType = PlanType.AddOn, PriceVnd = 19000, SubmitCredits = 5, MaxQuantity = 5
        });
        var transaction = PaidTransaction(ParentSubmitAddOnPlanId, paidAt: Now.AddHours(-1));
        (transaction.AiCredits, transaction.SubmitCredits) = (0, submits);
        return transaction;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_ParentSubmitAddOn_GrantsOneSubmitLotValid90Days(bool hasActivePlan)
    {
        if (hasActivePlan)
        {
            SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
        }

        var transaction = PaidSubmitAddOn();

        await _sut.ApplyPaidTransactionAsync(transaction, Plan(ParentSubmitAddOnPlanId), Now);
        await _sut.ApplyPaidTransactionAsync(transaction, Plan(ParentSubmitAddOnPlanId), Now.AddDays(1));

        var lot = Assert.Single(Lots);
        Assert.Equal(
            (CreditSource.AddOn, CreditType.Submit, 15, 15, (DateTime?)Now.AddHours(-1).AddDays(90), (int?)transaction.Id),
            (lot.Source, lot.CreditType, lot.Total, lot.Remaining, lot.ExpiresAt, lot.PaymentId));
        Assert.Empty(AddOns);
    }

    [Fact]
    public async Task Apply_Upgrade_DoesNotShortenParentSubmitLot()
    {
        SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-10), Now.AddDays(20));
        var lot = SeedLot(CreditSource.AddOn, 5, Now.AddDays(80));
        lot.CreditType = CreditType.Submit;

        await _sut.ApplyPaidTransactionAsync(PaidTransaction(CreativePlanId), Plan(CreativePlanId), Now);

        Assert.Equal((5, (DateTime?)Now.AddDays(80)), (lot.Remaining, lot.ExpiresAt));
    }
}
