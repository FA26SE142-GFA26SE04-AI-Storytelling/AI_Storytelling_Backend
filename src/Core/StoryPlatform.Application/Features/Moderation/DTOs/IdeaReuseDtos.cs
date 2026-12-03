using System.ComponentModel.DataAnnotations;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

public sealed record IdeaReuseReviewDto(
    int ReviewId,
    int StoryId,
    int StoryGenerationRequestId,
    bool NoCopyrightInfringement,
    bool NoBlockedSensitiveContent,
    bool IsAllowed,
    int ReviewerUserId,
    string? ReviewerName,
    DateTime ReviewedAt,
    string Reason);

public sealed record RemovalRecordSummaryDto(
    int StoryId,
    string? Title,
    int AuthorUserId,
    string? AuthorName,
    DateTime? ArchivedAt,
    string? ArchivedReason,
    string ModerationOutcome,
    List<string> ViolatedParts,
    int? TargetVersionId,
    int? TargetVersionNo,
    string? DecisionReason,
    bool HasSavedInput,
    IdeaReuseReviewDto? CurrentReview);

public sealed record SavedInputReviewDetailDto(
    int StoryId,
    string? Title,
    bool StoryLocked,
    bool HasSavedInput,
    CreatorSavedStoryInputDto? SavedInput,
    List<string> ViolatedParts,
    IdeaReuseReviewDto? CurrentReview,
    List<IdeaReuseReviewDto> History);

public sealed class ReviewSavedInputRequestDto
{
    public bool NoCopyrightInfringement { get; set; }
    public bool NoBlockedSensitiveContent { get; set; }
    public bool AllowReuse { get; set; }

    [Required, StringLength(1000, MinimumLength = 1)]
    public string Reason { get; set; } = string.Empty;
}
