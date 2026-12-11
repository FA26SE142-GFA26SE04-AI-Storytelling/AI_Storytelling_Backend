namespace StoryPlatform.Application.Features.StoryRatings.DTOs;

/// <summary>
/// Chi tiết mục kiểm duyệt đánh giá cho Moderator. Không có id, họ tên đầy đủ hay email
/// của người viết đánh giá và người báo cáo.
/// </summary>
public class StoryRatingModerationDetailDto
{
    public int ItemId { get; set; }
    public int RatingId { get; set; }
    public int StoryId { get; set; }
    public string? StoryTitle { get; set; }

    /// <summary>"Phụ huynh H***".</summary>
    public string ReviewerName { get; set; } = string.Empty;

    public int Rating { get; set; }
    public string? Comment { get; set; }

    /// <summary>Published (đang hiện, bị báo cáo) hoặc PendingModeration.</summary>
    public string RatingStatus { get; set; } = string.Empty;

    /// <summary>"Screening" (lọc tự động giữ lại) hoặc "Report" (bị báo cáo).</summary>
    public string HoldSource { get; set; } = string.Empty;

    /// <summary>LINK, BLOCKED_TERM hoặc LOW_RATING_WITH_TEXT (chỉ còn ở mục cũ tạo trước rules-v2) khi HoldSource = Screening.</summary>
    public string? ScreeningReasonCode { get; set; }

    public List<StoryRatingReportItemDto> Reports { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>Một báo cáo gắn với mục; không có danh tính người báo cáo.</summary>
public class StoryRatingReportItemDto
{
    public string Reason { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class HideStoryRatingRequestDto
{
    /// <summary>Bắt buộc, tối đa 1000 ký tự; người viết đánh giá đọc được lý do này.</summary>
    public string Reason { get; set; } = string.Empty;
}

public class StoryRatingDecisionResultDto
{
    public int ItemId { get; set; }
    public int RatingId { get; set; }

    /// <summary>"Approved" hoặc "Hidden".</summary>
    public string Decision { get; set; } = string.Empty;

    public string RatingStatus { get; set; } = string.Empty;
    public DateTime DecidedAt { get; set; }
}

/// <summary>Lọc danh sách đánh giá đang hiện cho Moderator; PageSize bị giới hạn 1–50.</summary>
public class ModeratorStoryRatingQueryDto
{
    public int? StoryId { get; set; }

    /// <summary>Lọc theo số sao 1–5; bỏ trống = mọi số sao.</summary>
    public int? Rating { get; set; }

    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

/// <summary>Một đánh giá đang hiện trong trang Moderator; tên người viết chỉ hiện chữ cái đầu.</summary>
public class ModeratorStoryRatingDto
{
    public int RatingId { get; set; }
    public int StoryId { get; set; }
    public string? StoryTitle { get; set; }
    public string ReviewerName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Số báo cáo đang mở của đánh giá này.</summary>
    public int OpenReportCount { get; set; }
}

public class RemoveStoryRatingRequestDto
{
    /// <summary>Bắt buộc, tối đa 1000 ký tự; người viết đánh giá đọc được lý do này.</summary>
    public string Reason { get; set; } = string.Empty;
}

public class StoryRatingRemovalResultDto
{
    public int RatingId { get; set; }
    public DateTime RemovedAt { get; set; }

    /// <summary>Số báo cáo đang mở được đóng cùng lúc.</summary>
    public int ClosedReportCount { get; set; }
}
