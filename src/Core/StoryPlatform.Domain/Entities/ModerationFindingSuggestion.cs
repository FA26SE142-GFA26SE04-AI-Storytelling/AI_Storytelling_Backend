using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Một lượt AI gợi ý sửa một mục lỗi. Gợi ý không bao giờ tự ghi vào nội dung: chỉ khi Creator bấm Áp dụng
/// thì phần đã kiểm tra mới được ghi vào bản nháp (ghi lại ở <see cref="AppliedVersionId"/>).
/// </summary>
public class ModerationFindingSuggestion : BaseEntity
{
    public int FindingId { get; set; }
    public virtual ModerationReviewFinding? Finding { get; set; }

    public int RequestedByUserId { get; set; }
    public virtual UserAccount? RequestedByUser { get; set; }

    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }

    /// <summary>Phần gốc (JSON theo loại phần) lấy từ phiên bản Moderator đã xem.</summary>
    public string OriginalJson { get; set; } = "{}";

    /// <summary>Phần AI gợi ý đã qua validator + an toàn. Null khi <see cref="FindingSuggestionStatus.SafetyRejected"/>.</summary>
    public string? SuggestedJson { get; set; }

    public string? Explanation { get; set; }
    public FindingSuggestionStatus Status { get; set; } = FindingSuggestionStatus.Ready;

    public int? AppliedVersionId { get; set; }
    public DateTime? AppliedAt { get; set; }
}
