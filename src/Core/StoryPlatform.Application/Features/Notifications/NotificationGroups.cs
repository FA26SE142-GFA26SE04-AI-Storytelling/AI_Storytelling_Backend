using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Notifications;

/// <summary>Nhóm hiển thị của Trung tâm thông báo.</summary>
public static class NotificationGroups
{
    public const string Stories = "stories";
    public const string Children = "children";
    public const string Supervisors = "supervisors";
    public const string Account = "account";
    public const string Moderation = "moderation";

    private static readonly string[] All =
        [Stories, Children, Supervisors, Account, Moderation];

    public static string For(NotificationType type) => type switch
    {
        NotificationType.SupervisionInvite
            or NotificationType.SupervisionInviteResult
            or NotificationType.SupervisionRevoked
            or NotificationType.PermissionRequest
            or NotificationType.PermissionRequestResult
            or NotificationType.OwnershipTransferRequest
            or NotificationType.OwnershipTransferResult => Supervisors,

        NotificationType.RoadmapStoryAdded
            or NotificationType.RoadmapStoryRemoved
            or NotificationType.RoadmapCompleted
            or NotificationType.StorySummarySent
            or NotificationType.ChildAgedUp
            or NotificationType.ChildAgeRangeExceeded
            or NotificationType.ChildBadgeEarned => Children,

        NotificationType.ContentReported
            or NotificationType.ModerationSlaWarning
            or NotificationType.RoadmapTemplateReviewRequested
            or NotificationType.PublicStoryReviewRequested
            or NotificationType.ContentModerationResult
            or NotificationType.CreatorContentReported
            or NotificationType.BadgeApprovalRequested
            or NotificationType.BadgeApprovalDecided => Moderation,

        NotificationType.ContentReportResolved
            or NotificationType.ContentRevisionDueSoon
            or NotificationType.ContentRevisionExpiredUnpublished
            or NotificationType.StoryRatingPublished
            or NotificationType.StoryRatingModerated => Stories,

        _ => Account
    };

    public static bool IsValid(string? group) =>
        group != null && All.Contains(group);

    public static IReadOnlyList<NotificationType> TypesIn(string group) =>
        Enum.GetValues<NotificationType>()
            .Where(type => For(type) == group)
            .ToList();
}
