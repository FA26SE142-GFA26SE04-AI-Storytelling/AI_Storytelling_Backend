using System.ComponentModel.DataAnnotations;

namespace StoryPlatform.Application.Features.AIStoryInput.DTOs;

public sealed class AIStoryInputContextDto
{
    public int ChildProfileId { get; init; }
    public string ChildNickname { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    /// <summary>Tuổi chính xác của bé (theo hồ sơ); null khi hồ sơ chưa có ngày sinh.</summary>
    public int? Age { get; init; }
    public int ReadingLevel { get; init; }
    public string DefaultVocabularyLevel { get; init; } = string.Empty;
    public IReadOnlyList<string> AvailableVocabularyLevels { get; init; } = [];
    public string DefaultLanguage { get; init; } = string.Empty;
    public IReadOnlyList<string> AvailableLanguages { get; init; } = [];
    public IReadOnlyList<string> AvailableOutputModes { get; init; } = ["learning", "reading_media_only"];
    public int MaximumLength { get; init; }
    public int RecommendedTargetLength { get; init; }
    public string RequiredApprovalMode { get; init; } = string.Empty;
    public bool ParentalGateEnabled { get; init; }
    public decimal? SafetyScoreThreshold { get; init; }
    public decimal? ReadabilityScoreThreshold { get; init; }
    public string? ComprehensionGoal { get; init; }
    public IReadOnlyList<string> Interests { get; init; } = [];
    public IReadOnlyList<string> AllowedCategoryCodes { get; init; } = [];
    public IReadOnlyList<string> RestrictedCategoryCodes { get; init; } = [];
    public IReadOnlyList<string> BlockedCategoryCodes { get; init; } = [];
    public IReadOnlyList<string> CharacterModes { get; init; } = ["specified", "ai_suggested"];
    public IReadOnlyList<string> SettingModes { get; init; } = ["specified", "ai_suggested"];
}

public class AIStoryCreativeInputDto
{
    [Required(ErrorMessage = "Ý tưởng câu chuyện không được để trống.")]
    [MinLength(2, ErrorMessage = "Ý tưởng câu chuyện cần ít nhất 2 ký tự.")]
    public string Topic { get; init; } = string.Empty;

    [StringLength(50, ErrorMessage = "Thể loại tối đa 50 ký tự.")]
    public string? Genre { get; init; }

    [Required, RegularExpression("^(specified|ai_suggested)$")]
    public string CharacterMode { get; init; } = "ai_suggested";

    public IReadOnlyList<string> Characters { get; init; } = [];

    [Required, RegularExpression("^(specified|ai_suggested)$")]
    public string SettingMode { get; init; } = "ai_suggested";

    [StringLength(300, ErrorMessage = "Bối cảnh tối đa 300 ký tự.")]
    public string? Setting { get; init; }

    [Required(ErrorMessage = "Bài học không được để trống.")]
    [StringLength(500, MinimumLength = 2, ErrorMessage = "Bài học từ 2 đến 500 ký tự.")]
    public string Lesson { get; init; } = string.Empty;

    [Required, RegularExpression("^level_[1-5]$")]
    public string VocabularyLevel { get; init; } = string.Empty;

    [StringLength(10)]
    public string? Language { get; init; }

    [Range(0, 10_000)]
    public int TargetLength { get; init; }
}

public sealed class SubmitAIStoryInputRequestDto : AIStoryCreativeInputDto
{
    public string OutputMode { get; init; } = "learning";
    public string GenerationMode { get; init; } = "standard";
    public int? QuizQuestionCount { get; init; }
    [Range(1, int.MaxValue)]
    public int ChildProfileId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CreatorGenerationAudience? CreatorAudience { get; init; }

    [Range(1, int.MaxValue)]
    public int? EventId { get; init; }

    public int? ExistingStoryId { get; init; }

    [Range(1, int.MaxValue)]
    public int? SourceStoryId { get; init; }

    [Required, StringLength(100, MinimumLength = 8)]
    public string IdempotencyKey { get; init; } = string.Empty;
}

/// <summary>Age: tuổi cụ thể 6–10 nằm trong AgeBand; bỏ trống thì truyện học tập tạo tương tác cho mọi tuổi của nhóm.</summary>
public sealed record CreatorGenerationAudience(string AgeBand, int ReadingLevel, int? Age = null);

public sealed class SubmitCreatorAIStoryInputRequestDto : AIStoryCreativeInputDto
{
    [Range(1, int.MaxValue)]
    public int? EventId { get; init; }
    [Required, RegularExpression("^(6-8|9-10)$")]
    public string AgeBand { get; init; } = "6-8";
    [Range(1, 5)] public int ReadingLevel { get; init; } = 2;
    /// <summary>Tuổi cụ thể 6–10, phải nằm trong AgeBand; quyết định bộ tương tác của truyện học tập.</summary>
    [Range(6, 10)] public int? Age { get; init; }
    public string OutputMode { get; init; } = "reading_media_only";
    public string GenerationMode { get; init; } = "standard";
    public int? QuizQuestionCount { get; init; }
    public int? ExistingStoryId { get; init; }
    [Range(1, int.MaxValue)]
    public int? SourceStoryId { get; init; }
    [Required, StringLength(100, MinimumLength = 8)] public string IdempotencyKey { get; init; } = string.Empty;
}

public sealed record CreatorAIStoryInputContextDto(string AgeBand, int ReadingLevel, string DefaultLanguage,
    IReadOnlyList<string> AvailableLanguages, IReadOnlyList<string> AvailableVocabularyLevels, int MaximumLength,
    string RequiredApprovalMode, decimal SafetyScoreThreshold, IReadOnlyList<string> BlockedCategoryCodes,
    IReadOnlyList<string> AvailableOutputModes)
{
    public int RecommendedTargetLength { get; init; }
}

public sealed class RetryAIStoryInputRequestDto : AIStoryCreativeInputDto
{
    [Required, StringLength(100, MinimumLength = 8)]
    public string RetryKey { get; init; } = string.Empty;
}

public sealed record CreatorSavedStoryInputDto(
    string Topic, string Lesson, string? Genre, IReadOnlyList<string> Characters, string? Setting);

/// <summary>Các trường ý tưởng cần để cảnh báo sớm; không bắt buộc trường nào vì người dùng có thể đang nhập dở.</summary>
public sealed class AIStoryInputWarningsRequestDto
{
    [StringLength(5000)]
    public string? Topic { get; init; }
    [RegularExpression("^(specified|ai_suggested)$")]
    public string? CharacterMode { get; init; }
    public IReadOnlyList<string>? Characters { get; init; }
    public string? OutputMode { get; init; }
}

public sealed record AIStoryInputWarningDto(string Code, string Message);

public sealed class AIStoryInputProgressDto
{
    public int StoryId { get; init; }
    public string OutputMode { get; init; } = "learning";
    public int RequestId { get; init; }
    public string InputStatus { get; init; } = string.Empty;
    public string HandoffStatus { get; init; } = "none";
    public int? HandoffJobId { get; init; }
    public int AttemptCount { get; init; }
    public int MaxAttempts { get; init; }
    public string? ReasonCode { get; init; }
    public string? FallbackMessage { get; init; }
    public bool CanRetry { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public DateTime? GuardrailCheckedAt { get; init; }
    public DateTime? HandoffCreatedAt { get; init; }
}
