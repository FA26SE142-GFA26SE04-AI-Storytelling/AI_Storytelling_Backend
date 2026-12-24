using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.CreatorTiers.Interfaces;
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
        Assert.Equal("Bạn đã hết lượt gửi duyệt của tháng này. Hãy chờ hạn mức tháng sau.", error.Message);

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
}
