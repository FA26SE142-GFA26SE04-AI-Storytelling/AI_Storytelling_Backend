using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.Contracts.AI.Requests;

public sealed record GenerateOutlineRequest
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool StrongSafetyGuidance { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousTitle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StoryOutlineDto? PreviousOutline { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public string Source { get; init; } = "ai";
    public IReadOnlyList<string> Interests { get; init; } = [];
    public string? ComprehensionGoal { get; init; }
    public StoryParametersDto StoryParameters { get; init; } = new();
    public GenerationConstraintsDto Constraints { get; init; } = new();
}

public sealed record GenerateStoryRequest
{
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public string Source { get; init; } = "ai";
    public string ApprovedOutlineReference { get; init; } = string.Empty;
    public string? ComprehensionGoal { get; init; }
    public StoryOutlineDto Outline { get; init; } = new(string.Empty, string.Empty, string.Empty);
    public StoryParametersDto StoryParameters { get; init; } = new();
    public GenerationConstraintsDto Constraints { get; init; } = new();
}

public sealed record RefineStoryRequest
{
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public StoryPackageDto Story { get; init; } = new();
    public string Language { get; init; } = "vi";
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public IReadOnlyList<string> Reasons { get; init; } = [];
    public GenerationConstraintsDto Constraints { get; init; } = new();
}

public sealed record EvaluateStoryRequest
{
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public StoryPackageDto Story { get; init; } = new();
    public GenerationConstraintsDto Constraints { get; init; } = new();
}

public sealed record GenerateStoryContentRequest
{
    public int? ExecutionBudgetSeconds { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public string ApprovedOutlineReference { get; init; } = string.Empty;
    public string? ComprehensionGoal { get; init; }
    public StoryOutlineDto Outline { get; init; } = new(string.Empty, string.Empty, string.Empty);
    public StoryParametersDto StoryParameters { get; init; } = new();
    public GenerationConstraintsDto Constraints { get; init; } = new();
}

public sealed record RefineStoryContentRequest
{
    public int? ExecutionBudgetSeconds { get; init; }
    public ContentRefinementFeedback? Feedback { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public StoryContentDto Story { get; init; } = new();
    public StoryOutlineDto Outline { get; init; } = new(string.Empty, string.Empty, string.Empty);
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public int TargetLength { get; init; }
    public GenerationConstraintsDto Constraints { get; init; } = new();
    public IReadOnlyList<string> Reasons { get; init; } = [];
}

public sealed record GenerateVocabularyRequest
{
    public LearningBatchSpec? Batch { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public StoryContentDto Story { get; init; } = new();
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
}

public sealed record GenerateQuizRequest
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ReadingLevel { get; init; }
    public LearningBatchSpec? Batch { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public StoryContentDto Story { get; init; } = new();
    public IReadOnlyList<GeneratedVocabularyItemDto> Vocabulary { get; init; } = [];
    public string AgeBand { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public string? ComprehensionGoal { get; init; }
}

public sealed record GenerateListeningInteractionRequest
{
    public int? TargetAge { get; init; }
    public string? CheckpointKind { get; init; }
    public IReadOnlyList<string> AllowedLetters { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ReadingLevel { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public string InteractionType { get; init; } = string.Empty;
    public int Count { get; init; }
    public string AgeBand { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public ListeningStoryInfoDto Story { get; init; } = new();
    public IReadOnlyList<ListeningBlockDto> Blocks { get; init; } = [];
    public string LastBlockId { get; init; } = string.Empty;
    public IReadOnlyList<string> OccupiedBlockIds { get; init; } = [];
    public IReadOnlyList<string> VocabularyTerms { get; init; } = [];
    public IReadOnlyList<string> DialogueBlockIds { get; init; } = [];
    /// <summary>AllowedBlockIds[i] = blocks item i may be placed after (empty for event ordering).</summary>
    public IReadOnlyList<IReadOnlyList<string>> AllowedBlockIds { get; init; } = [];
    /// <summary>SentenceBuilder only: verbatim sentences the item must choose from; empty for other types.</summary>
    public IReadOnlyList<ListeningSentenceDto> AllowedSentences { get; init; } = [];
    public IReadOnlyList<ListeningPreviousErrorDto> PreviousErrors { get; init; } = [];
}

public sealed record EvaluateContentSafetyRequest
{
    public int? ExecutionBudgetSeconds { get; init; }
    public AiGenerationSnapshot? Snapshot { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public StoryContentDto Story { get; init; } = new();
    public string AgeBand { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public IReadOnlyList<string> BlockedTopics { get; init; } = [];
    public IReadOnlyList<string> RestrictedTopics { get; init; } = [];
}
