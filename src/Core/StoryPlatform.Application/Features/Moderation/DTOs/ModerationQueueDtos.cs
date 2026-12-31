using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

/// <summary>Lệnh nội bộ để một luồng con đưa mục mới vào hàng đợi.</summary>
public class EnqueueModerationItemCommand
{
    public ModerationItemType ItemType { get; set; }
    public int? StoryId { get; set; }
    public int? StoryVersionId { get; set; }
    public int? ContentReportId { get; set; }

    /// <summary>Đánh giá truyện cần Moderator xem (ItemType = StoryRating).</summary>
    public int? StoryRatingId { get; set; }
    public int? ReadingRoadmapId { get; set; }

    /// <summary>Người tạo / nộp nội dung — không ai được duyệt mục có người tạo là chính mình.</summary>
    public int? CreatedByUserId { get; set; }
    public int? SourceChildProfileId { get; set; }

    /// <summary>True khi report có lý do safety_concern (nâng ưu tiên lên Cao).</summary>
    public bool IsSafetyConcern { get; set; }
    public bool IsResubmission { get; set; }
    public int? PreviousItemId { get; set; }

    /// <summary>Người gửi là Creator đối tác: yêu cầu duyệt truyện công khai được ưu tiên Cao (Luồng 5, 5g).</summary>
    public bool IsPartnerCreator { get; set; }
}

public class ModerationItemEventSubmissionDto
{
    public int EventId { get; set; }
    public string EventTitle { get; set; } = string.Empty;
    public DateTime? ReviewCutoffAt { get; set; }
    public int EventSubmissionId { get; set; }
}

public class ModerationQueueQueryDto
{
    public ModerationItemType? ItemType { get; set; }

    /// <summary>Mặc định chỉ xem mục đang chờ (Pending).</summary>
    public ModerationItemStatus? Status { get; set; }
    public ModerationPriority? Priority { get; set; }

    /// <summary>True: chỉ hiện mục đã quá hạn SLA.</summary>
    public bool OnlyOverdue { get; set; }

    /// <summary>True: chỉ hiện bài dự thi còn hiệu lực của các sự kiện người gọi phụ trách (hoặc mọi bài dự thi với Admin).</summary>
    public bool OnlyMyEventSubmissions { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class ModerationItemSummaryDto
{
    public int Id { get; set; }
    public string ItemType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public int? StoryId { get; set; }
    /// <summary>Tên truyện để nhận diện mục trong hàng đợi; không chứa nội dung bản thảo.</summary>
    public string? StoryTitle { get; set; }
    /// <summary>
    /// Link ảnh bìa để nhận diện truyện, chỉ có ở danh sách hàng đợi. Null với vùng xám và truyện riêng của gia đình:
    /// ảnh của các truyện này chỉ xem được sau khi nhận xử lý.
    /// </summary>
    public string? StoryCoverUrl { get; set; }
    public int? StoryVersionId { get; set; }
    public int? ContentReportId { get; set; }
    public int? ReadingRoadmapId { get; set; }
    /// <summary>
    /// Mã tài khoản gửi mục: Creator với PublicStoryReview / PublicStoryRemoval, Moderator với ContentReport
    /// là yêu cầu rà soát. Null với report của phụ huynh (ẩn danh) và các loại mục khác.
    /// </summary>
    public int? CreatedByUserId { get; set; }
    /// <summary>Tên hiển thị của người gửi ở trên (họ tên, dự phòng tên đăng nhập); không trả email.</summary>
    public string? CreatedByName { get; set; }
    public bool IsResubmission { get; set; }
    public DateTime? SlaDueAt { get; set; }
    public bool IsOverdue { get; set; }
    public int? ClaimedByUserId { get; set; }

    /// <summary>Họ tên người đang giữ hoặc đã xử lý mục (tên đăng nhập nếu chưa có họ tên); null khi chưa có người nhận.</summary>
    public string? ClaimedByName { get; set; }
    public DateTime? ClaimedAt { get; set; }

    /// <summary>Lúc mục tự trả về hàng đợi nếu chưa quyết định (ClaimedAt + thời gian giữ mục Admin cấu hình).</summary>
    public DateTime? ClaimExpiresAt { get; set; }

    /// <summary>
    /// Moderator đã yêu cầu sửa và đang được dành riêng bài gửi lại này; người khác chưa nhận được. Chỉ có ở danh sách
    /// hàng đợi, null khi mục mở cho mọi người.
    /// </summary>
    public int? ReservedForUserId { get; set; }
    public string? ReservedForName { get; set; }
    /// <summary>Lúc hết thời gian dành riêng, mục mở cho mọi Moderator.</summary>
    public DateTime? ReservedUntil { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<ModerationItemEventSubmissionDto> EventSubmissions { get; set; } = new();
}

/// <summary>Chi tiết hàng đợi của mục đang nhận. Nội dung truyện thật do từng luồng con dựng, không nằm ở đây.</summary>
public class ModerationItemDetailDto : ModerationItemSummaryDto
{
    public int RowVersion { get; set; }
    public string? Flags { get; set; }
    public string? Checklist { get; set; }
    public string? ReviewProgress { get; set; }
    /// <summary>Truyện đang được dùng ở đâu; chỉ có ở PublicStoryRemoval / PublicStoryReview, null với loại khác.</summary>
    public StoryImpactDto? StoryImpact { get; set; }
}

public class GrantReviewViewRequestDto
{
    /// <summary>"published_content" (cần StoryId) hoặc "roadmap_templates" (cần ReadingRoadmapId).</summary>
    public string SourceTab { get; set; } = string.Empty;
    public int? StoryId { get; set; }
    public int? StoryVersionId { get; set; }
    public int? ReadingRoadmapId { get; set; }
}

public class ModerationReviewViewDto
{
    public int Id { get; set; }
    public string SourceTab { get; set; } = string.Empty;
    public int? StoryId { get; set; }
    public int? StoryVersionId { get; set; }
    public int? ReadingRoadmapId { get; set; }
    public DateTime GrantedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

/// <summary>Truyện đang được dùng ở đâu; chỉ có ở mục PublicStoryRemoval / PublicStoryReview.</summary>
public class StoryImpactDto
{
    /// <summary>Số mục lộ trình của bé đang Waiting/Open chứa truyện này.</summary>
    public int ActiveRoadmapItemCount { get; set; }
}

/// <summary>
/// Thống kê hàng đợi và SLA cho Moderator (F-19). Chỉ có số tổng hợp, không có nội dung truyện, feedback hay dữ liệu của trẻ.
/// </summary>
public class ModerationStatisticsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    /// <summary>Thời điểm tính các số của hàng đợi (Pending, Claimed, Overdue).</summary>
    public DateTime AsOfUtc { get; set; }
    public int Pending { get; set; }
    public int Claimed { get; set; }
    /// <summary>Mục còn Pending / Claimed và đã quá SlaDueAt tại AsOfUtc.</summary>
    public int Overdue { get; set; }
    public List<ModerationQueueCountDto> QueueByType { get; set; } = [];

    /// <summary>Số mục chính Moderator đang gọi đã quyết định trong kỳ (theo DecidedAt).</summary>
    public int MyApproved { get; set; }
    public int MyRejected { get; set; }
    public int MyChangesRequested { get; set; }
    public List<ModerationDecisionCountDto> MyDecisionsByType { get; set; } = [];

    /// <summary>Mục gửi lại (IsResubmission) được tạo trong kỳ.</summary>
    public int ResubmissionCount { get; set; }
    /// <summary>Mục vùng xám (GrayZoneStory) được tạo trong kỳ.</summary>
    public int GrayZoneCount { get; set; }
}

public class ModerationQueueCountDto
{
    public string ItemType { get; set; } = string.Empty;
    public int Pending { get; set; }
    public int Claimed { get; set; }
    public int Overdue { get; set; }
}

public class ModerationDecisionCountDto
{
    public string ItemType { get; set; } = string.Empty;
    public int Approved { get; set; }
    public int Rejected { get; set; }
    public int ChangesRequested { get; set; }
}
