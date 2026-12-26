using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.CreatorTiers.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.TokenQuota;

/// <summary>Phụ huynh chia sẻ truyện: lượt gửi duyệt riêng theo tháng, tranh và giọng dùng lượt AI của phụ huynh.</summary>
public sealed class TokenQuotaServiceParentShareTests
{
    private const int ParentId = 60, ShareId = 600;
    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<ICreatorTierService> _tiers = new(MockBehavior.Strict);
    private readonly TokenQuotaService _sut;

    public TokenQuotaServiceParentShareTests()
    {
        _store.Seed(new UserAccount { Id = ParentId, Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new Story { Id = ShareId, AuthorUserId = ParentId, Scope = StoryScope.Creator, Source = StorySource.Manual });
        _sut = new TokenQuotaService(_store, creatorTiers: _tiers.Object);
    }

    private void Child() => _store.Seed(new ChildProfile { Id = 1, OwnerUserId = ParentId, Status = ChildProfileStatus.Active });

    private void Item(int id, int? previous = null) => _store.Seed(new ModerationItem
    {
        Id = id, ItemType = ModerationItemType.PublicStoryReview, CreatedByUserId = ParentId, PreviousItemId = previous
    });

    [Fact]
    public async Task Grants_only_a_submit_lot_without_tier_evaluation()
    {
        var quota = await _sut.GetParentSubmitQuotaAsync(ParentId);
        await _sut.GetParentSubmitQuotaAsync(ParentId);

        Assert.Equal((2, 2), (quota.MonthlyAllowance, quota.Remaining));
        var lot = Assert.Single(_store.Items<CreditLot>());
        Assert.Equal((CreditType.Submit, CreditSource.CreatorMonthly, quota.ResetsAt), (lot.CreditType, lot.Source, lot.ExpiresAt!.Value));
        _tiers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Expired_month_gives_two_again_without_carry_over()
    {
        var quota = await _sut.GetParentSubmitQuotaAsync(ParentId);
        _store.Items<CreditLot>().Single().ExpiresAt = quota.ResetsAt.AddMonths(-1);
        Assert.Equal(2, (await _sut.GetParentSubmitQuotaAsync(ParentId)).Remaining);
    }

    [Fact]
    public async Task Third_submission_is_refused_resubmit_is_free_and_withdraw_refunds()
    {
        Item(1); Item(2); Item(3); Item(4, previous: 1);
        await _sut.ChargeSubmissionAsync(ParentId, 1, null);
        await _sut.ChargeSubmissionAsync(ParentId, 2, null);
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.ChargeSubmissionAsync(ParentId, 3, null));
        Assert.Equal("Bạn đã hết lượt gửi duyệt. Hãy chờ hạn mức tháng sau hoặc mua thêm lượt ở trang Nâng cấp gói.", error.Message);

        await _sut.ChargeSubmissionAsync(ParentId, 4, changesRequestedItemId: 1);
        await _sut.RefundSubmissionAsync(4);
        Assert.Equal(1, (await _sut.GetParentSubmitQuotaAsync(ParentId)).Remaining);
    }

    [Fact]
    public async Task Submit_lot_does_not_change_ai_quota()
    {
        Child();
        var before = await _sut.GetMyQuotaAsync(ParentId);
        await _sut.GetParentSubmitQuotaAsync(ParentId);
        var after = await _sut.GetMyQuotaAsync(ParentId);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before), System.Text.Json.JsonSerializer.Serialize(after));
    }

    [Fact]
    public async Task Share_media_holds_one_parent_ai_credit_and_failure_returns_it()
    {
        Child();
        Assert.True(await _sut.HoldStoryCreditOnceAsync(ShareId));
        Assert.False(await _sut.HoldStoryCreditOnceAsync(ShareId));
        var trial = _store.Items<CreditLot>().Single(x => x.CreditType == CreditType.AI);
        Assert.Equal((CreditSource.Trial, 0), (trial.Source, trial.Remaining));

        await _sut.ReleaseStoryCreditAsync(ShareId);
        Assert.Equal(1, trial.Remaining);
        Assert.True(await _sut.HoldStoryCreditForRetryAsync(ShareId));
        Assert.Equal(0, trial.Remaining);
        Assert.DoesNotContain(_store.Items<CreditLot>(), x => x.Source == CreditSource.CreatorMonthly && x.CreditType == CreditType.AI);
    }

    [Fact]
    public async Task Out_of_ai_credit_message_is_for_parents()
    {
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.HoldStoryCreditOnceAsync(ShareId));
        Assert.DoesNotContain("nhà sáng tạo", error.Message);
    }

    [Fact]
    public async Task Creator_cannot_read_parent_quota()
    {
        _store.Seed(new UserAccount { Id = 61, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetParentSubmitQuotaAsync(61));
    }

    // ---------- Lượt mua thêm (spec 2026-12-26-parent-submit-addon) ----------

    private CreditLot Purchased(int remaining, DateTime expiresAt) => _store.Seed(new CreditLot
    {
        UserId = ParentId, CreditType = CreditType.Submit, Source = CreditSource.AddOn,
        Total = remaining, Remaining = remaining, ExpiresAt = expiresAt
    });

    private CreditLot FreeLot() => _store.Items<CreditLot>().Single(lot => lot.Source == CreditSource.CreatorMonthly);

    [Fact]
    public async Task Quota_without_purchase_has_no_purchased_part()
    {
        var quota = await _sut.GetParentSubmitQuotaAsync(ParentId);

        Assert.Equal((2, 0, (DateTime?)null), (quota.Remaining, quota.PurchasedRemaining, quota.PurchasedExpiresAt));
    }

    [Fact]
    public async Task Quota_reports_purchased_lots_and_earliest_expiry()
    {
        var soonest = DateTime.UtcNow.AddDays(20);
        Purchased(5, DateTime.UtcNow.AddDays(80));
        Purchased(3, soonest);
        Purchased(4, DateTime.UtcNow.AddDays(-1));

        var quota = await _sut.GetParentSubmitQuotaAsync(ParentId);

        Assert.Equal((10, 8, (DateTime?)soonest), (quota.Remaining, quota.PurchasedRemaining, quota.PurchasedExpiresAt));
    }

    [Fact]
    public async Task Quota_ignores_the_expiry_of_a_used_up_lot()
    {
        var later = DateTime.UtcNow.AddDays(80);
        Purchased(0, DateTime.UtcNow.AddDays(20));
        Purchased(5, later);

        var quota = await _sut.GetParentSubmitQuotaAsync(ParentId);

        Assert.Equal((5, (DateTime?)later), (quota.PurchasedRemaining, quota.PurchasedExpiresAt));
    }

    [Fact]
    public async Task Free_lot_is_charged_before_a_later_purchased_lot_and_withdraw_refunds_it()
    {
        Item(1); Item(2); Item(3);
        var lot = Purchased(5, (await _sut.GetParentSubmitQuotaAsync(ParentId)).ResetsAt.AddDays(30));

        await _sut.ChargeSubmissionAsync(ParentId, 1, null);
        await _sut.ChargeSubmissionAsync(ParentId, 2, null);
        Assert.Equal((0, 5), (FreeLot().Remaining, lot.Remaining));
        await _sut.ChargeSubmissionAsync(ParentId, 3, null);
        Assert.Equal(4, lot.Remaining);

        await _sut.RefundSubmissionAsync(3);
        Assert.Equal((0, 5), (FreeLot().Remaining, lot.Remaining));
    }

    [Fact]
    public async Task Purchased_lot_expiring_before_month_end_is_charged_first()
    {
        Item(1);
        var now = DateTime.UtcNow;
        var resetsAt = (await _sut.GetParentSubmitQuotaAsync(ParentId)).ResetsAt;
        var lot = Purchased(5, now + (resetsAt - now) / 2);

        await _sut.ChargeSubmissionAsync(ParentId, 1, null);

        Assert.Equal((2, 4), (FreeLot().Remaining, lot.Remaining));
    }

    [Fact]
    public async Task Zero_monthly_allowance_can_still_use_purchased_credits()
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ParentMonthlySubmitCredits = 0 });
        var sut = new TokenQuotaService(_store, creatorTiers: _tiers.Object, planSettings: new PlanSettingsProvider(_store));
        Item(1);
        var lot = Purchased(5, DateTime.UtcNow.AddDays(80));

        await sut.ChargeSubmissionAsync(ParentId, 1, null);

        var quota = await sut.GetParentSubmitQuotaAsync(ParentId);
        Assert.Equal((0, 4, 4, 4), (quota.MonthlyAllowance, quota.Remaining, quota.PurchasedRemaining, lot.Remaining));
    }
}
