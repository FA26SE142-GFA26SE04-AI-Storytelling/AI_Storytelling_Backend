using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>Một mục lỗi theo vị trí trong quyết định kiểm duyệt; creator phản hồi, moderator kết luận khi duyệt lại.</summary>
public class ModerationReviewFinding : BaseEntity
{
    public int ModerationItemId { get; set; }
    public virtual ModerationItem? ModerationItem { get; set; }

    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    /// <summary>Bản bị báo cáo (bản moderator đang xem khi quyết định).</summary>
    public int StoryVersionId { get; set; }
    public virtual StoryVersion? StoryVersion { get; set; }

    public int? PreviousFindingId { get; set; }
    public virtual ModerationReviewFinding? PreviousFinding { get; set; }

    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }
    public int? SceneIndex { get; set; }
    public string? Quote { get; set; }
    public string TargetSnapshotJson { get; set; } = "{}";
    public string Note { get; set; } = string.Empty;

    public int CreatedByUserId { get; set; }
    public virtual UserAccount? CreatedByUser { get; set; }

    public FindingCreatorResponse? CreatorResponse { get; set; }
    public string? CreatorResponseText { get; set; }
    public DateTime? RespondedAt { get; set; }

    public FindingVerdict? Verdict { get; set; }
    public int? VerdictByUserId { get; set; }
    public virtual UserAccount? VerdictByUser { get; set; }
    public DateTime? VerdictAt { get; set; }

    /// <summary>Mức độ lỗi. Dòng cũ và dữ liệu thiếu mức đều là Minor.</summary>
    public FindingSeverity Severity { get; set; } = FindingSeverity.Minor;

    /// <summary>Mảng JSON mã lý do an toàn (đúng 10 mã trong <c>StoryRejectionReasons.FindingSafetyCodes</c>); null khi Minor.</summary>
    public string? SafetyReasonsJson { get; set; }
}
