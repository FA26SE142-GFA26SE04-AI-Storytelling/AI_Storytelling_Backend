using StoryPlatform.Application.Features.AccessControl;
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
