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
}
public sealed record CreatorSafetyCheckDto(bool Required, string State, string? Zone);
