using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorPayouts.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentCommunity;

/// <summary>Phần truyện chia sẻ và thu nhập khi phụ huynh xóa tài khoản.</summary>
public interface IParentCommunityAccountCleanup
{
    Task<ParentCommunityAccountSummary> GetSummaryAsync(int userId, CancellationToken ct = default);

    /// <summary>
    /// Khóa chốt kỳ, mọi bản chia sẻ rồi tài khoản, và bỏ dữ liệu đã đọc trước khóa. Nơi gọi phải đang mở transaction và phải
    /// đọc lại dữ liệu của mình sau lệnh này.
    /// </summary>
    Task LockAsync(int userId, CancellationToken ct = default);

    /// <summary>Gỡ truyện, đóng yêu cầu duyệt, xóa thông tin ngân hàng và đơn nhận thu nhập. Trả id các truyện vừa rời thư viện.</summary>
    /// <param name="expectedForfeitVnd">Số dư phụ huynh đã thấy khi đồng ý bỏ; phải đúng bằng số dư hiện tại.</param>
    Task<IReadOnlyList<int>> CleanUpAsync(
        int userId, bool forfeitBalance, long? expectedForfeitVnd, DateTime now, CancellationToken ct = default);

    /// <summary>Báo thư viện tải lại; gọi sau khi commit, lỗi chỉ ghi log.</summary>
    Task PublishUnpublishedAsync(int userId, IReadOnlyList<int> storyIds, CancellationToken ct = default);
}

public sealed record ParentCommunityAccountSummary(int PublishedStoryCount, long UnpaidBalanceVnd);

public sealed class ParentCommunityAccountCleanup(
    IUnitOfWork uow, ITokenQuotaService quotas, IAuditLogWriter audit, ILogger<ParentCommunityAccountCleanup> logger,
    IRealtimeActivityPublisher? activity = null) : IParentCommunityAccountCleanup
{
    public const string ClosedReason = "author_account_deleted";
    public const string BalanceChangedCode = "FORFEIT_BALANCE_CHANGED";

    public async Task<ParentCommunityAccountSummary> GetSummaryAsync(int userId, CancellationToken ct = default) =>
        new(await uow.Repository<Story>().CountAsync(
                x => x.AuthorUserId == userId && x.Scope == StoryScope.Creator && x.IsPublished, ct),
            await BalanceAsync(userId, ct));

    public async Task LockAsync(int userId, CancellationToken ct = default)
    {
        // Chốt kỳ cộng tiền mà không khóa từng tài khoản; nó không lấy thêm khóa nào nên đứng đầu là an toàn.
        await uow.AcquireTransactionLockAsync(CreatorPayoutService.PeriodCloseLockId, ct);
        // Truyện trước, tài khoản sau: cùng thứ tự với gửi duyệt (khóa truyện rồi mới trừ lượt) để không khóa chéo.
        foreach (var storyId in (await SharesAsync(userId, ct)).Select(x => x.Id).Order())
            await uow.AcquireTransactionLockAsync(storyId, ct);
        await uow.AcquireTransactionLockAsync(userId, ct);
        uow.DiscardTrackedChanges();
    }

    public async Task<IReadOnlyList<int>> CleanUpAsync(
        int userId, bool forfeitBalance, long? expectedForfeitVnd, DateTime now, CancellationToken ct = default)
    {
        var balance = await BalanceAsync(userId, ct);
        if (balance > 0 && !forfeitBalance)
            throw new BadRequestException("Bạn còn số dư thu nhập chưa nhận. Hãy xác nhận bỏ số dư này để tiếp tục.");
        if (balance > 0 && expectedForfeitVnd != balance)
            throw new ConflictException("Số dư thu nhập của bạn vừa thay đổi. Hãy xem lại số dư rồi xác nhận.", BalanceChangedCode);

        var shares = await SharesAsync(userId, ct);
        var unpublished = new List<int>();
        foreach (var story in shares)
        {
            await CloseOpenItemsAsync(story.Id, now, ct);
            if (story.IsPublished)
            {
                story.IsPublished = false;
                story.UnpublishedAt = now;
                unpublished.Add(story.Id);
            }

            story.ChildVisibleAt = null;
            uow.Repository<Story>().Update(story);
        }

        // Sổ CreatorBalanceEntry giữ nguyên để đối soát; chỉ xóa hẳn thông tin ngân hàng.
        foreach (var account in await uow.Repository<CreatorPayoutAccount>().FindAsync(x => x.CreatorUserId == userId, cancellationToken: ct))
            uow.Repository<CreatorPayoutAccount>().Delete(account);
        await ClearIncomeEnrollmentAsync(userId, now, ct);
        await uow.SaveChangesAsync(ct);
        if (shares.Count > 0 || balance > 0)
            await audit.LogAsync(userId, "ParentCommunitySharesUnpublished", nameof(UserAccount), userId, null,
                new { shareCount = shares.Count, unpublishedCount = unpublished.Count, forfeitedVnd = Math.Max(balance, 0) }, ct);
        return unpublished;
    }

    public async Task PublishUnpublishedAsync(int userId, IReadOnlyList<int> storyIds, CancellationToken ct = default)
    {
        if (activity == null) return;
        foreach (var storyId in storyIds)
        {
            try
            {
                await activity.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", storyId, storyId, null, userId), ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Không đẩy được story_unpublished real-time cho truyện {StoryId}.", storyId);
            }
        }
    }

    /// <summary>Xóa bút danh và lời giới thiệu; chỉ giữ mốc thời gian được tính tiền để đếm lại kỳ cũ cho đúng.</summary>
    private async Task ClearIncomeEnrollmentAsync(int userId, DateTime now, CancellationToken ct)
    {
        foreach (var window in await uow.Repository<ParentIncomeWindow>().FindAsync(
                     x => x.UserId == userId && (x.EndsAt == null || x.EndsAt > now), cancellationToken: ct))
        {
            window.EndsAt = now;
            window.UpdatedAt = now;
            uow.Repository<ParentIncomeWindow>().Update(window);
        }

        foreach (var application in await uow.Repository<ParentIncomeApplication>().FindAsync(x => x.ApplicantUserId == userId, cancellationToken: ct))
        {
            application.PenName = string.Empty;
            application.Introduction = string.Empty;
            application.IsDeleted |= application.Status == ParentIncomeApplicationStatus.Pending;
            application.UpdatedAt = now;
            uow.Repository<ParentIncomeApplication>().Update(application);
        }

        if (await uow.Repository<UserAccount>().GetByIdAsync(userId, ct) is { CommunityPenName: not null } parent)
        {
            parent.CommunityPenName = null;
            uow.Repository<UserAccount>().Update(parent);
        }
    }

    private Task<IReadOnlyList<Story>> SharesAsync(int userId, CancellationToken ct) =>
        uow.Repository<Story>().FindAsync(x => x.AuthorUserId == userId && x.Scope == StoryScope.Creator, cancellationToken: ct);

    private async Task<long> BalanceAsync(int userId, CancellationToken ct) =>
        (await uow.Repository<CreatorBalanceEntry>().FindAsync(x => x.CreatorUserId == userId, cancellationToken: ct)).Sum(x => x.AmountVnd);

    /// <summary>Cùng cách đóng với moderator gỡ truyện: đang chờ thành Withdrawn, đang nhận thành Closed.</summary>
    private async Task CloseOpenItemsAsync(int storyId, DateTime now, CancellationToken ct)
    {
        var items = uow.Repository<ModerationItem>();
        foreach (var open in await items.FindAsync(
                     x => x.StoryId == storyId
                          && (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval)
                          && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed),
                     cancellationToken: ct))
        {
            // Đọc bản được theo dõi: RowVersion là khóa lạc quan, cần giữ giá trị gốc để so.
            var item = await items.GetByIdAsync(open.Id, ct);
            if (item == null) continue;
            if (item.Status == ModerationItemStatus.Pending)
            {
                item.Status = ModerationItemStatus.Withdrawn;
                item.WithdrawnAt = now;
            }
            else
            {
                item.Status = ModerationItemStatus.Closed;
                item.DecidedAt = now;
            }

            item.ClosedReason = ClosedReason;
            item.RowVersion += 1;
            items.Update(item);
            if (item.ItemType != ModerationItemType.PublicStoryReview) continue;
            await quotas.RefundSubmissionAsync(item.Id, ct);
            if (item.StoryVersionId is not int versionId) continue;
            var version = await uow.Repository<StoryVersion>().GetByIdAsync(versionId, ct);
            if (version?.Moderation.ReviewStatus != VersionReviewStatus.Pending) continue;
            version.Moderation.ReviewStatus = VersionReviewStatus.None;
            version.Moderation.ReviewSubmittedAt = null;
            uow.Repository<StoryVersion>().Update(version);
        }
    }
}
