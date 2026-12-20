using System.ComponentModel.DataAnnotations;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.StoryReview.DTOs;

namespace StoryPlatform.Application.Features.CreatorAuthoring.DTOs;

public sealed record ManualVocabularyStateDto(
    IReadOnlyList<VocabularyItemDto> Items,
    bool Valid,
    string? Issue)
{
    public RegenerationCounterDto? Regeneration { get; init; }
}

public sealed record ManualQuizStateDto(
    IReadOnlyList<QuizItemDto> Items,
    bool Valid,
    string? Issue)
{
    public RegenerationCounterDto? Regeneration { get; init; }
}

public sealed record ManualListeningStateDto(
    bool Required,
    int Age,
    IReadOnlyList<ListeningPlanItemDto> Plan,
    IReadOnlyList<ListeningInteractionReviewDto> Items,
    IReadOnlyList<ListeningIssueDto> Issues,
    string? ShortfallReason,
    bool Complete)
{
    public IReadOnlyList<ListeningRegenerationDto>? Regenerations { get; init; }
    /// <summary>Truyện đủ đoạn để tạo bộ nghe; thiếu vài loại mà truyện không làm được thì vẫn tạo được các loại còn lại.</summary>
    public bool CanGenerate { get; init; }
}

public sealed record ManualLearningPackageDto(
    int StoryId,
    int VersionId,
    string OutputMode,
    int Age,
    int ReadingLevel,
    ManualVocabularyStateDto Vocabulary,
    ManualQuizStateDto Quiz,
    ManualListeningStateDto Listening,
    bool ReadyToConfirm,
    IReadOnlyList<string> BlockingIssues);

public sealed record UpdateManualVocabularyRequestDto
{
    [Range(1, int.MaxValue)] public int VersionId { get; init; }
    [Required] public List<VocabularyItemDto> Items { get; init; } = [];
}

public sealed record UpdateManualQuizRequestDto
{
    [Range(1, int.MaxValue)] public int VersionId { get; init; }
    [Required] public List<QuizItemDto> Items { get; init; } = [];
}
