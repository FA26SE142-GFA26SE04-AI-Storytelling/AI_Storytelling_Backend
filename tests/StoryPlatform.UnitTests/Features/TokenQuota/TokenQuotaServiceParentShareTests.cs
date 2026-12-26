using Moq;
using StoryPlatform.Application.Features.CreatorTiers.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.TokenQuota;

/// <summary>Phụ huynh không còn chia sẻ truyện; lượt đã giữ cho bản chia sẻ cũ vẫn phải trả lại được.</summary>
public sealed class TokenQuotaServiceParentShareTests
{
    private const int ParentId = 60, ShareId = 600;
    private readonly InMemoryUnitOfWork _store = new();
    private readonly TokenQuotaService _sut;

    public TokenQuotaServiceParentShareTests()
    {
        _store.Seed(new UserAccount { Id = ParentId, Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new Story { Id = ShareId, AuthorUserId = ParentId, Scope = StoryScope.Creator, Source = StorySource.Manual });
        _sut = new TokenQuotaService(_store, creatorTiers: Mock.Of<ICreatorTierService>(MockBehavior.Strict));
    }

    private CreditLot UsedLot(CreditType type, CreditSource source) => _store.Seed(new CreditLot
    {
        UserId = ParentId, CreditType = type, Source = source, Total = 1, Remaining = 0, ExpiresAt = DateTime.UtcNow.AddDays(5)
    });

    [Fact]
    public async Task Held_share_credit_can_still_be_released()
    {
        var lot = UsedLot(CreditType.AI, CreditSource.AddOn);
        _store.Seed(new CreditUsage { UserId = ParentId, LotId = lot.Id, Amount = 1, StoryId = ShareId, Reason = CreditUsageReason.StoryRequest });

        await _sut.ReleaseStoryCreditAsync(ShareId);
        await _sut.ReleaseStoryCreditAsync(ShareId);

        Assert.Equal(1, lot.Remaining);
    }

    [Fact]
    public async Task Submission_credit_of_an_old_share_can_still_be_refunded()
    {
        var lot = UsedLot(CreditType.Submit, CreditSource.CreatorMonthly);
        _store.Seed(new CreditUsage { UserId = ParentId, LotId = lot.Id, Amount = 1, ModerationItemId = 7, Reason = CreditUsageReason.PublicSubmission });

        await _sut.RefundSubmissionAsync(7);

        Assert.Equal(1, lot.Remaining);
    }
}
