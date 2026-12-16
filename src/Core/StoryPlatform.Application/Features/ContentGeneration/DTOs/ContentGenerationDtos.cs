using System.ComponentModel.DataAnnotations;

namespace StoryPlatform.Application.Features.ContentGeneration.DTOs;

public sealed class RetryContentGenerationRequestDto
{
    [Required, StringLength(100, MinimumLength = 8)]
    public string RetryKey { get; init; } = string.Empty;
}

public sealed class ContentQualityGateFailureDto
{
    public string Gate { get; init; } = string.Empty;
    public string ReasonCode { get; init; } = string.Empty;
    public IReadOnlyList<string> Violations { get; init; } = [];
}

public sealed class ContentQualityFailureDto
{
    public StoryPlatform.Contracts.AI.Models.ContentReadabilityFeedback? Readability { get; init; }
    public int RefinementAttempts { get; init; }
    public decimal? SafetyScore { get; init; }
    public IReadOnlyList<ContentQualityGateFailureDto> FailedGates { get; init; } = [];
}

public sealed class ContentGenerationProgressDto
{
    public double? ElapsedSeconds { get; init; }
    public int? RefinementAttempts { get; init; }
    public int? LastMeasuredWordCount { get; init; }
    public int? MinimumWords { get; init; }
    public int? MaximumWords { get; init; }
    public int StoryId { get; init; }
    public string OutputMode { get; init; } = "learning";
    public string StoryStatus { get; init; } = string.Empty;
    public string CurrentStep { get; init; } = "not_started";
    public string Content { get; init; } = "not_started";
    public string Vocabulary { get; init; } = "not_started";
    public string Quiz { get; init; } = "not_started";
    public string Listening { get; init; } = "not_started";
    public IReadOnlyList<int> MissingListeningAges { get; init; } = [];
    public IReadOnlyList<ListeningGenerationDetailDto> ListeningDetails { get; init; } = [];
    public bool IsComplete { get; init; }
    public bool WaitingForModeration { get; init; }
    public string? LastErrorCode { get; init; }
    /// <summary>Lỗi do ai: <c>system</c>, <c>user</c> hoặc <c>unknown</c>; null khi không có lỗi.</summary>
    public string? LastErrorSource { get; init; }
    public ContentQualityFailureDto? QualityFailure { get; init; }
    public int? StableStoryVersionId { get; init; }
    public int VocabularyTarget { get; init; }
    public int QuizTarget { get; init; }
    public int VocabularyCount { get; init; }
    public int QuizCount { get; init; }
    public int TotalLearningBatches { get; init; }
    public int CompletedLearningBatches { get; init; }
    public IReadOnlyList<string> LearningWarnings { get; init; } = [];
}

public sealed record ListeningGenerationDetailDto(string Type, string Status, int ProviderCalls, int ValidationFailures,
    string? ErrorCode, string? ValidationCode, bool CanRetry, DateTime? NextRetryAt, int? RequiredCount, int SavedCount);
