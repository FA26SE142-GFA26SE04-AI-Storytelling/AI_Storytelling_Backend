using StoryPlatform.Application.Features.PlanBenefits.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ReadingSessions;
using Xunit;

namespace StoryPlatform.UnitTests.Features.TokenQuota;

public class TokenQuotaServiceTests
{
    private const int OwnerId = 1;
    private const int ChildId = 10;

    private readonly InMemoryUnitOfWork _store = new();
    private readonly TokenQuotaService _sut;

    public TokenQuotaServiceTests()
    {
        _store.Seed(new UserAccount { Id = OwnerId, Role = UserRole.User, Status = AccountStatus.Active });
        _sut = new TokenQuotaService(_store);
    }

    private ChildProfile SeedChild(
        int id = ChildId, int ownerUserId = OwnerId, ChildProfileStatus status = ChildProfileStatus.Active) =>
        _store.Seed(new ChildProfile { Id = id, OwnerUserId = ownerUserId, Status = status });

    private CreditLot SeedLot(CreditSource source, int remaining, DateTime? expiresAt = null, int userId = OwnerId) =>
        _store.Seed(new CreditLot
        {
            UserId = userId,
            CreditType = CreditType.AI,
            Source = source,
            Total = Math.Max(remaining, 1),
            Remaining = remaining,
            ExpiresAt = expiresAt
        });

    private UserSubscription SeedSubscription(
        PlanType planType, string planName, SubscriptionStatus status, DateTime startAt, DateTime endAt) =>
        _store.Seed(new UserSubscription
        {
            UserId = OwnerId,
            PlanId = (int)planType + 1,
            Plan = new SubscriptionPlan { Id = (int)planType + 1, Name = planName, PlanType = planType },
            Status = status,
            StartAt = startAt,
            EndAt = endAt,
            PaymentId = _store.Items<UserSubscription>().Count + 1
        });

    // ---------- EnsureWithinQuotaAsync ----------

    [Fact]
    public async Task EnsureWithinQuotaAsync_NoLotsAndNoActiveChild_ThrowsConflict()
    {
        SeedChild(status: ChildProfileStatus.Draft);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.EnsureWithinQuotaAsync(ChildId));

        Assert.Empty(_store.Items<CreditLot>());
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_FirstCallWithActiveChild_GrantsOneTrialCredit()
    {
        SeedChild();

        await _sut.EnsureWithinQuotaAsync(ChildId);

        var lot = Assert.Single(_store.Items<CreditLot>());
        Assert.Equal((OwnerId, CreditSource.Trial, 1, 1), (lot.UserId, lot.Source, lot.Total, lot.Remaining));
        Assert.Null(lot.ExpiresAt);
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_TrialAlreadyUsed_DoesNotGrantAgain()
    {
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.EnsureWithinQuotaAsync(ChildId));

        Assert.Single(_store.Items<CreditLot>());
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_OnlyExpiredLots_ThrowsConflict()
    {
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);
        SeedLot(CreditSource.Cycle, remaining: 4, expiresAt: DateTime.UtcNow.AddDays(-1));

        var exception = await Assert.ThrowsAsync<ConflictException>(() => _sut.EnsureWithinQuotaAsync(ChildId));

        Assert.Equal("Bạn đã hết lượt tạo truyện AI. Hãy mua thêm lượt hoặc chọn gói có truyện AI.", exception.Message);
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_NonParentOwner_GetsNoTrialCredit()
    {
        _store.Seed(new UserAccount { Id = 2, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        SeedChild(id: 20, ownerUserId: 2);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.EnsureWithinQuotaAsync(20));

        Assert.Empty(_store.Items<CreditLot>());
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_ChildNotFound_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.EnsureWithinQuotaAsync(999));
    }

    // ---------- IncrementUsageAsync ----------

    [Fact]
    public async Task IncrementUsageAsync_ConsumesLotExpiringSoonestFirst()
    {
        SeedChild();
        var trial = SeedLot(CreditSource.Trial, remaining: 1);
        var cycle = SeedLot(CreditSource.Cycle, remaining: 4, expiresAt: DateTime.UtcNow.AddDays(10));
        var addOn = SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: DateTime.UtcNow.AddDays(3));

        await _sut.IncrementUsageAsync(ChildId, null);

        Assert.Equal((1, 4, 1), (trial.Remaining, cycle.Remaining, addOn.Remaining));
    }

    [Fact]
    public async Task IncrementUsageAsync_NonExpiringLotsAreUsedLast()
    {
        SeedChild();
        var legacy = SeedLot(CreditSource.Legacy, remaining: 5);
        var cycle = SeedLot(CreditSource.Cycle, remaining: 1, expiresAt: DateTime.UtcNow.AddDays(20));

        await _sut.IncrementUsageAsync(ChildId, null);
        await _sut.IncrementUsageAsync(ChildId, null);

        Assert.Equal((4, 0), (legacy.Remaining, cycle.Remaining));
    }

    [Fact]
    public async Task IncrementUsageAsync_NoUsableLot_ThrowsConflict()
    {
        SeedChild();
        var spent = SeedLot(CreditSource.Trial, remaining: 0);
        var expired = SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: DateTime.UtcNow.AddMinutes(-1));

        await Assert.ThrowsAsync<ConflictException>(() => _sut.IncrementUsageAsync(ChildId, null));

        Assert.Equal((0, 2), (spent.Remaining, expired.Remaining));
    }

    [Fact]
    public async Task IncrementUsageAsync_AcquiresAccountLock()
    {
        SeedChild();
        SeedLot(CreditSource.Legacy, remaining: 1);

        await _sut.IncrementUsageAsync(ChildId, null);

        Assert.Equal([$"lock:{OwnerId}"], _store.Calls);
    }

    [Fact]
    public async Task TwoRequestsWithOneCreditLeft_SecondIsRejected()
    {
        SeedChild();
        SeedLot(CreditSource.Legacy, remaining: 1);

        await _sut.IncrementUsageAsync(ChildId, null);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.IncrementUsageAsync(ChildId, null));
    }

    [Fact]
    public async Task TwoChildrenOfSameOwner_ShareOneBalance()
    {
        SeedChild();
        SeedChild(id: 11);
        SeedLot(CreditSource.Trial, remaining: 1);

        await _sut.EnsureWithinQuotaAsync(ChildId);
        await _sut.IncrementUsageAsync(ChildId, null);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.EnsureWithinQuotaAsync(11));
    }

    // ---------- GrantAsync ----------

    [Fact]
    public async Task GrantAsync_CreatesLotWithGivenSourceAndExpiry()
    {
        var expiresAt = DateTime.UtcNow.AddMonths(1);

        var granted = await _sut.GrantAsync(OwnerId, CreditSource.Cycle, 4, expiresAt, paymentId: 7);

        Assert.True(granted);
        var lot = Assert.Single(_store.Items<CreditLot>());
        Assert.Equal(
            (OwnerId, CreditType.AI, CreditSource.Cycle, 4, 4, (DateTime?)expiresAt, (int?)7),
            (lot.UserId, lot.CreditType, lot.Source, lot.Total, lot.Remaining, lot.ExpiresAt, lot.PaymentId));
    }

    [Fact]
    public async Task GrantAsync_SamePaymentIdTwice_GrantsOnce()
    {
        var first = await _sut.GrantAsync(OwnerId, CreditSource.AddOn, 2, DateTime.UtcNow.AddDays(5), paymentId: 7);
        var second = await _sut.GrantAsync(OwnerId, CreditSource.AddOn, 2, DateTime.UtcNow.AddDays(5), paymentId: 7);

        Assert.True(first);
        Assert.False(second);
        Assert.Single(_store.Items<CreditLot>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task GrantAsync_NonPositiveAmount_GrantsNothing(int amount)
    {
        var granted = await _sut.GrantAsync(OwnerId, CreditSource.Cycle, amount, null, paymentId: 7);

        Assert.False(granted);
        Assert.Empty(_store.Items<CreditLot>());
    }

    // ---------- GetMyQuotaAsync ----------

    [Fact]
    public async Task GetMyQuota_ReadsRule_UsedCountsReads()
    {
        SeedChild();
        var now = DateTime.UtcNow;
        var cycle = SeedSubscription(PlanType.Reading, "Gói Đọc", SubscriptionStatus.Active,
            now.AddDays(-4), now.AddDays(26));
        _store.Seed(new PaymentTransaction
        {
            Id = cycle.PaymentId, PlanId = cycle.PlanId, PayerUserId = OwnerId,
            NewLibraryStoriesLimit = 60, LibraryLimitRule = LibraryLimitRule.Reads
        });
        _store.Seed(new Story { Id = 70, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready });
        _store.Seed(new ReadingSession { Id = 1, ChildProfileId = ChildId, StoryId = 70, StartedAt = now.AddDays(-2) });
        _store.Seed(new ReadingSession { Id = 2, ChildProfileId = ChildId, StoryId = 70, StartedAt = now.AddDays(-1) });
        var settings = new PlanSettingsProvider(_store);
        var sut = new TokenQuotaService(_store, planSettings: settings,
            planBenefits: new PlanBenefitService(_store, settings, new ManualTimeProvider(now)),
            planUsage: new PlanUsageService(_store));

        var quota = await sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal("Reads", quota.Benefits!.LibraryLimitRule);
        Assert.Equal(2, quota.NewLibraryStoriesUsed);
    }

    [Fact]
    public async Task GetMyQuota_OpensRule_UsedCountsSessions()
    {
        SeedChild();
        var now = DateTime.UtcNow;
        var cycle = SeedSubscription(PlanType.Reading, "Gói Đọc", SubscriptionStatus.Active,
            now.AddDays(-4), now.AddDays(26));
        _store.Seed(new PaymentTransaction
        {
            Id = cycle.PaymentId, PlanId = cycle.PlanId, PayerUserId = OwnerId,
            NewLibraryStoriesLimit = 60, LibraryLimitRule = LibraryLimitRule.Opens
        });
        _store.Seed(new Story { Id = 70, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready });
        _store.Seed(new ReadingSession { Id = 1, ChildProfileId = ChildId, StoryId = 70, StartedAt = now.AddDays(-1) });
        _store.Seed(new ReadingSession { Id = 2, ChildProfileId = ChildId, StoryId = 70, StartedAt = now.AddDays(-1) });
        var settings = new PlanSettingsProvider(_store);
        var sut = new TokenQuotaService(_store, planSettings: settings,
            planBenefits: new PlanBenefitService(_store, settings, new ManualTimeProvider(now)),
            planUsage: new PlanUsageService(_store));

        var quota = await sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal("Opens", quota.Benefits!.LibraryLimitRule);
        Assert.Equal(2, quota.NewLibraryStoriesUsed);
    }

    [Fact]
    public async Task GetMyQuota_ReadingCycle_ReturnsUsedInCycleAndBenefitsWindow()
    {
        SeedChild();
        var now = DateTime.UtcNow;
        var weekStart = VietnamTime.StartOfWeekUtc(now);
        var cycleStart = weekStart.AddDays(-14);
        var cycle = SeedSubscription(PlanType.Reading, "Gói Đọc", SubscriptionStatus.Active,
            cycleStart, cycleStart.AddMonths(1));
        _store.Seed(new PaymentTransaction
        {
            Id = cycle.PaymentId, PlanId = cycle.PlanId, PayerUserId = OwnerId, NewLibraryStoriesLimit = 24
        });
        DateTime[] firstOpens =
        [
            cycleStart.AddDays(-2), cycleStart.AddDays(-1), cycleStart, cycleStart.AddDays(1),
            weekStart.AddDays(-1), weekStart, weekStart
        ];
        for (var index = 0; index < firstOpens.Length; index++)
        {
            var storyId = index + 70;
            _store.Seed(new Story { Id = storyId, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready });
            _store.Seed(new ReadingSession { Id = index + 1, ChildProfileId = ChildId, StoryId = storyId, StartedAt = firstOpens[index] });
        }

        var settings = new PlanSettingsProvider(_store);
        var sut = new TokenQuotaService(_store, planSettings: settings,
            planBenefits: new PlanBenefitService(_store, settings, new ManualTimeProvider(now)),
            planUsage: new PlanUsageService(_store));

        var quota = await sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal(5, quota.NewLibraryStoriesUsed);
        Assert.Equal(2, quota.NewLibraryStoriesThisWeek);
        Assert.NotNull(quota.Benefits);
        Assert.Equal(24, quota.Benefits.WeeklyNewLibraryStories);
        Assert.Equal("Cycle", quota.Benefits.NewLibraryStoriesPeriod);
        Assert.Equal(cycle.StartAt, quota.Benefits.NewLibraryStoriesPeriodStart);
        Assert.Equal(cycle.EndAt, quota.Benefits.NewLibraryStoriesResetsAt);
    }

    [Fact]
    public async Task GetMyQuotaAsync_SplitsCreditsBySource()
    {
        var now = DateTime.UtcNow;
        SeedLot(CreditSource.Trial, remaining: 1);
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: now.AddDays(12));
        SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: now.AddDays(12));
        SeedLot(CreditSource.Legacy, remaining: 5);
        SeedLot(CreditSource.Cycle, remaining: 4, expiresAt: now.AddDays(-2));
        SeedSubscription(PlanType.Creative, "Gói Sáng tạo", SubscriptionStatus.Active, now.AddDays(-18), now.AddDays(12));
        SeedSubscription(PlanType.Reading, "Gói Đọc", SubscriptionStatus.Scheduled, now.AddDays(12), now.AddDays(42));

        var result = await _sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal(
            (1, 3, 2, 5, 11),
            (result.TrialCredits, result.CycleCredits, result.AddOnCredits, result.OtherCredits, result.TotalRemaining));
        Assert.Equal(("Creative", "Gói Sáng tạo"), (result.Plan!.PlanType, result.Plan.PlanName));
        Assert.Equal(now.AddDays(12), result.Plan.EndAt);
        Assert.Equal(("Reading", "Gói Đọc"), (result.NextPlan!.PlanType, result.NextPlan.PlanName));
    }

    [Fact]
    public async Task GetMyQuotaAsync_FreeAccount_PlanIsNull()
    {
        var result = await _sut.GetMyQuotaAsync(OwnerId);

        Assert.Null(result.Plan);
        Assert.Null(result.NextPlan);
        Assert.Null(result.AddOnCreditsExpiresAt);
        Assert.Equal(0, result.TotalRemaining);
    }

    [Fact]
    public async Task GetMyQuotaAsync_AddOnCreditsExpiresAt_IsEarliestUsableAddOnLot_EvenWithoutPlan()
    {
        var now = DateTime.UtcNow;
        SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(60));
        SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(30));
        SeedLot(CreditSource.AddOn, remaining: 0, expiresAt: now.AddDays(5));
        SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(-1));
        SeedLot(CreditSource.Cycle, remaining: 1, expiresAt: now.AddDays(2));

        var result = await _sut.GetMyQuotaAsync(OwnerId);

        Assert.Null(result.Plan);
        Assert.Equal((2, (DateTime?)now.AddDays(30)), (result.AddOnCredits, result.AddOnCreditsExpiresAt));
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_PlanEnded_AddOnLotStillUsable()
    {
        var now = DateTime.UtcNow;
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);
        SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(40));
        SeedSubscription(PlanType.Creative, "Gói Sáng tạo", SubscriptionStatus.Expired, now.AddDays(-50), now.AddDays(-20));

        await _sut.EnsureWithinQuotaAsync(ChildId);
    }

    [Fact]
    public async Task GetMyQuotaAsync_ActiveRowPastItsEnd_IsNotTheCurrentPlan()
    {
        var now = DateTime.UtcNow;
        SeedSubscription(PlanType.Reading, "Gói Đọc", SubscriptionStatus.Active, now.AddMonths(-1), now.AddMinutes(-1));

        var result = await _sut.GetMyQuotaAsync(OwnerId);

        Assert.Null(result.Plan);
    }

    [Fact]
    public async Task GetMyQuotaAsync_ParentWithActiveChild_SeesTrialCredit()
    {
        SeedChild();

        var result = await _sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal((1, 1), (result.TrialCredits, result.TotalRemaining));
    }

    // ---------- GetStatusForChildAsync ----------

    [Fact]
    public async Task GetStatusForChildAsync_Owner_ReturnsAccountBalance()
    {
        var now = DateTime.UtcNow;
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);
        SeedLot(CreditSource.Cycle, remaining: 4, expiresAt: now.AddDays(9));
        SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: now.AddDays(9));
        SeedSubscription(PlanType.Creative, "Gói Sáng tạo", SubscriptionStatus.Active, now.AddDays(-21), now.AddDays(9));

        var result = await _sut.GetStatusForChildAsync(OwnerId, ChildId);

        Assert.False(result.IsUnlimited);
        Assert.Equal((6, 6, 0), (result.Remaining, result.QuotaLimit, result.QuotaUsed));
        Assert.Equal(DateOnly.FromDateTime(now.AddDays(9)), result.PeriodEnd);
    }

    [Fact]
    public async Task GetStatusForChildAsync_NonOwnerNonAdmin_ThrowsForbidden()
    {
        SeedChild();
        _store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetStatusForChildAsync(2, ChildId));
    }

    [Fact]
    public async Task GetStatusForChildAsync_Administrator_Allowed()
    {
        SeedChild();
        SeedLot(CreditSource.Legacy, remaining: 3);
        _store.Seed(new UserAccount { Id = 2, Role = UserRole.Administrator, Status = AccountStatus.Active });

        var result = await _sut.GetStatusForChildAsync(2, ChildId);

        Assert.Equal(4, result.Remaining);
    }

    [Fact]
    public async Task GetStatusForChildAsync_SuspendedAdministrator_ThrowsForbidden()
    {
        SeedChild();
        _store.Seed(new UserAccount { Id = 2, Role = UserRole.Administrator, Status = AccountStatus.Suspended });

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetStatusForChildAsync(2, ChildId));
    }

    // ---------- Admin: AdjustAsync (UC-L2-08) ----------

    private const int AdminId = 90;

    private void SeedAdmin() =>
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, FullName = "Quản trị" });

    private static AdjustCreditsRequestDto Adjust(int amount, string? reason = "Bù lỗi sinh truyện", int userId = OwnerId) =>
        new() { UserId = userId, Amount = amount, Reason = reason! };

    [Fact]
    public async Task AdjustAsync_Grant_CreatesNonExpiringAdminLot_AndRecordsAdjustment()
    {
        SeedAdmin();
        _store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        SeedLot(CreditSource.Legacy, remaining: 5, userId: 2);

        var result = await _sut.AdjustAsync(AdminId, Adjust(3));

        var lot = Assert.Single(_store.Items<CreditLot>(), item => item.UserId == OwnerId);
        Assert.Equal((CreditSource.AdminAdjust, 3, 3, (DateTime?)null), (lot.Source, lot.Total, lot.Remaining, lot.ExpiresAt));
        var adjustment = Assert.Single(_store.Items<CreditAdjustment>());
        Assert.Equal((OwnerId, 3, "Bù lỗi sinh truyện", AdminId), (adjustment.UserId, adjustment.Amount, adjustment.Reason, adjustment.AdminId));
        Assert.Equal(
            (adjustment.Id, 3, (int?)3, "Quản trị"),
            (result.Id, result.Amount, result.TotalRemainingAfter, result.AdminName));
        Assert.Equal(5, _store.Items<CreditLot>().Single(item => item.UserId == 2).Remaining);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AdjustAsync_MissingReason_ThrowsBadRequest(string? reason)
    {
        SeedAdmin();

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(3, reason)));

        Assert.Empty(_store.Items<CreditLot>());
        Assert.Empty(_store.Items<CreditAdjustment>());
    }

    [Fact]
    public async Task AdjustAsync_ReasonLongerThan500_ThrowsBadRequest()
    {
        SeedAdmin();

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(3, new string('a', 501))));
    }

    [Fact]
    public async Task AdjustAsync_ZeroAmount_ThrowsBadRequest()
    {
        SeedAdmin();

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(0)));
    }

    [Fact]
    public async Task AdjustAsync_UserNotFound_ThrowsNotFound()
    {
        SeedAdmin();

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.AdjustAsync(AdminId, Adjust(3, userId: 999)));
    }

    [Theory]
    [InlineData(UserRole.ContentCreator)]
    [InlineData(UserRole.Administrator)]
    [InlineData(UserRole.Moderator)]
    public async Task AdjustAsync_NonParentAccount_ThrowsBadRequest(UserRole role)
    {
        SeedAdmin();
        _store.Seed(new UserAccount { Id = 2, Role = role, Status = AccountStatus.Active });

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(3, userId: 2)));

        Assert.Empty(_store.Items<CreditLot>());
    }

    [Fact]
    public async Task AdjustAsync_Deduct_TakesFromSoonestExpiringLotsFirst()
    {
        SeedAdmin();
        var legacy = SeedLot(CreditSource.Legacy, remaining: 5);
        var cycle = SeedLot(CreditSource.Cycle, remaining: 4, expiresAt: DateTime.UtcNow.AddDays(10));
        var addOn = SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: DateTime.UtcNow.AddDays(3));

        var result = await _sut.AdjustAsync(AdminId, Adjust(-3, "Thu hồi lượt cấp nhầm"));

        Assert.Equal((0, 3, 5), (addOn.Remaining, cycle.Remaining, legacy.Remaining));
        Assert.Equal(8, result.TotalRemainingAfter);
        Assert.Equal(-3, Assert.Single(_store.Items<CreditAdjustment>()).Amount);
        Assert.Equal(3, _store.Items<CreditLot>().Count);
    }

    [Fact]
    public async Task AdjustAsync_DeductMoreThanRemaining_ThrowsBadRequestAndChangesNothing()
    {
        SeedAdmin();
        var lot = SeedLot(CreditSource.Legacy, remaining: 2);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(-3)));

        Assert.Contains("chỉ còn 2 lượt", error.Message);
        Assert.Equal(2, lot.Remaining);
        Assert.Empty(_store.Items<CreditAdjustment>());
        Assert.Equal("rollback", _store.Calls.Last());
    }

    [Fact]
    public async Task AdjustAsync_DeductIgnoresExpiredLots()
    {
        SeedAdmin();
        var expired = SeedLot(CreditSource.Cycle, remaining: 4, expiresAt: DateTime.UtcNow.AddDays(-1));
        var live = SeedLot(CreditSource.Legacy, remaining: 1);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(-2)));

        Assert.Equal((4, 1), (expired.Remaining, live.Remaining));
    }

    [Fact]
    public async Task AdjustAsync_DeductExactlyAllRemaining_LeavesZero()
    {
        SeedAdmin();
        SeedLot(CreditSource.Legacy, remaining: 2);

        var result = await _sut.AdjustAsync(AdminId, Adjust(-2));

        Assert.Equal(0, result.TotalRemainingAfter);
    }

    [Fact]
    public async Task AdjustAsync_RunsInTransactionWithAccountLock()
    {
        SeedAdmin();

        await _sut.AdjustAsync(AdminId, Adjust(1));

        Assert.Equal(["begin", $"lock:{OwnerId}", "commit"], _store.Calls);
    }

    [Fact]
    public async Task AdjustAsync_WritesAuditWithBeforeAndAfterTotals()
    {
        SeedAdmin();
        SeedLot(CreditSource.Legacy, remaining: 2);
        var audit = new Mock<IAuditLogWriter>();
        object? before = null, after = null;
        audit.Setup(writer => writer.LogAsync(
                AdminId, "CreditAdjusted", nameof(CreditAdjustment), It.IsAny<int>(),
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((int? _, string _, string _, int _, object? b, object? a, CancellationToken _) => (before, after) = (b, a));
        var sut = new TokenQuotaService(_store, audit.Object);

        await sut.AdjustAsync(AdminId, Adjust(3));

        Assert.Contains("\"totalRemaining\":2", System.Text.Json.JsonSerializer.Serialize(before));
        var afterJson = System.Text.Json.JsonSerializer.Serialize(after);
        Assert.Contains("\"totalRemaining\":5", afterJson);
        Assert.Contains("\"amount\":3", afterJson);
    }

    [Theory]
    [InlineData(3, 5)]
    [InlineData(-2, 0)]
    public async Task AdjustAsync_NotifiesParentOnceAfterCommit(int amount, int totalRemaining)
    {
        SeedAdmin();
        SeedLot(CreditSource.Legacy, remaining: 2);
        var notifications = new Mock<StoryPlatform.Application.Features.Notifications.Interfaces.INotificationService>();
        string? payload = null, lastCall = null;
        notifications.Setup(n => n.CreateAsync(
                OwnerId, NotificationType.CreditAdjusted, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((int _, NotificationType _, string? json, CancellationToken _) =>
                (payload, lastCall) = (json, _store.Calls.Last()));
        var sut = new TokenQuotaService(_store, notifications: notifications.Object);

        await sut.AdjustAsync(AdminId, Adjust(amount));

        notifications.Verify(n => n.CreateAsync(
            OwnerId, NotificationType.CreditAdjusted, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        notifications.VerifyNoOtherCalls();
        Assert.Equal("commit", lastCall);
        using var json = System.Text.Json.JsonDocument.Parse(payload!);
        Assert.Equal(amount, json.RootElement.GetProperty("amount").GetInt32());
        Assert.Equal(totalRemaining, json.RootElement.GetProperty("totalRemaining").GetInt32());
        Assert.Equal("Bù lỗi sinh truyện", json.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task AdjustAsync_RejectedDeduction_DoesNotNotify()
    {
        SeedAdmin();
        SeedLot(CreditSource.Legacy, remaining: 2);
        var notifications = new Mock<StoryPlatform.Application.Features.Notifications.Interfaces.INotificationService>();
        var sut = new TokenQuotaService(_store, notifications: notifications.Object);

        await Assert.ThrowsAsync<BadRequestException>(() => sut.AdjustAsync(AdminId, Adjust(-3)));

        notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetMyQuotaAsync_AdminLotsCountAsOtherCredits()
    {
        SeedAdmin();
        SeedLot(CreditSource.Legacy, remaining: 2);
        await _sut.AdjustAsync(AdminId, Adjust(3));

        var result = await _sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal((5, 5), (result.OtherCredits, result.TotalRemaining));
    }

    [Fact]
    public async Task AdminGrantedCredit_CanBeUsedToCreateAStory()
    {
        SeedAdmin();
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);
        await _sut.AdjustAsync(AdminId, Adjust(1));

        await _sut.EnsureWithinQuotaAsync(ChildId);
        await _sut.IncrementUsageAsync(ChildId, null);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.EnsureWithinQuotaAsync(ChildId));
    }

    // ---------- Admin: ListAdjustmentsAsync / GetQuotaForUserAsync ----------

    [Fact]
    public async Task ListAdjustmentsAsync_FiltersByUserNewestFirst()
    {
        SeedAdmin();
        _store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var now = DateTime.UtcNow;
        _store.Seed(new CreditAdjustment { UserId = OwnerId, Amount = 2, Reason = "cũ", AdminId = AdminId, CreatedAt = now.AddDays(-2) });
        _store.Seed(new CreditAdjustment { UserId = 2, Amount = 9, Reason = "người khác", AdminId = AdminId, CreatedAt = now.AddDays(-1) });
        _store.Seed(new CreditAdjustment { UserId = OwnerId, Amount = -1, Reason = "mới", AdminId = AdminId, CreatedAt = now });

        var mine = await _sut.ListAdjustmentsAsync(OwnerId, pageIndex: 1, pageSize: 20);
        var all = await _sut.ListAdjustmentsAsync(null, pageIndex: 1, pageSize: 20);

        Assert.Equal(["mới", "cũ"], mine.Items.Select(item => item.Reason));
        Assert.Equal("Quản trị", mine.Items[0].AdminName);
        Assert.Null(mine.Items[0].TotalRemainingAfter);
        Assert.Equal(3, all.TotalCount);
    }

    [Fact]
    public async Task GetQuotaForUserAsync_ReturnsBalanceWithoutGrantingTrial()
    {
        SeedChild();

        var result = await _sut.GetQuotaForUserAsync(OwnerId);

        Assert.Equal(0, result.TotalRemaining);
        Assert.Empty(_store.Items<CreditLot>());
    }

    [Fact]
    public async Task GetQuotaForUserAsync_UserNotFound_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetQuotaForUserAsync(999));
    }
    // ---------- Lịch sử trừ lượt (credit_usages) ----------

    [Fact]
    public async Task IncrementUsageAsync_RecordsOneUsageAgainstTheConsumedLot()
    {
        SeedChild();
        SeedLot(CreditSource.Legacy, remaining: 5);
        var addOn = SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: DateTime.UtcNow.AddDays(3));

        await _sut.IncrementUsageAsync(ChildId, null);

        var usage = Assert.Single(_store.Items<CreditUsage>());
        Assert.Equal(
            (OwnerId, addOn.Id, 1, CreditUsageReason.StoryRequest),
            (usage.UserId, usage.LotId, usage.Amount, usage.Reason));
    }

    [Fact]
    public async Task IncrementUsageAsync_NoUsableLot_RecordsNothing()
    {
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.IncrementUsageAsync(ChildId, null));

        Assert.Empty(_store.Items<CreditUsage>());
    }

    [Fact]
    public async Task AdjustAsync_Deduct_RecordsUsagePerLotTouched()
    {
        SeedAdmin();
        var legacy = SeedLot(CreditSource.Legacy, remaining: 5);
        var addOn = SeedLot(CreditSource.AddOn, remaining: 2, expiresAt: DateTime.UtcNow.AddDays(3));

        await _sut.AdjustAsync(AdminId, Adjust(-3, "Thu hồi lượt cấp nhầm"));

        Assert.Equal(
            [(addOn.Id, 2), (legacy.Id, 1)],
            _store.Items<CreditUsage>().Select(usage => (usage.LotId, usage.Amount)));
        Assert.All(_store.Items<CreditUsage>(), usage => Assert.Equal(CreditUsageReason.AdminDeduction, usage.Reason));
    }

    [Fact]
    public async Task AdjustAsync_Grant_RecordsNoUsage()
    {
        SeedAdmin();

        await _sut.AdjustAsync(AdminId, Adjust(3));

        Assert.Empty(_store.Items<CreditUsage>());
    }

    [Fact]
    public async Task AdjustAsync_RejectedDeduction_RecordsNoUsage()
    {
        SeedAdmin();
        SeedLot(CreditSource.Legacy, remaining: 1);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.AdjustAsync(AdminId, Adjust(-2)));

        Assert.Empty(_store.Items<CreditUsage>());
    }

    [Fact]
    public async Task EnsureWithinQuotaAsync_UsesConfiguredTrialCredits()
    {
        SeedChild();
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, TrialAiCredits = 2 });

        await new TokenQuotaService(_store, planSettings: new PlanSettingsProvider(_store)).EnsureWithinQuotaAsync(ChildId);

        Assert.Equal(2, Assert.Single(_store.Items<CreditLot>()).Total);
    }

    [Fact]
    public async Task GetMyQuota_IncludesBenefitsAndUsage()
    {
        SeedChild();
        _store.Seed(new Story { Id = 70, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready });
        _store.Seed(new ReadingSession { Id = 1, ChildProfileId = ChildId, StoryId = 70, StartedAt = DateTime.UtcNow });
        _store.Seed(new StoryAssistanceTask { Id = 1, OwnerUserId = OwnerId, CreatedAt = DateTime.UtcNow });
        var settings = new PlanSettingsProvider(_store);
        var sut = new TokenQuotaService(_store, planSettings: settings,
            planBenefits: new PlanBenefitService(_store, settings), planUsage: new PlanUsageService(_store));

        var quota = await sut.GetMyQuotaAsync(OwnerId);

        Assert.Equal(("Free", 1, (int?)7, 1, 1),
            (quota.Benefits!.Tier, quota.Benefits.MaxChildProfiles, quota.Benefits.WeeklyNewLibraryStories,
                quota.NewLibraryStoriesThisWeek, quota.WritingAssistsToday));
    }

    // ---------- Giữ – trừ – trả lượt AI (UC-L2-09) ----------

    private Story SeedStory(int id = 100) =>
        _store.Seed(new Story { Id = id, AuthorUserId = OwnerId, ChildProfileId = ChildId, Scope = StoryScope.Parent });

    private async Task<int> RemainingAsync() => (await _sut.GetQuotaForUserAsync(OwnerId)).TotalRemaining;

    [Fact]
    public async Task Hold_TakesOneCreditAndLinksTheStory()
    {
        SeedChild();
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();

        await _sut.IncrementUsageAsync(ChildId, story);

        var usage = Assert.Single(_store.Items<CreditUsage>());
        Assert.Equal((story.Id, (DateTime?)null, (DateTime?)null), (usage.StoryId, usage.ConsumedAt, usage.RefundedAt));
        Assert.Equal(2, await RemainingAsync());
    }

    [Fact]
    public async Task Hold_SecondRequestWhileTheFirstIsRunning_Is409()
    {
        // AC1: còn 1 lượt, gửi 2 yêu cầu liên tiếp → yêu cầu thứ 2 bị 409 vì lượt đang được giữ.
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 1);

        await _sut.IncrementUsageAsync(ChildId, SeedStory(100));

        await Assert.ThrowsAsync<ConflictException>(() => _sut.IncrementUsageAsync(ChildId, SeedStory(101)));
    }

    [Fact]
    public async Task Consume_KeepsTheCreditSpentAndIsIdempotent()
    {
        // AC2: sinh lại dàn ý rồi sinh xong nội dung → chỉ tính 1 lượt.
        SeedChild();
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);

        await TokenQuotaService.ConsumeStoryCreditAsync(_store, story.Id, default);
        await _store.SaveChangesAsync();
        await TokenQuotaService.ConsumeStoryCreditAsync(_store, story.Id, default);

        Assert.NotNull(Assert.Single(_store.Items<CreditUsage>()).ConsumedAt);
        Assert.Equal(2, await RemainingAsync());
    }

    [Fact]
    public async Task Release_ReturnsTheCreditToTheSameLotOnlyOnce()
    {
        // AC3: job AI lỗi giữa chừng → vẫn còn đủ lượt.
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);

        await TokenQuotaService.ReleaseStoryCreditAsync(_store, story.Id, default);
        await TokenQuotaService.ReleaseStoryCreditAsync(_store, story.Id, default);

        Assert.Equal(3, lot.Remaining);
        Assert.NotNull(Assert.Single(_store.Items<CreditUsage>()).RefundedAt);
        Assert.Contains($"lock:{OwnerId}", _store.Calls);
    }

    [Fact]
    public async Task Release_AfterContentWasGenerated_DoesNotRefund()
    {
        // AC4: AI sinh xong nội dung, phụ huynh từ chối → không hoàn lượt.
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        await TokenQuotaService.ConsumeStoryCreditAsync(_store, story.Id, default);
        await _store.SaveChangesAsync();

        await TokenQuotaService.ReleaseStoryCreditAsync(_store, story.Id, default);

        Assert.Equal(2, lot.Remaining);
        Assert.Null(Assert.Single(_store.Items<CreditUsage>()).RefundedAt);
    }

    [Fact]
    public async Task HoldForRetry_AfterRelease_HoldsAgain()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        await TokenQuotaService.ReleaseStoryCreditAsync(_store, story.Id, default);

        var held = await _sut.HoldStoryCreditForRetryAsync(story.Id);

        Assert.True(held);
        Assert.Equal(2, lot.Remaining);
        Assert.Single(_store.Items<CreditUsage>(), usage => usage.StoryId == story.Id && usage.RefundedAt == null);
    }

    [Fact]
    public async Task HoldForRetry_StillHeldOrNeverCharged_DoesNothing()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var held = SeedStory(100);
        var legacy = SeedStory(101);
        await _sut.IncrementUsageAsync(ChildId, held);

        Assert.False(await _sut.HoldStoryCreditForRetryAsync(held.Id));
        Assert.False(await _sut.HoldStoryCreditForRetryAsync(legacy.Id));
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task HoldForRetry_OutOfCredits_Is409()
    {
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 1);
        var story = SeedStory(100);
        await _sut.IncrementUsageAsync(ChildId, story);
        await TokenQuotaService.ReleaseStoryCreditAsync(_store, story.Id, default);
        await _sut.IncrementUsageAsync(ChildId, SeedStory(101));

        await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditForRetryAsync(story.Id));
    }

    // ---------- Job dọn lượt bị giữ của truyện bỏ dở (UC-L2-09) ----------

    private static readonly TimeSpan MaxHoldAge = TimeSpan.FromDays(7);
    private static DateTime Later => DateTime.UtcNow.AddDays(8);

    private (TokenQuotaService Sut, Mock<IAuditLogWriter> Audit, Mock<StoryPlatform.Application.Features.Notifications.Interfaces.INotificationService> Notifications) SweepSut()
    {
        var audit = new Mock<IAuditLogWriter>();
        var notifications = new Mock<StoryPlatform.Application.Features.Notifications.Interfaces.INotificationService>();
        return (new TokenQuotaService(_store, audit.Object, notifications: notifications.Object), audit, notifications);
    }

    [Fact]
    public async Task Sweep_AbandonedHoldOlderThanTheLimit_IsRefundedNotifiedAndAudited()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var story = SeedStory();
        story.Title = "Chú mèo lạc";
        await _sut.IncrementUsageAsync(ChildId, story);
        var (sut, audit, notifications) = SweepSut();

        Assert.Equal(1, await sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));

        Assert.Equal(3, lot.Remaining);
        var usage = Assert.Single(_store.Items<CreditUsage>());
        Assert.NotNull(usage.RefundedAt);
        Assert.Contains($"lock:{story.Id}", _store.Calls);
        notifications.Verify(n => n.CreateAsync(OwnerId, NotificationType.StoryCreditReleased,
            It.Is<string>(json => json.Contains("\"storyId\":100") && json.Contains("\"credits\":1") && json.Contains("abandoned")), It.IsAny<CancellationToken>()), Times.Once);
        audit.Verify(a => a.LogAsync(null, "StoryCreditHoldReleased", nameof(CreditUsage), usage.Id,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);

        // Chạy lại không trả lần nữa.
        Assert.Equal(0, await sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));
        Assert.Equal(3, lot.Remaining);
    }

    [Fact]
    public async Task Sweep_FailureWhileReleasingAStory_RollsBackAndRethrows()
    {
        SeedChild();
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        var (sut, _, notifications) = SweepSut();
        notifications
            .Setup(n => n.CreateAsync(It.IsAny<int>(), NotificationType.StoryCreditReleased, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("notification down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));

        Assert.Equal("rollback", _store.Calls[^1]);
        Assert.DoesNotContain("commit", _store.Calls);
    }

    [Fact]
    public async Task Sweep_RecentHoldOrRecentlyTouchedStory_IsKept()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var recent = SeedStory(100);
        await _sut.IncrementUsageAsync(ChildId, recent);
        var touched = SeedStory(101);
        await _sut.IncrementUsageAsync(ChildId, touched);
        touched.UpdatedAt = Later.AddDays(-1);                 // phụ huynh vừa sửa dàn ý

        Assert.Equal(0, await _sut.ReleaseStaleHoldsAsync(DateTime.UtcNow.AddDays(6), MaxHoldAge));
        Assert.Equal(1, await SweepSut().Sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));   // chỉ truyện 100 được trả

        Assert.Equal(2, lot.Remaining);
        Assert.Null(_store.Items<CreditUsage>().Single(usage => usage.StoryId == 101).RefundedAt);
    }

    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    [InlineData(GenerationJobStatus.WaitingForModeration)]
    public async Task Sweep_StoryWithAJobStillRunningOrAwaitingModeration_IsKept(GenerationJobStatus status)
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        _store.Seed(new StoryGenerationJob { Id = 900, StoryId = story.Id, Operation = GenerationJobOperation.GenerateContent, Status = status });

        Assert.Equal(0, await SweepSut().Sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task Sweep_StoryWhoseInputIsStillBeingChecked_IsKept()
    {
        SeedChild();
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        _store.Seed(new StoryGenerationRequest { Id = 50, StoryId = story.Id, Status = GenerationInputStatus.CheckingInput });

        Assert.Equal(0, await SweepSut().Sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));
    }

    [Fact]
    public async Task Sweep_ConsumedCreditIsNeverRefunded()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        await TokenQuotaService.ConsumeStoryCreditAsync(_store, story.Id, default);

        Assert.Equal(0, await SweepSut().Sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task Sweep_ThenResumingTheStory_HoldsACreditAgain()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(30));
        var story = SeedStory();
        await _sut.IncrementUsageAsync(ChildId, story);
        await SweepSut().Sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge);

        // Phụ huynh quay lại duyệt dàn ý: giữ lại 1 lượt, nên truyện không được sinh miễn phí.
        Assert.True(await _sut.HoldStoryCreditForRetryAsync(story.Id));

        Assert.Equal(2, lot.Remaining);
        Assert.Single(_store.Items<CreditUsage>(), usage => usage.StoryId == story.Id && usage.RefundedAt == null);
    }

    // ---------- Truyện viết tay / truyện có sẵn: 1 lượt cho cả truyện (chuyển thể, media) ----------

    private Story SeedManualStory(int id = 200, StoryScope scope = StoryScope.Parent, int author = OwnerId) =>
        _store.Seed(new Story
        {
            Id = id, AuthorUserId = author, ChildProfileId = scope == StoryScope.Parent ? ChildId : null, Scope = scope,
            Source = StorySource.Manual
        });

    private int HeldOrConsumed(int storyId) =>
        _store.Items<CreditUsage>().Count(usage => usage.StoryId == storyId && usage.RefundedAt == null);

    [Fact]
    public async Task HoldOnce_FirstAiOperationHoldsOneCredit_LaterOperationsOfTheStoryAreFree()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Trial, remaining: 2);
        var story = SeedManualStory();

        Assert.True(await _sut.HoldStoryCreditOnceAsync(story.Id));     // ví dụ: chuyển thể
        Assert.False(await _sut.HoldStoryCreditOnceAsync(story.Id));    // media khi lượt còn đang giữ
        await TokenQuotaService.ConsumeStoryCreditAsync(_store, story.Id, default);
        Assert.False(await _sut.HoldStoryCreditOnceAsync(story.Id));    // media / gói khác sau khi đã trừ

        Assert.Equal(1, lot.Remaining);
        var usage = Assert.Single(_store.Items<CreditUsage>(), item => item.StoryId == story.Id);
        Assert.NotNull(usage.ConsumedAt);
        Assert.Contains($"lock:{OwnerId}", _store.Calls);
    }

    [Fact]
    public async Task HoldOnce_AfterTheHoldWasReleased_HoldsAgain()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Trial, remaining: 2);
        var story = SeedManualStory();
        await _sut.HoldStoryCreditOnceAsync(story.Id);
        await TokenQuotaService.ReleaseStoryCreditAsync(_store, story.Id, default);
        Assert.Equal(2, lot.Remaining);

        Assert.True(await _sut.HoldStoryCreditOnceAsync(story.Id));

        Assert.Equal(1, lot.Remaining);
        Assert.Equal(1, HeldOrConsumed(story.Id));
    }

    [Fact]
    public async Task HoldOnce_OutOfCredits_Is409AndHoldsNothing()
    {
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 0);
        var story = SeedManualStory();

        await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditOnceAsync(story.Id));

        Assert.Equal(0, HeldOrConsumed(story.Id));
    }

    [Fact]
    public async Task HoldOnce_CreatorStory_UsesTheCreatorsMonthlyAiCredits()
    {
        const int creatorId = 50;
        _store.Seed(new UserAccount { Id = creatorId, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        var story = SeedManualStory(300, StoryScope.Creator, creatorId);

        Assert.True(await _sut.HoldStoryCreditOnceAsync(story.Id));

        var usage = Assert.Single(_store.Items<CreditUsage>(), item => item.StoryId == story.Id);
        Assert.Equal(creatorId, usage.UserId);
        var monthly = _store.Items<CreditLot>().Single(lot => lot.Id == usage.LotId);
        Assert.Equal((CreditSource.CreatorMonthly, 1), (monthly.Source, monthly.Remaining));
    }

    [Fact]
    public async Task ReleaseIfIdle_KeepsTheHoldWhileAnotherMediaJobOfTheStoryRuns()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Trial, remaining: 2);
        var story = SeedManualStory();
        await _sut.HoldStoryCreditOnceAsync(story.Id);
        var other = _store.Seed(new StoryGenerationJob
        {
            Id = 900, StoryId = story.Id, Operation = GenerationJobOperation.GenerateMediaPackage, Status = GenerationJobStatus.Processing
        });

        await TokenQuotaService.ReleaseStoryCreditIfIdleAsync(_store, story.Id, default);
        Assert.Equal((1, 1), (lot.Remaining, HeldOrConsumed(story.Id)));

        other.Status = GenerationJobStatus.Failed;
        await TokenQuotaService.ReleaseStoryCreditIfIdleAsync(_store, story.Id, default);
        Assert.Equal((2, 0), (lot.Remaining, HeldOrConsumed(story.Id)));
    }
    // ---------- Ngân sách token mỗi lượt tạo truyện AI ----------

    private CreditUsage HeldUsage(int storyId) =>
        _store.Items<CreditUsage>().Single(usage => usage.StoryId == storyId && usage.ConsumedAt == null && usage.RefundedAt == null);

    private void SpendTokens(CreditUsage usage, int input, int output = 0) =>
        _store.Seed(new StoryAiTokenUsage
        {
            Id = _store.Items<StoryAiTokenUsage>().Count + 1, StoryId = usage.StoryId!.Value, CreditUsageId = usage.Id,
            Endpoint = "api/ai/outline", HttpStatus = 200, InputTokens = input, OutputTokens = output
        });

    /// <summary>Phụ huynh còn <paramref name="credits"/> lượt, truyện 100 đang giữ 1 lượt với ngân sách <paramref name="budget"/>.</summary>
    private (CreditLot Lot, CreditUsage Held) HeldStory(int budget = 100000, int credits = 3)
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Cycle, remaining: credits, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();
        _sut.IncrementUsageAsync(ChildId, story).GetAwaiter().GetResult();
        var held = HeldUsage(story.Id);
        held.TokenBudget = budget;
        return (lot, held);
    }

    private TokenQuotaService BudgetSut(int budget = 250000, Mock<IAuditLogWriter>? audit = null)
    {
        _store.Seed(new PlanSettings
        {
            Id = PlanSettings.SingletonId, AiTokenBudgetPerCredit = budget
        });
        return new TokenQuotaService(_store, audit?.Object, planSettings: new PlanSettingsProvider(_store));
    }

    [Fact]
    public async Task Hold_SnapshotsTokenBudgetFromPlanSettings()
    {
        SeedChild();
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();

        await BudgetSut(budget: 300000).IncrementUsageAsync(ChildId, story);

        Assert.Equal(300000, HeldUsage(story.Id).TokenBudget);
    }

    [Fact]
    public async Task Hold_WithoutPlanSettingsProvider_UsesDefaultBudget()
    {
        SeedChild();
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        var story = SeedStory();

        await _sut.IncrementUsageAsync(ChildId, story);

        Assert.Equal(PlanSettings.DefaultAiTokenBudgetPerCredit, HeldUsage(story.Id).TokenBudget);
    }

    [Fact]
    public async Task HoldOnce_ManualStory_HasNoTokenBudget()
    {
        SeedChild();
        SeedLot(CreditSource.Trial, remaining: 2);
        var story = SeedManualStory();

        await _sut.HoldStoryCreditOnceAsync(story.Id);

        Assert.Null(HeldUsage(story.Id).TokenBudget);
    }

    [Fact]
    public async Task HoldForRetry_BudgetLeft_ReturnsFalse()
    {
        var (lot, held) = HeldStory(budget: 250000);
        SpendTokens(held, 200000, 49999);

        Assert.False(await _sut.HoldStoryCreditForRetryAsync(held.StoryId!.Value));
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task HoldForRetry_BudgetExhausted_Throws409()
    {
        var (_, held) = HeldStory(budget: 250000);
        SpendTokens(held, 200000, 50000);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditForRetryAsync(held.StoryId!.Value));

        Assert.Equal("AI_TOKEN_BUDGET_EXHAUSTED", error.ErrorCode);
        Assert.Contains("Hãy dùng thêm 1 lượt", error.Message);
    }

    [Fact]
    public async Task HoldForRetry_BudgetExhausted_NoCreditLeft_AsksToBuyMore()
    {
        var (lot, held) = HeldStory(budget: 250000);
        lot.Remaining = 0;
        SpendTokens(held, 200000, 50000);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditForRetryAsync(held.StoryId!.Value));

        Assert.Equal("AI_TOKEN_BUDGET_EXHAUSTED", error.ErrorCode);
        Assert.Contains("Hãy mua thêm lượt", error.Message);
        Assert.DoesNotContain("dùng thêm 1 lượt", error.Message);
    }

    [Fact]
    public async Task HoldForRetry_LegacyHold_NeverChecksBudget()
    {
        var (_, held) = HeldStory();
        held.TokenBudget = null;
        SpendTokens(held, 999999);

        Assert.False(await _sut.HoldStoryCreditForRetryAsync(held.StoryId!.Value));
    }

    [Fact]
    public async Task HoldForRetry_ConsumedCredit_KeepsOldBehavior()
    {
        var (_, held) = HeldStory(budget: 100000);
        SpendTokens(held, 500000);
        held.ConsumedAt = DateTime.UtcNow;

        Assert.False(await _sut.HoldStoryCreditForRetryAsync(held.StoryId!.Value));
    }

    [Fact]
    public async Task GetUsedTokens_SumsInputAndOutputOfThatCreditOnly()
    {
        var (_, held) = HeldStory();
        SpendTokens(held, 1000, 200);
        SpendTokens(held, int.MaxValue, int.MaxValue);
        _store.Seed(new StoryAiTokenUsage { Id = 99, StoryId = held.StoryId!.Value, CreditUsageId = null, InputTokens = 5, OutputTokens = 5 });

        Assert.Equal(1200L + 2L * int.MaxValue, await TokenQuotaService.GetUsedTokensAsync(_store, held.Id, default));
    }

    [Fact]
    public async Task HoldForRetry_AfterFiveSystemFailures_Throws409CooldownAndKeepsHold()
    {
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 100000); // Hết ngân sách cũng báo sự cố trước, không mời dùng thêm lượt.
        for (var i = 0; i < 5; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: DateTime.UtcNow.AddMinutes(-5));

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditForRetryAsync(100));

        Assert.Equal("AI_RETRY_COOLDOWN", error.ErrorCode);
        Assert.Equal(((DateTime?)null, (DateTime?)null, 2), (held.RefundedAt, held.ConsumedAt, lot.Remaining));
    }

    [Fact]
    public async Task HoldForRetry_LegacyHold_NoCooldown()
    {
        var (_, held) = HeldStory();
        held.TokenBudget = null;
        for (var i = 0; i < 5; i++) SeedJob(GenerationJobStatus.Failed, completedAt: DateTime.UtcNow);

        Assert.False(await _sut.HoldStoryCreditForRetryAsync(100));
    }

    [Theory]
    [InlineData(4, 59, false)]
    [InlineData(5, 59, true)]
    [InlineData(6, 0, true)]
    [InlineData(5, 60, false)]
    public async Task RetryAvailableAt_FiveFailuresWithinSixtyMinutes(int failures, int minutesAgo, bool locked)
    {
        HeldStory();
        var now = DateTime.UtcNow;
        for (var i = 0; i < failures; i++)
            SeedJob(GenerationJobStatus.Failed, i % 2 == 0 ? GenerationFailureSource.Unknown : null, completedAt: now.AddMinutes(-minutesAgo));

        var available = await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default);

        Assert.Equal(locked ? now.AddMinutes(60 - minutesAgo) : null, available);
    }

    [Theory]
    [InlineData(GenerationJobStatus.Failed, GenerationFailureSource.User, 3)]
    [InlineData(GenerationJobStatus.Completed, null, 3)]
    [InlineData(GenerationJobStatus.Completed, null, 0)]
    public async Task RetryAvailableAt_UserFailureOrSuccessBreaksTheChain(GenerationJobStatus status, GenerationFailureSource? source, int failuresAfter)
    {
        HeldStory();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 5; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: now);
        SeedJob(status, source, completedAt: now);
        for (var i = 0; i < failuresAfter; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: now);

        Assert.Null(await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));
    }

    [Fact]
    public async Task GetBudget_SystemFailuresDoNotExhaust_AndReportCooldown()
    {
        var (_, held) = HeldStory(budget: 250000);
        SpendTokens(held, 300000);
        _store.Items<StoryAiTokenUsage>().Single().ExcludedFromBudget = true;
        var last = DateTime.UtcNow.AddMinutes(-10);
        for (var i = 0; i < 5; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: last);

        var budget = await _sut.GetStoryAiBudgetAsync(100);

        Assert.Equal((0L, false, true, last.AddMinutes(60)),
            (budget.UsedTokens, budget.Exhausted, budget.RefundOnAbandon, budget.RetryAvailableAt));
    }

    [Fact]
    public async Task GetUsedTokens_IgnoresExcludedRows()
    {
        var (_, held) = HeldStory();
        SpendTokens(held, 300000);
        _store.Items<StoryAiTokenUsage>().Single().ExcludedFromBudget = true;
        SpendTokens(held, 1000);

        Assert.Equal(1000, await TokenQuotaService.GetUsedTokensAsync(_store, held.Id, default));
    }

    // ---------- Làm tiếp truyện sau khi lượt đã bị trừ vì bỏ dở (mục 13.2) ----------

    /// <summary>Truyện 100 đã có dàn ý, bị bỏ nên lượt bị trừ.</summary>
    private async Task<(CreditLot Lot, CreditUsage Charged)> AbandonedStoryAsync(int budget = 100000)
    {
        var (lot, held) = HeldStory(budget);
        SeedJob(GenerationJobStatus.Completed);
        await SettleAsync(held);
        Assert.Equal(CreditSettlement.AbandonedCharged, held.Settlement);
        return (lot, held);
    }

    [Fact]
    public async Task HoldForRetry_AbandonedCharged_ReopensSameCreditWithoutChargingAgain()
    {
        var audit = new Mock<IAuditLogWriter>();
        var sut = new TokenQuotaService(_store, audit.Object);
        var (lot, charged) = await AbandonedStoryAsync();
        SpendTokens(charged, 40000);

        Assert.False(await sut.HoldStoryCreditForRetryAsync(100));

        Assert.Equal(((DateTime?)null, (CreditSettlement?)null, (DateTime?)null), (charged.ConsumedAt, charged.Settlement, charged.RefundedAt));
        Assert.Single(_store.Items<CreditUsage>());
        Assert.Equal(2, lot.Remaining);
        Assert.Equal(40000, (await sut.GetStoryAiBudgetAsync(100)).UsedTokens);
        audit.Verify(a => a.LogAsync(It.IsAny<int?>(), "StoryCreditHoldReopened", nameof(CreditUsage), charged.Id,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);

        // Bước sau lỗi hệ thống thì lượt lại được trả như lượt đang giữ bình thường.
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, GenerationJobOperation.GenerateContent);
        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(charged));
        Assert.Equal(3, lot.Remaining);
    }

    [Fact]
    public async Task HoldForRetry_AbandonedChargedExhausted_Throws409ThenTopUpHoldsNewCredit()
    {
        var sut = BudgetSut(budget: 200000);
        var (lot, charged) = await AbandonedStoryAsync();
        SpendTokens(charged, 100000);

        var error = await Assert.ThrowsAsync<ConflictException>(() => sut.HoldStoryCreditForRetryAsync(100));
        Assert.Equal("AI_TOKEN_BUDGET_EXHAUSTED", error.ErrorCode);
        Assert.Equal(CreditSettlement.AbandonedCharged, charged.Settlement);
        var budget = await sut.GetStoryAiBudgetAsync(100);
        Assert.Equal((true, true, false), (budget.HasBudget, budget.Exhausted, budget.RefundOnAbandon));

        await sut.TopUpStoryAiBudgetAsync(100);

        Assert.Equal(CreditSettlement.AbandonedCharged, charged.Settlement);
        Assert.Equal(200000, HeldUsage(100).TokenBudget);
        Assert.Equal(1, lot.Remaining);
    }

    [Fact]
    public async Task HoldForRetry_AbandonedChargedInCooldown_Throws409AndStaysCharged()
    {
        var (_, charged) = await AbandonedStoryAsync();
        for (var i = 0; i < 5; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: DateTime.UtcNow);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditForRetryAsync(100));

        Assert.Equal("AI_RETRY_COOLDOWN", error.ErrorCode);
        Assert.NotNull(charged.ConsumedAt);
    }

    [Fact]
    public async Task HoldForRetry_NewerCompletedCredit_DoesNotReopenOldCharge()
    {
        var (_, charged) = await AbandonedStoryAsync();
        _store.Seed(new CreditUsage
        {
            Id = 900, UserId = OwnerId, StoryId = 100, LotId = charged.LotId, Amount = 1, Reason = CreditUsageReason.StoryRequest,
            TokenBudget = 100000, ConsumedAt = DateTime.UtcNow, Settlement = CreditSettlement.Completed
        });

        Assert.False(await _sut.HoldStoryCreditForRetryAsync(100));

        Assert.Equal(CreditSettlement.AbandonedCharged, charged.Settlement);
        Assert.False((await _sut.GetStoryAiBudgetAsync(100)).HasBudget);
    }

    [Fact]
    public async Task TopUp_StoryThatCannotContinue_IsNotApplicable()
    {
        var (_, charged) = await AbandonedStoryAsync();
        SpendTokens(charged, 100000);
        _store.Items<Story>().Single().Status = StoryStatus.Rejected;
        Assert.Equal("AI_TOKEN_BUDGET_NOT_APPLICABLE",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.TopUpStoryAiBudgetAsync(100))).ErrorCode);

        // Dàn ý đầu bị chặn vì yêu cầu của người dùng: không thử lại được nên cũng không cho dùng thêm lượt.
        _store.Items<Story>().Single().Status = StoryStatus.Draft;
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.User).ErrorCode = "MODERATION_HARD_BLOCK";
        Assert.Equal("AI_TOKEN_BUDGET_NOT_APPLICABLE",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.TopUpStoryAiBudgetAsync(100))).ErrorCode);
    }

    [Fact]
    public async Task Sweep_JustReopenedHold_IsNotSettledAgain()
    {
        var (_, charged) = await AbandonedStoryAsync();
        charged.CreatedAt = DateTime.UtcNow.AddDays(-20);
        await _sut.HoldStoryCreditForRetryAsync(100);
        var story = _store.Items<Story>().Single();
        (story.CreatedAt, story.UpdatedAt) = (DateTime.UtcNow.AddDays(-20), null);

        Assert.Equal(0, await _sut.ReleaseStaleHoldsAsync(DateTime.UtcNow, MaxHoldAge));
        Assert.Null(charged.ConsumedAt);
        Assert.Equal(1, await _sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));
    }

    // ---------- Thử lại học liệu bằng tay: tối đa 5 lần trong 60 phút ----------

    private void SeedArtifactRetries(int count, int minutesAgo, string kind = "learning-retry")
    {
        for (var i = 0; i < count; i++)
            _store.Seed(new StoryAuthoringOperation { StoryId = 100, Kind = kind, OperationId = Guid.NewGuid().ToString("N"), CreatedAt = DateTime.UtcNow.AddMinutes(-minutesAgo) });
    }

    [Theory]
    [InlineData(4, 0, false)]
    [InlineData(4, 1, true)]
    [InlineData(5, 0, true)]
    public async Task ArtifactRetry_FiveWithinAnHour_Locks(int learning, int repairs, bool locked)
    {
        SeedStory();
        SeedArtifactRetries(learning, 10);
        SeedArtifactRetries(repairs, 10, "content-repair");
        SeedArtifactRetries(9, 10, "manual-edit");
        SeedArtifactRetries(9, 61);

        var budget = await _sut.GetStoryAiBudgetAsync(100);

        Assert.False(budget.HasBudget);
        Assert.Equal(locked, budget.RetryAvailableAt is not null);
        if (!locked)
        {
            await TokenQuotaService.EnsureArtifactRetryAllowedAsync(_store, 100, DateTime.UtcNow, default);
            return;
        }
        Assert.Equal(50, (budget.RetryAvailableAt!.Value - DateTime.UtcNow).TotalMinutes, 0.1);
        Assert.Equal("AI_RETRY_COOLDOWN", (await Assert.ThrowsAsync<ConflictException>(() =>
            TokenQuotaService.EnsureArtifactRetryAllowedAsync(_store, 100, DateTime.UtcNow, default))).ErrorCode);
    }

    // ---------- Giới hạn do Admin cấu hình ----------

    private void Configure(string key, int value) => _store.Seed(new SystemSetting { Key = key, Value = value });

    [Fact]
    public async Task RetryAvailableAt_UsesConfiguredFailuresAndCooldown()
    {
        HeldStory();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 2; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: now.AddMinutes(-20));
        Assert.Null(await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));

        Configure(SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, 2);
        Configure(SystemSettingKeys.AiRetryCooldownMinutes, 30);
        Assert.Equal(now.AddMinutes(10), await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));

        // Giảm thời gian khóa mở ngay cả truyện đang bị khóa.
        _store.Items<SystemSetting>().Single(x => x.Key == SystemSettingKeys.AiRetryCooldownMinutes).Value = 15;
        Assert.Null(await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));
    }

    [Fact]
    public async Task ArtifactRetry_UsesConfiguredLimitAndCooldown()
    {
        SeedStory();
        SeedArtifactRetries(2, 10);
        await TokenQuotaService.EnsureArtifactRetryAllowedAsync(_store, 100, DateTime.UtcNow, default);

        Configure(SystemSettingKeys.AiRetryMaxArtifactRetries, 2);
        Configure(SystemSettingKeys.AiRetryCooldownMinutes, 30);

        await Assert.ThrowsAsync<ConflictException>(() => TokenQuotaService.EnsureArtifactRetryAllowedAsync(_store, 100, DateTime.UtcNow, default));
        var budget = await _sut.GetStoryAiBudgetAsync(100);
        Assert.Equal(20, (budget.RetryAvailableAt!.Value - DateTime.UtcNow).TotalMinutes, 0.1);
    }

    [Fact]
    public async Task Settle_ExpiredLot_UsesConfiguredGraceDays_InPreviewAndRefund()
    {
        Configure(SystemSettingKeys.AiRetryRefundGraceDays, 3);
        var (lot, held) = HeldStory();
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System);
        lot.ExpiresAt = DateTime.UtcNow.AddDays(-1);

        var budget = await _sut.GetStoryAiBudgetAsync(100);
        await SettleAsync(held);

        Assert.Equal(3, (budget.RefundUsableUntil!.Value - DateTime.UtcNow).TotalDays, 0.01);
        Assert.Equal(3, (GraceLot()!.ExpiresAt!.Value - DateTime.UtcNow).TotalDays, 0.01);
    }

    // ---------- Trả lượt khi gói đã hết hạn (mục 13.3) ----------

    private CreditLot? GraceLot() => _store.Items<CreditLot>().SingleOrDefault(lot => lot.Source == CreditSource.RefundGrace);

    [Fact]
    public async Task Settle_SystemFailureOnExpiredLot_GrantsSevenDayCreditWithoutRevivingLeftovers()
    {
        var (lot, held) = HeldStory();
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.Unknown);
        lot.ExpiresAt = DateTime.UtcNow.AddDays(-1);

        var budget = await _sut.GetStoryAiBudgetAsync(100);
        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(held));

        var grace = GraceLot()!;
        Assert.Equal((OwnerId, CreditType.AI, 1, 1, (int?)null), (grace.UserId, grace.CreditType, grace.Total, grace.Remaining, grace.PaymentId));
        Assert.Equal(7, (grace.ExpiresAt!.Value - DateTime.UtcNow).TotalDays, 0.01);
        Assert.Equal(2, lot.Remaining);
        Assert.Equal(CreditSettlement.Refunded, held.Settlement);
        Assert.True(budget.RefundOnAbandon);
        Assert.Equal(7, (budget.RefundUsableUntil!.Value - DateTime.UtcNow).TotalDays, 0.01);
        Assert.Equal(DateTimeKind.Utc, budget.RefundUsableUntil.Value.Kind);

        // Phụ huynh thấy và dùng được đúng 1 lượt; lượt thừa của gói cũ không sống lại.
        var quota = await _sut.GetQuotaForUserAsync(OwnerId);
        Assert.Equal((1, 1), (quota.TotalRemaining, quota.OtherCredits));
        await _sut.IncrementUsageAsync(ChildId, SeedStory(101));
        Assert.Equal(0, grace.Remaining);
    }

    [Theory]
    [InlineData(CreditSource.Cycle, false)] // AI chưa chạy bước nào
    [InlineData(CreditSource.RefundGrace, true)] // đã gia hạn một lần
    [InlineData(CreditSource.EventGrant, true)] // lượt chỉ dùng trong sự kiện
    public async Task Settle_ExpiredLotNotEligible_ReturnsToOriginalLotAndDoesNotPromiseRefund(CreditSource source, bool systemFailure)
    {
        var (lot, held) = HeldStory();
        if (systemFailure) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System);
        lot.Source = source;
        lot.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);

        var budget = await _sut.GetStoryAiBudgetAsync(100);
        await SettleAsync(held);

        Assert.Single(_store.Items<CreditLot>());
        Assert.Equal((3, false, (DateTime?)null), (lot.Remaining, budget.RefundOnAbandon, budget.RefundUsableUntil));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetBudget_LotStillValid_ReportsItsExpiry(bool expires)
    {
        var (lot, held) = HeldStory();
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System);
        if (!expires) lot.ExpiresAt = null;

        var budget = await _sut.GetStoryAiBudgetAsync(100);
        await SettleAsync(held);

        Assert.True(budget.RefundOnAbandon);
        Assert.Equal(lot.ExpiresAt, budget.RefundUsableUntil);
        Assert.Null(GraceLot());
        Assert.Equal(3, lot.Remaining);
    }

    [Fact]
    public async Task GetBudget_ChargedOnAbandon_HasNoRefundDate()
    {
        HeldStory();
        SeedJob(GenerationJobStatus.Completed);

        var budget = await _sut.GetStoryAiBudgetAsync(100);

        Assert.Equal((false, (DateTime?)null), (budget.RefundOnAbandon, budget.RefundUsableUntil));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Release_ExpiredLot_ExtendsOnlyWhenAsked(bool extend)
    {
        var (lot, _) = HeldStory();
        lot.ExpiresAt = DateTime.UtcNow.AddDays(-1);

        await TokenQuotaService.ReleaseStoryCreditAsync(_store, 100, default, extendExpired: extend);

        Assert.Equal((extend, extend ? 2 : 3), (GraceLot() is not null, lot.Remaining));
    }

    /// <summary>Job dàn ý/nội dung của truyện 100; job sau có Id lớn hơn.</summary>
    private StoryGenerationJob SeedJob(GenerationJobStatus status, GenerationFailureSource? source = null,
        GenerationJobOperation operation = GenerationJobOperation.GenerateOutline, DateTime? completedAt = null)
    {
        var job = new StoryGenerationJob
        {
            Id = 1000 + _store.Items<StoryGenerationJob>().Count, StoryId = 100, Operation = operation, Status = status,
            FailureSource = source, CompletedAt = completedAt ?? DateTime.UtcNow.AddHours(-2)
        };
        _store.Seed(job);
        return job;
    }

    private Task<StoryCreditSettlement> SettleAsync(CreditUsage held) =>
        TokenQuotaService.SettleStoryCreditAsync(_store, held.StoryId!.Value, default);

    [Fact]
    public async Task Settle_NoJob_Refunds()
    {
        var (lot, held) = HeldStory(budget: 100000);

        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(held));
        Assert.NotNull(held.RefundedAt);
        Assert.Null(held.ConsumedAt);
        Assert.Equal(CreditSettlement.Refunded, held.Settlement);
        Assert.Equal(3, lot.Remaining);
    }

    [Theory]
    [InlineData(GenerationFailureSource.System)]
    [InlineData(GenerationFailureSource.Unknown)]
    [InlineData(null)]
    public async Task Settle_LatestFailedNotByUser_Refunds(GenerationFailureSource? source)
    {
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 99999);
        SeedJob(GenerationJobStatus.Completed);
        SeedJob(GenerationJobStatus.Failed, source, GenerationJobOperation.GenerateContent);

        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(held));
        Assert.Equal(3, lot.Remaining);
    }

    [Fact]
    public async Task Settle_LatestFailedByUser_Charges()
    {
        var (lot, held) = HeldStory(budget: 100000);
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.User);

        Assert.Equal(new StoryCreditSettlement(0, 1), await SettleAsync(held));
        Assert.Equal(CreditSettlement.AbandonedCharged, held.Settlement);
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task Settle_LatestCompleted_ChargesEvenWithOneToken()
    {
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 1);
        SeedJob(GenerationJobStatus.Completed);

        Assert.Equal(new StoryCreditSettlement(0, 1), await SettleAsync(held));
        Assert.NotNull(held.ConsumedAt);
        Assert.Null(held.RefundedAt);
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task Settle_IgnoresCancelledAndMediaJobs()
    {
        var (_, held) = HeldStory(budget: 100000);
        SeedJob(GenerationJobStatus.Completed);
        SeedJob(GenerationJobStatus.Cancelled, operation: GenerationJobOperation.RegenerateOutline);
        SeedJob(GenerationJobStatus.Failed, operation: GenerationJobOperation.GenerateQuiz);

        Assert.Equal(new StoryCreditSettlement(0, 1), await SettleAsync(held));
    }

    [Fact]
    public async Task Settle_Legacy_Refunds()
    {
        var (lot, held) = HeldStory();
        SeedJob(GenerationJobStatus.Completed);
        held.TokenBudget = null;
        SpendTokens(held, 999999);

        Assert.Equal(new StoryCreditSettlement(1, 0), await TokenQuotaService.SettleStoryCreditAsync(_store, held.StoryId!.Value, default));
        Assert.Equal(3, lot.Remaining);
    }

    [Fact]
    public async Task Settle_NothingHeld_ReturnsZero()
    {
        var (_, held) = HeldStory();
        held.ConsumedAt = DateTime.UtcNow;

        Assert.Equal(new StoryCreditSettlement(0, 0), await TokenQuotaService.SettleStoryCreditAsync(_store, held.StoryId!.Value, default));
    }

    [Fact]
    public async Task Sweep_AbandonedAfterCompletedStep_IsConsumedWithoutReleaseNotification()
    {
        var (lot, held) = HeldStory(budget: 100000);
        SeedJob(GenerationJobStatus.Completed);
        var (sut, audit, notifications) = SweepSut();

        Assert.Equal(1, await sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));

        Assert.NotNull(held.ConsumedAt);
        Assert.Null(held.RefundedAt);
        Assert.Equal(2, lot.Remaining);
        notifications.Verify(n => n.CreateAsync(It.IsAny<int>(), NotificationType.StoryCreditReleased,
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        audit.Verify(a => a.LogAsync(null, "StoryCreditHoldSettled", nameof(CreditUsage), held.Id,
            It.IsAny<object?>(), It.Is<object?>(after => after != null && after.ToString()!.Contains("refunded = False") && after.ToString()!.Contains("abandoned")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Thống kê chi phí AI: mỗi chỗ chốt lượt tạo truyện AI ghi lại cách chốt.
    [Fact]
    public async Task Consume_SetsSettlementCompleted()
    {
        var (_, held) = HeldStory();

        await TokenQuotaService.ConsumeStoryCreditAsync(_store, held.StoryId!.Value, default);

        Assert.Equal(CreditSettlement.Completed, held.Settlement);
    }

    [Fact]
    public async Task TopUp_OldUsageSettlementToppedUp_NewUsageNull()
    {
        var sut = BudgetSut(budget: 200000);
        var (_, held) = HeldStory(budget: 100000);
        SpendTokens(held, 100000);

        await sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value);

        Assert.Equal(CreditSettlement.ToppedUp, held.Settlement);
        Assert.Null(HeldUsage(held.StoryId!.Value).Settlement);
    }

    [Fact]
    public async Task Release_LegacyHold_SetsRefunded()
    {
        var (_, held) = HeldStory();
        held.TokenBudget = null;

        await TokenQuotaService.ReleaseStoryCreditAsync(_store, held.StoryId!.Value, default);

        Assert.Equal(CreditSettlement.Refunded, held.Settlement);
    }

    [Fact]
    public async Task TopUp_Exhausted_ConsumesOldAndHoldsNewWithFreshBudget()
    {
        var audit = new Mock<IAuditLogWriter>();
        var sut = BudgetSut(budget: 200000, audit: audit);
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 100000);

        var budget = await sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value);

        Assert.NotNull(held.ConsumedAt);
        var fresh = HeldUsage(held.StoryId!.Value);
        Assert.NotEqual(held.Id, fresh.Id);
        Assert.Equal(200000, fresh.TokenBudget);
        Assert.Equal(1, lot.Remaining);
        Assert.Equal((true, 200000, 0L, 0, false, true),
            (budget.HasBudget, budget.BudgetTokens, budget.UsedTokens, budget.UsedPercent, budget.Exhausted, budget.RefundOnAbandon));
        Assert.Contains("begin", _store.Calls);
        Assert.Equal("commit", _store.Calls[^1]);
        audit.Verify(a => a.LogAsync(It.IsAny<int?>(), "StoryAiBudgetToppedUp", nameof(CreditUsage), fresh.Id,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);

        // Token ghi sau top-up thuộc lượt mới.
        var recorderServices = new ServiceCollection()
            .AddScoped<StoryPlatform.Application.Abstractions.Persistence.IUnitOfWork>(_ => _store).BuildServiceProvider();
        await new StoryPlatform.Infrastructure.AI.StoryAiTokenRecorder(
                recorderServices.GetRequiredService<IServiceScopeFactory>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<StoryPlatform.Infrastructure.AI.StoryAiTokenRecorder>.Instance)
            .RecordAsync(held.StoryId!.Value, null, "api/ai/story-content", 200, 10, 10);
        Assert.Equal(fresh.Id, _store.Items<StoryAiTokenUsage>().Single(row => row.Endpoint == "api/ai/story-content").CreditUsageId);
    }

    [Fact]
    public async Task TopUp_LocksStoryBeforePayer()
    {
        var (_, held) = HeldStory(budget: 100000);
        SpendTokens(held, 100000);
        var storyId = held.StoryId!.Value;
        Assert.NotEqual(OwnerId, storyId);

        await _sut.TopUpStoryAiBudgetAsync(storyId);

        // Cùng thứ tự với thử lại và bỏ truyện, nếu không hai thao tác cùng lúc sẽ chờ nhau.
        Assert.Equal(["begin", $"lock:{storyId}", $"lock:{OwnerId}"], _store.Calls.SkipWhile(call => call != "begin").Take(3));
    }

    [Fact]
    public async Task TopUp_NotExhausted_IsNoOp()
    {
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 99999);

        var budget = await _sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value);

        Assert.Null(held.ConsumedAt);
        Assert.Single(_store.Items<CreditUsage>());
        Assert.Equal(2, lot.Remaining);
        Assert.Equal((true, 99999L, 99, false), (budget.HasBudget, budget.UsedTokens, budget.UsedPercent, budget.Exhausted));
    }

    [Fact]
    public async Task TopUp_Twice_HoldsOnlyOneNewCredit()
    {
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 100000);

        await _sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value);
        await _sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value);

        Assert.Equal(2, _store.Items<CreditUsage>().Count);
        Assert.Equal(1, lot.Remaining);
    }

    [Fact]
    public async Task TopUp_NoBudgetedHold_Throws409NotApplicable()
    {
        var (_, held) = HeldStory();
        held.TokenBudget = null;

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value));

        Assert.Equal("AI_TOKEN_BUDGET_NOT_APPLICABLE", error.ErrorCode);
        Assert.Equal("rollback", _store.Calls[^1]);
    }

    [Fact]
    public async Task TopUp_OutOfCredits_Throws409AndKeepsOldHold()
    {
        var (lot, held) = HeldStory(budget: 100000, credits: 1);
        SpendTokens(held, 100000);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value));

        Assert.Null(error.ErrorCode);
        Assert.Null(held.ConsumedAt);
        Assert.Single(_store.Items<CreditUsage>());
        Assert.Equal(0, lot.Remaining);
        Assert.Equal("rollback", _store.Calls[^1]);
    }

    [Theory]
    [InlineData(GenerationJobOperation.GenerateOutline, GenerationJobStatus.Pending)]
    [InlineData(GenerationJobOperation.RegenerateOutline, GenerationJobStatus.Processing)]
    [InlineData(GenerationJobOperation.GenerateContent, GenerationJobStatus.Processing)]
    [InlineData(GenerationJobOperation.GenerateQuiz, GenerationJobStatus.Pending)]
    public async Task TopUp_WithPendingOrProcessingJob_Throws409InProgress(GenerationJobOperation operation, GenerationJobStatus status)
    {
        var (lot, held) = HeldStory(budget: 100000);
        SpendTokens(held, 100000);
        _store.Seed(new StoryGenerationJob { Id = 900, StoryId = held.StoryId!.Value, Operation = operation, Status = status });

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.TopUpStoryAiBudgetAsync(held.StoryId!.Value));

        Assert.Equal("AI_GENERATION_IN_PROGRESS", error.ErrorCode);
        Assert.Null(held.ConsumedAt);
        Assert.Equal(2, lot.Remaining);
    }

    [Fact]
    public async Task GetBudget_ReportsUsedPercentCappedAt100AndRefundOnAbandon()
    {
        var (_, held) = HeldStory(budget: 100000);
        SpendTokens(held, 25000, 4000);
        var sut = BudgetSut();

        var below = await sut.GetStoryAiBudgetAsync(held.StoryId!.Value);
        Assert.Equal((true, 100000, 29000L, 29, false, true),
            (below.HasBudget, below.BudgetTokens, below.UsedTokens, below.UsedPercent, below.Exhausted, below.RefundOnAbandon));

        SpendTokens(held, 200000);
        SeedJob(GenerationJobStatus.Completed);
        var over = await sut.GetStoryAiBudgetAsync(held.StoryId!.Value);
        Assert.Equal((229000L, 100, true, false), (over.UsedTokens, over.UsedPercent, over.Exhausted, over.RefundOnAbandon));
    }

    [Fact]
    public async Task GetBudget_LegacyOrNoHold_HasNoBudget()
    {
        var (_, held) = HeldStory();
        held.TokenBudget = null;

        var budget = await _sut.GetStoryAiBudgetAsync(held.StoryId!.Value);

        Assert.Equal((false, 0, 0L, 0, false, false),
            (budget.HasBudget, budget.BudgetTokens, budget.UsedTokens, budget.UsedPercent, budget.Exhausted, budget.RefundOnAbandon));
    }

    // ---------- Truyện tự viết của nhà sáng tạo: AI đã tạo học liệu thì bỏ truyện bị trừ lượt ----------

    private (CreditLot Lot, CreditUsage Held) ManualStory(StorySource source = StorySource.Manual)
    {
        _store.Items<UserAccount>().Single(x => x.Id == OwnerId).Role = UserRole.ContentCreator;
        _store.Seed(new Story { Id = 100, AuthorUserId = OwnerId, Scope = StoryScope.Creator, Source = source, Status = StoryStatus.Draft });
        SeedLot(CreditSource.Cycle, remaining: 3, expiresAt: DateTime.UtcNow.AddDays(10));
        // Giữ lượt bằng đúng hàm thật: lượt của truyện tự viết không có ngân sách token.
        Assert.True(_sut.HoldStoryCreditOnceAsync(100).GetAwaiter().GetResult());
        var held = HeldUsage(100);
        Assert.Equal(source == StorySource.Manual, held.TokenBudget is null);
        return (_store.Items<CreditLot>().Single(x => x.Id == held.LotId), held);
    }

    private void SeedCall(CreditUsage? usage, string endpoint, int status = 200) =>
        _store.Seed(new StoryAiTokenUsage
        {
            Id = _store.Items<StoryAiTokenUsage>().Count + 1, StoryId = 100, CreditUsageId = usage?.Id, Endpoint = endpoint,
            HttpStatus = status, InputTokens = 10, OutputTokens = 5, ExcludedFromBudget = true
        });

    [Theory]
    [InlineData("api/ai/story-content/vocabulary", 200, 1)]
    [InlineData("api/ai/story-content/quiz", 200, 1)]
    [InlineData("api/ai/story-content/listening", 200, 1)]
    [InlineData("api/ai/story-content/quiz", 502, 0)]
    [InlineData("api/ai/moderation/gray-zone/evaluate", 200, 0)]
    [InlineData("api/ai/creator-assistance", 200, 0)]
    public async Task Settle_CreatorManualStory_ChargesOnlyWhenLearningAiSucceeded(string endpoint, int status, int charged)
    {
        var (lot, held) = ManualStory();
        var left = lot.Remaining;
        SeedCall(held, endpoint, status);

        var budget = await _sut.GetStoryAiBudgetForUserAsync(OwnerId, 100);
        Assert.Equal((true, charged == 0, false), (budget.HasBudget, budget.RefundOnAbandon, budget.Exhausted));
        Assert.Equal(new StoryCreditSettlement(1 - charged, charged), await SettleAsync(held));
        Assert.Equal(left + 1 - charged, lot.Remaining);
    }

    [Fact]
    public async Task Settle_CreatorManualStory_IgnoresCallsOfAnotherCredit()
    {
        var (_, held) = ManualStory();
        SeedCall(null, "api/ai/story-content/quiz");
        SeedCall(new CreditUsage { Id = 77 }, "api/ai/story-content/quiz");

        Assert.True((await _sut.GetStoryAiBudgetForUserAsync(OwnerId, 100)).RefundOnAbandon);
        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(held));
    }

    [Fact]
    public async Task Settle_CreatorAiStoryWithoutWritingJob_StillRefunds()
    {
        var (_, held) = ManualStory(StorySource.Ai);
        SeedCall(held, "api/ai/story-content/quiz");

        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(held));
    }

    [Fact]
    public async Task CreatorManualStory_ChargedOnAbandon_ContinuingDoesNotHoldAnotherCredit()
    {
        var (lot, held) = ManualStory();
        var left = lot.Remaining;
        SeedCall(held, "api/ai/story-content/vocabulary");
        await SettleAsync(held);

        Assert.False(await _sut.HoldStoryCreditOnceAsync(100));
        Assert.Equal(left, lot.Remaining);
        Assert.False((await _sut.GetStoryAiBudgetForUserAsync(OwnerId, 100)).HasBudget);
        Assert.Single(_store.Items<CreditUsage>());
    }

    [Fact]
    public async Task AiBudget_CreatorManualStory_IsReadOnlyAndOwnerOnly()
    {
        ManualStory();

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetStoryAiBudgetForUserAsync(OwnerId + 500, 100));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.TopUpStoryAiBudgetForUserAsync(OwnerId, 100));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sweep_CreatorManualStory_ChargesOnlyWhenLearningAiWasUsed(bool usedAi)
    {
        var (lot, held) = ManualStory();
        var left = lot.Remaining;
        if (usedAi) SeedCall(held, "api/ai/story-content/quiz");
        var (sut, _, notifications) = SweepSut();

        Assert.Equal(1, await sut.ReleaseStaleHoldsAsync(Later, MaxHoldAge));

        Assert.Equal((usedAi, !usedAi), (held.ConsumedAt != null, held.RefundedAt != null));
        Assert.Equal(usedAi ? left : left + 1, lot.Remaining);
        notifications.Verify(n => n.CreateAsync(OwnerId, NotificationType.StoryCreditReleased, It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), usedAi ? Times.Never() : Times.Once());
        // Làm tiếp: lượt đã trừ thì không giữ thêm, lượt đã trả thì giữ lại.
        Assert.Equal(!usedAi, await _sut.HoldStoryCreditOnceAsync(100));
    }

    [Fact]
    public async Task Settle_ParentManualStory_StillRefundsAfterLearningAi()
    {
        SeedChild();
        var lot = SeedLot(CreditSource.Trial, remaining: 2);
        SeedManualStory(100);
        await _sut.HoldStoryCreditOnceAsync(100);
        var held = HeldUsage(100);
        SeedCall(held, "api/ai/story-content/quiz");

        Assert.Equal(new StoryCreditSettlement(1, 0), await SettleAsync(held));
        Assert.Equal(2, lot.Remaining);
    }
}
