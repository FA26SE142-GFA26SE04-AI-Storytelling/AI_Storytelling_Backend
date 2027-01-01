using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Quy tắc của hàng đợi kiểm duyệt (Moderator Mục 2); các mốc thời gian do Admin cấu hình (SystemSettingCatalog).
/// </summary>
public static class ModerationQueuePolicy
{
    internal static string? DisplayName(UserAccount? user) =>
        user == null ? null : string.IsNullOrWhiteSpace(user.FullName)
            ? (string.IsNullOrWhiteSpace(user.Username) ? null : user.Username)
            : user.FullName;

    /// <summary>Quá số giờ này kể từ lúc nhận mà chưa quyết định thì mục tự trả về hàng đợi.</summary>
    /// <param name="claimHours">Giá trị của <see cref="SystemSettingKeys.ModerationClaimTimeoutHours"/>.</param>
    public static bool IsClaimExpired(ModerationItem item, int claimHours, DateTime now) =>
        item.ClaimedAt is not { } claimedAt || claimedAt.AddHours(claimHours) <= now;

    public static string ClaimExpiredMessage(int claimHours) =>
        $"Mục đã quá {claimHours} giờ kể từ lúc nhận và sẽ được trả về hàng đợi. Vui lòng nhận lại.";

    /// <summary>
    /// Quyền cần có để nhận một loại mục. Báo cáo nội dung và đánh giá truyện đòi quyền chỉ Moderator giữ, nên
    /// Administrator không nhận được kể cả khi không còn Moderator (Luồng 5).
    /// </summary>
    public static string ClaimPermission(ModerationItemType itemType) => itemType switch
    {
        ModerationItemType.PublicStoryReview => Permissions.Review.PublicStory,
        ModerationItemType.GrayZoneStory => Permissions.Review.GrayZone,
        ModerationItemType.ContentReport => Permissions.Moderation.ReportReview,
        ModerationItemType.RoadmapTemplateReview => Permissions.Review.Roadmap,
        ModerationItemType.PublicStoryRemoval => Permissions.Review.CreatorPublication,
        ModerationItemType.StoryRating => Permissions.Moderation.RatingModerate,
        _ => Permissions.Moderation.QueueProcess,
    };

    /// <summary>Khóa cấu hình hạn xử lý (giờ) của một loại mục.</summary>
    public static string SlaSettingKey(ModerationItemType itemType) => itemType switch
    {
        ModerationItemType.GrayZoneStory => SystemSettingKeys.ModerationSlaGrayZoneHours,
        ModerationItemType.ContentReport => SystemSettingKeys.ModerationSlaContentReportHours,
        _ => SystemSettingKeys.ModerationSlaDefaultHours
    };

    /// <param name="isPartnerCreator">Truyện gửi duyệt của Creator đối tác được ưu tiên Cao (Luồng 5, 5g); checklist không đổi.</param>
    public static ModerationPriority GetPriority(
        ModerationItemType itemType, bool isSafetyConcern, bool isPartnerCreator = false) => itemType switch
    {
        ModerationItemType.GrayZoneStory => ModerationPriority.High,
        ModerationItemType.ContentReport => isSafetyConcern ? ModerationPriority.High : ModerationPriority.Medium,
        ModerationItemType.PublicStoryReview => isPartnerCreator ? ModerationPriority.High : ModerationPriority.Medium,
        _ => ModerationPriority.Low
    };
}

/// <summary>Bài gửi lại đang dành riêng cho Moderator đã yêu cầu sửa; chỉ người này nhận được tới <paramref name="Until"/>.</summary>
internal sealed record ResubmissionReservation(UserAccount Reviewer, DateTime Until);

/// <summary>
/// Truyện công khai gửi lại sau khi bị yêu cầu sửa được dành cho đúng người đã yêu cầu, trong số giờ của
/// <see cref="SystemSettingKeys.ModerationResubmissionPriorityHours"/> kể từ lúc gửi lại (0 = tắt). Tính lúc đọc, không lưu
/// thêm cột: quá hạn, hoặc người đó không còn duyệt được bài này, thì mục tự mở cho mọi Moderator.
/// </summary>
internal static class ResubmissionReservations
{
    /// <param name="canReviewEvents">Moderator (id) có phụ trách mọi sự kiện mà bài đang dự thi không.</param>
    public static async Task<Dictionary<int, ResubmissionReservation>> LoadAsync(
        IUnitOfWork uow, IAccessPolicy accessPolicy, IEnumerable<ModerationItem> items, int hours, DateTime now,
        Func<ModerationItem, int, bool> canReviewEvents, CancellationToken ct = default)
    {
        var result = new Dictionary<int, ResubmissionReservation>();
        var candidates = items.Where(item => item.ItemType == ModerationItemType.PublicStoryReview
            && item.Status == ModerationItemStatus.Pending && item.EscalatedAt == null
            && item.IsResubmission && item.PreviousItemId.HasValue
            && item.CreatedAt.AddHours(hours) > now).ToList();
        if (hours <= 0 || candidates.Count == 0
            || !await accessPolicy.RoleHoldsAsync(
                RoleCodes.Moderator, ModerationQueuePolicy.ClaimPermission(ModerationItemType.PublicStoryReview), ct))
        {
            return result;
        }

        var previousIds = candidates.Select(item => item.PreviousItemId!.Value).Distinct().ToList();
        var reviewerByItem = (await uow.Repository<ModerationItem>().FindAsync(
                item => previousIds.Contains(item.Id) && item.Status == ModerationItemStatus.ChangesRequested
                        && item.DecidedByUserId != null, cancellationToken: ct))
            .ToDictionary(item => item.Id, item => item.DecidedByUserId!.Value);
        if (reviewerByItem.Count == 0) return result;

        var reviewerIds = reviewerByItem.Values.Distinct().ToList();
        var reviewers = (await uow.Repository<UserAccount>().FindAsync(
                user => reviewerIds.Contains(user.Id) && user.Role == UserRole.Moderator
                        && user.Status == AccountStatus.Active && !user.IsDeleted
                        && (user.LockedUntil == null || user.LockedUntil <= now), cancellationToken: ct))
            .ToDictionary(user => user.Id);

        foreach (var item in candidates)
        {
            if (reviewerByItem.TryGetValue(item.PreviousItemId!.Value, out var reviewerId)
                && reviewers.TryGetValue(reviewerId, out var reviewer)
                && item.CreatedByUserId != reviewerId
                && canReviewEvents(item, reviewerId))
            {
                result[item.Id] = new(reviewer, item.CreatedAt.AddHours(hours));
            }
        }

        return result;
    }

    /// <summary>Như <see cref="LoadAsync"/> cho một mục, tự kiểm phân công sự kiện.</summary>
    public static async Task<ResubmissionReservation?> FindAsync(
        IUnitOfWork uow, IAccessPolicy accessPolicy, ModerationItem item, int hours, DateTime now, CancellationToken ct = default)
    {
        var found = await LoadAsync(uow, accessPolicy, [item], hours, now, (_, _) => true, ct);
        if (!found.TryGetValue(item.Id, out var reservation)) return null;
        var access = await EventSubmissionModerationAccess.CheckActorAccessAsync(uow, reservation.Reviewer, item, now, ct);
        return access.IsAllowed ? reservation : null;
    }
}
