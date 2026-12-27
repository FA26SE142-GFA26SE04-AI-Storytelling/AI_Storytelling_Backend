namespace StoryPlatform.Domain.Enums;

/// <summary>
/// Loại thông báo theo Luồng 1 Mục 7b. Các giá trị legacy chỉ được giữ để
/// tương thích dữ liệu cũ và không dùng khi tạo thông báo mới.
/// </summary>
public enum NotificationType
{
    SupervisionInvite = 1,
    SupervisionInviteResult = 2,
    SupervisionRevoked = 3,
    PermissionRequest = 4,
    PermissionRequestResult = 5,
    OwnershipTransferRequest = 6,
    OwnershipTransferResult = 7,
    AccountSecurityChanged = 8,
    AdminRoleChanged = 13,
    ContentReported = 14,
    ModerationSlaWarning = 15,
    ContentReportResolved = 16,
    PaymentConfirmed = 17,
    ContentReportEscalated = 18,
    ContentModerationResult = 19,
    StoryModerationResult = 20,
    StoryArchivedByModeration = 21,
    CreatorContentFlagged = 22,
    CommunityLibraryReviewed = 23,
    StaffInvite = 25,
    RoadmapStoryAdded = 26,
    RoadmapStoryRemoved = 27,
    RoadmapCompleted = 28,
    /// <summary>Trẻ gửi tóm tắt cuối truyện (ghi âm hoặc đánh cờ) cho chủ hồ sơ.</summary>
    StorySummarySent = 31,
    /// <summary>Gói tháng còn không quá 3 ngày và chưa gia hạn (Luồng 2, 2g).</summary>
    SubscriptionExpiring = 32,
    /// <summary>Truyện của Creator vừa có một đánh giá được hiện công khai.</summary>
    StoryRatingPublished = 33,
    /// <summary>Moderator đã duyệt hoặc ẩn đánh giá của phụ huynh.</summary>
    StoryRatingModerated = 34,
    /// <summary>Admin đã duyệt đơn đăng ký Content Creator (Luồng 5, M5).</summary>
    CreatorApplicationApproved = 35,
    /// <summary>Admin đã từ chối đơn đăng ký Content Creator, kèm lý do (Luồng 5, M5).</summary>
    CreatorApplicationRejected = 36,
    /// <summary>Creator lên hoặc mất cấp đối tác (Luồng 5, 5g).</summary>
    CreatorTierChanged = 37,
    /// <summary>Admin đã chuyển khoản số dư cho Creator và đánh dấu Đã chi (Luồng 5, 5h).</summary>
    CreatorPayoutPaid = 38,
    /// <summary>Admin huỷ một lần chi, số dư được cộng lại (Luồng 5, 5h).</summary>
    CreatorPayoutCancelled = 39,
    /// <summary>Lượt AI đang giữ của một truyện bỏ dở đã được trả lại (Luồng 2, UC-L2-09).</summary>
    StoryCreditReleased = 40,
    /// <summary>Người tham gia trúng giải sự kiện sau khi Admin phê duyệt danh sách trao giải.</summary>
    EventAwardApproved = 41,
    /// <summary>Sự kiện đã kết thúc — cảm ơn và tóm tắt đóng góp cá nhân của người tham gia.</summary>
    EventEnded = 42,
    /// <summary>Kết quả sự kiện đã được công bố cho mọi người tham gia.</summary>
    EventResultPublished = 43,
    /// <summary>Suất giải thưởng bị thu hồi trong thời gian khiếu nại kèm lý do.</summary>
    EventAwardRevoked = 44,
    /// <summary>Đơn khiếu nại sự kiện đã được Moderator chấp nhận.</summary>
    EventAppealAccepted = 45,
    /// <summary>Một lộ trình mẫu mới được gửi vào hàng chờ duyệt của Moderator.</summary>
    RoadmapTemplateReviewRequested = 46,
    /// <summary>Bé vừa tròn tuổi mới theo tháng/năm sinh; tuổi (và nhóm tuổi nếu đổi) đã được cập nhật tự động.</summary>
    ChildAgedUp = 47,
    /// <summary>Bé đã quá 10 tuổi: hồ sơ vẫn dùng bộ nội dung của tuổi 10, phụ huynh cần biết (gửi một lần).</summary>
    ChildAgeRangeExceeded = 48,
    /// <summary>Creator vừa gửi truyện công khai vào hàng chờ duyệt của Moderator.</summary>
    PublicStoryReviewRequested = 49,
    /// <summary>Truyện của Creator vừa bị báo cáo và đang chờ Moderator xem xét.</summary>
    CreatorContentReported = 50,
    BadgeApprovalRequested = 51,
    BadgeApprovalDecided = 52,
    /// <summary>Kỳ thu nhập vừa chốt đã cộng vào số dư của Creator (Luồng 5, 5h).</summary>
    CreatorPeriodEarningCredited = 53,
    /// <summary>Một kỳ thu nhập Creator vừa được chốt (bấm tay hoặc tự động); gửi Admin để chi trả (Luồng 5, 5h).</summary>
    CreatorEarningPeriodClosed = 54,
    /// <summary>Bé vừa nhận một huy hiệu; gửi chủ hồ sơ (payload: childProfileId, nickname, badgeCode, badgeName).</summary>
    ChildBadgeEarned = 55,
    /// <summary>
    /// Kỳ thu nhập vừa chốt mà Creator có số dư nhưng chưa nhập thông tin nhận tiền: yêu cầu bổ sung để được chi trả
    /// (payload: periodId, periodStart, periodEnd, balanceVnd, minimumPayoutVnd).
    /// </summary>
    CreatorPayoutAccountRequired = 56,

    /// <summary>Báo Creator truyện còn công khai nhưng sắp hết hạn sửa lỗi Nhẹ.</summary>
    ContentRevisionDueSoon = 57,

    /// <summary>Báo Creator truyện đã bị gỡ khỏi thư viện vì quá hạn sửa lỗi Nhẹ.</summary>
    ContentRevisionExpiredUnpublished = 58,

    /// <summary>Phụ huynh đang có truyện chia sẻ cần đăng ký trước hạn để tiếp tục nhận thu nhập (payload: transitionEndsAt).</summary>
    ParentIncomeEnrollmentRequired = 59,

    /// <summary>Admin duyệt đơn nhận thu nhập của phụ huynh.</summary>
    ParentIncomeApproved = 60,

    /// <summary>Admin từ chối đơn nhận thu nhập (payload: reason).</summary>
    ParentIncomeRejected = 61,

    /// <summary>Admin tạm dừng tính thu nhập mới (payload: reason).</summary>
    ParentIncomeSuspended = 62,

    /// <summary>Admin mở lại việc tính thu nhập.</summary>
    ParentIncomeResumed = 63,

    /// <summary>Admin vừa cấp hoặc trừ lượt tạo truyện AI của phụ huynh (payload: amount, totalRemaining, reason).</summary>
    CreditAdjusted = 64
}
