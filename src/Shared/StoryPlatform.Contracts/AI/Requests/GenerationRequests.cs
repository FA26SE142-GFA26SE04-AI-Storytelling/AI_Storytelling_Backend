using System.Text.Json;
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
    /// <summary>Điều người dùng muốn đổi khi bấm Viết lại; có thì sửa từ dàn ý trước thay vì viết một truyện khác.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RevisionInstruction { get; init; }
    /// <summary>Giữ nguyên <see cref="PreviousTitle"/> khi viết lại; tình tiết mới phải hợp với tên đó.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepTitle { get; init; }
    /// <summary>Các dàn ý AI đã viết trước <see cref="PreviousOutline"/>, để bản mới không quay lại tình tiết cũ.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StoryOutlineDto>? EarlierOutlines { get; init; }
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

/// <summary>Viết lại đúng một phần dàn ý theo lời dặn của người dùng; chỉ trả đề xuất, không lưu.</summary>
public sealed record EditOutlineSectionRequest
{
    public string RequestId { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public string Title { get; init; } = string.Empty;
    public string? Lesson { get; init; }
    /// <summary>Cả ba phần đang hiện trên màn hình, kể cả chữ người dùng chưa lưu.</summary>
    public StoryOutlineDto Outline { get; init; } = new(string.Empty, string.Empty, string.Empty);
    /// <summary>opening, development hoặc ending.</summary>
    public string Section { get; init; } = string.Empty;
    public string Instruction { get; init; } = string.Empty;
    public IReadOnlyList<string> Characters { get; init; } = [];
    public string? Setting { get; init; }
    /// <summary>Chủ đề không được có trong truyện của bé.</summary>
    public IReadOnlyList<string> AvoidTopics { get; init; } = [];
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
    /// <summary>Ô người dùng nhập (nhân vật, bối cảnh…) của truyện; null với truyện không có ô nhập (truyện có sẵn).</summary>
    public StoryParametersDto? StoryParameters { get; init; }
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
    /// <summary>SentenceBuilder: verbatim sentences; InferenceQuestion: verbatim passages. The item must choose from them; empty for other types.</summary>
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

/// <summary>
/// Gợi ý nội dung cho các ô còn trống trên form tạo truyện. Chỉ đọc Ý tưởng, Bài học, Thể loại;
/// không bao giờ chép nhân vật hoặc bối cảnh từ Ý tưởng.
/// </summary>
public sealed record SuggestStoryElementsRequest
{
    public string RequestId { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
    public string Topic { get; init; } = string.Empty;
    public string Lesson { get; init; } = string.Empty;
    public string? Genre { get; init; }
    /// <summary>"characters", "setting" hoặc cả hai.</summary>
    public IReadOnlyList<string> Fields { get; init; } = [];
    /// <summary>Nhân vật người dùng đã có; gợi ý chỉ bổ sung cho đủ số tối thiểu và không trùng tên.</summary>
    public IReadOnlyList<string> ExistingCharacters { get; init; } = [];
    public int MinimumCharacters { get; init; } = 2;
    public int MaximumCharacters { get; init; } = 4;
    public IReadOnlyList<string> BlockedTopics { get; init; } = [];
}

/// <summary>Ngữ cảnh quanh phần cần viết lại; tất cả là văn bản thuần, có thể rỗng.</summary>
public sealed record RewriteFragmentContext
{
    public string Title { get; init; } = string.Empty;
    public string Outline { get; init; } = string.Empty;
    public string Before { get; init; } = string.Empty;
    public string After { get; init; } = string.Empty;
    /// <summary>Chỉ phần metadata: nội dung truyện, để mô tả và bài học viết đúng với truyện.</summary>
    public string Story { get; init; } = string.Empty;
}

/// <summary>Vai trò của một lựa chọn trong tương tác nghe. AI cần biết để không đổi đáp án; bản viết lại không trả các giá trị này.</summary>
public sealed record RewriteFragmentOption(int SortOrder, bool IsMatch, string Role);

/// <summary>Viết lại đúng một phần (một đoạn chữ, một từ vựng, một câu đố…) theo ghi chú của Moderator.</summary>
public sealed record RewriteFragmentRequest
{
    public string RequestId { get; init; } = string.Empty;
    public AiGenerationSnapshot? Snapshot { get; init; }
    public int? ExecutionBudgetSeconds { get; init; }
    /// <summary>scene_text | vocabulary | quiz | listening | metadata.</summary>
    public string PartType { get; init; } = string.Empty;
    /// <summary>Phần gốc dạng JSON theo loại phần; AI trả <c>replacement</c> cùng hình dạng.</summary>
    public JsonElement Original { get; init; }
    /// <summary>Câu trích Moderator đánh dấu (chỉ để AI hiểu trọng tâm; <c>Original</c> đã là đoạn cần viết lại).</summary>
    public string? Quote { get; init; }
    /// <summary>Ghi chú của Moderator: điều cần sửa.</summary>
    public string Instruction { get; init; } = string.Empty;
    /// <summary>Creator muốn sửa thế nào (tùy chọn); làm rõ ghi chú của Moderator, không thay được nó.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CreatorNote { get; init; }
    /// <summary>Minor | Safety.</summary>
    public string Severity { get; init; } = "Minor";
    public IReadOnlyList<string> SafetyReasons { get; init; } = [];
    /// <summary>Từ vựng của truyện đang nằm trong phần gốc; bản viết lại phải giữ nguyên, nếu không Core sẽ từ chối.</summary>
    public IReadOnlyList<string> KeepTerms { get; init; } = [];
    /// <summary>Chỉ phần listening: loại tương tác (TrueFalse, FollowAction…).</summary>
    public string? InteractionType { get; init; }
    /// <summary>Chỉ phần listening: lựa chọn nào đúng và vai trò của nó.</summary>
    public IReadOnlyList<RewriteFragmentOption> InteractionOptions { get; init; } = [];
    /// <summary>Từ chê trách bị cấm trong lời nói với trẻ; Core từ chối bản viết lại có các từ này.</summary>
    public IReadOnlyList<string> AvoidWords { get; init; } = [];
    /// <summary>Lý do Core từ chối bản viết lại ngay trước đó; null ở lần đầu.</summary>
    public string? PreviousRejection { get; init; }
    public RewriteFragmentContext Context { get; init; } = new();
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
}
