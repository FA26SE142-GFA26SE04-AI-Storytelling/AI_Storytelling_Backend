using System.ComponentModel.DataAnnotations;
namespace StoryPlatform.Application.Features.Moderation.DTOs;
public sealed record CreatorRemovalRequest
{
    [Required, StringLength(2000, MinimumLength = 1)] public string Reason { get; init; } = string.Empty;
}
public sealed record CreatorRevisionRequest
{
    [Range(1, int.MaxValue)] public int SourceVersionId { get; init; }
}
public sealed record RemovalDecisionRequest
{
    public bool Approve { get; init; }
    [Required, StringLength(2000, MinimumLength = 1)] public string Reason { get; init; } = string.Empty;
    [Range(0, int.MaxValue)] public int RowVersion { get; init; }
}
public sealed record CreatorPublicationResult(int StoryId, int VersionId, int? ItemId, string Status, string RevisionToken);

public sealed record CreatorPublicationStatus(int StoryId, int VersionId, bool IsPublished, string ReviewStatus, int? OpenItemId, string? OpenItemType, string? OpenItemStatus)
{
    /// <summary>Số mục lỗi của lần yêu cầu sửa mới nhất và số mục creator đã phản hồi.</summary>
    public DateTime? RevisionDueAt { get; init; }
    public bool RevisionExpiredUnpublished { get; init; }
    public int FindingCount { get; init; }
    public int AnsweredFindingCount { get; init; }
    public CreatorSafetyCheckDto SafetyCheck { get; init; } = new(false, "Unavailable", null);
    public bool CanResubmitWithdrawn { get; init; }
    public List<PublicReviewLabelDto> Labels { get; init; } = new();
    public List<PublicReviewLabelDto> LastProposedLabels { get; init; } = new();
    public bool CanResubmitLabels { get; init; }
    public bool IsArchived { get; init; }
    public DateTime? ArchivedAt { get; init; }
    public string? ArchivedReason { get; init; }
    public string? LatestDecisionType { get; init; }
    public string? LatestDecisionStatus { get; init; }
    public string? LatestDecisionReason { get; init; }
    public DateTime? LatestDecidedAt { get; init; }
    public string? ReviewFeedback { get; init; }
    public string ModerationOutcome { get; init; } = "None";
    public List<string> ViolatedParts { get; init; } = new();
    public int? TargetVersionId { get; init; }
    public int? TargetVersionNo { get; init; }
    public bool IsLocked { get; init; }
    /// <summary>Truyện đang có báo cáo nội dung chờ Moderator xử lý: chưa được gửi yêu cầu gỡ hay tạo bản sửa.</summary>
    public bool HasOpenContentReport { get; init; }
    public bool IsTrashed { get; init; }
    public DateTime? TrashedAt { get; init; }
    public DateTime? RestoreDeadlineAt { get; init; }
    public CreatorStoryAllowedActionsDto AllowedActions { get; init; } = new(false, false, false, false, false, false, false, false, false, false, false);
    public List<CreatorApprovalHistoryDto> PriorApprovals { get; init; } = new();
    public List<CreatorModerationDecisionHistoryDto> RemovalHistory { get; init; } = new();
}
public sealed record CreatorSafetyCheckDto(bool Required, string State, string? Zone);

public sealed record CreatorStoryAllowedActionsDto(
    bool CanCreateRevision,
    bool CanViewRemovalReason,
    bool CanEditContent,
    bool CanEditMedia,
    bool CanEditCover,
    bool CanSubmitReview,
    bool CanResumeAi,
    bool CanReuseIdea,
    bool HasSavedInput,
    bool CanMoveToTrash,
    bool CanRestoreFromTrash);

public sealed record CreatorApprovalHistoryDto(
    int ItemId,
    int? VersionId,
    int? VersionNo,
    DateTime? ApprovedAt,
    string? DecidedByName);

public sealed record CreatorModerationDecisionHistoryDto(
    int ItemId,
    string DecisionType,
    string Outcome,
    string Status,
    string? ArchivedReason,
    string? Reason,
    List<string> ViolatedParts,
    int? TargetVersionId,
    int? TargetVersionNo,
    DateTime? DecidedAt,
    string? DecidedByName);

/// <summary>
/// Một báo cáo nội dung về truyện của Creator. Không chứa người báo cáo, mô tả hay minh chứng của họ.
/// State: UnderReview, Dismissed, ChangesRequested, RemovedAndLocked, Closed.
/// </summary>
public sealed record CreatorContentReportDto(
    int ReportId,
    int StoryId,
    string? StoryTitle,
    int? VersionId,
    int? VersionNo,
    string Reason,
    bool IsInternalReview,
    string State,
    DateTime ReportedAt,
    DateTime? DecidedAt,
    string? DecisionReason,
    List<string> ViolatedParts,
    string? ArchivedReason,
    bool StoryLocked)
{
    /// <summary>Mã lý do gỡ &amp; khóa Moderator đã chọn (xem StoryRejectionReasons).</summary>
    public List<string> RejectionReasons { get; init; } = new();
    /// <summary>Số mục lỗi của quyết định yêu cầu sửa và số mục creator đã phản hồi (0 khi chưa quyết định).</summary>
    public bool IsPublished { get; init; }
    public DateTime? RevisionDueAt { get; init; }
    public bool RevisionExpiredUnpublished { get; init; }
    public int FindingCount { get; init; }
    public int AnsweredFindingCount { get; init; }
}
