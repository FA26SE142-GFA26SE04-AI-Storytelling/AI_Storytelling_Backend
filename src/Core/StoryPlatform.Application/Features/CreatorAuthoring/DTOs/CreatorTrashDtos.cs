namespace StoryPlatform.Application.Features.CreatorAuthoring.DTOs;

public sealed record CreatorTrashedStoryDto(
    int StoryId,
    string Title,
    string Source,
    string Status,
    string ModerationOutcome,
    string TrashKind,
    DateTime TrashedAt,
    DateTime RestoreDeadlineAt,
    string? CoverImageUrl,
    int LastVersionNo,
    string? ArchivedReason,
    List<string> ViolatedParts,
    bool CanRestore);

public sealed record CreatorTrashActionResultDto(
    int StoryId,
    string TrashKind,
    DateTime TrashedAt,
    DateTime RestoreDeadlineAt);
