using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Models;

public sealed record ListeningPlanItem(ListeningInteractionType Type, int Count)
{
    /// <summary>Zones[i] = các đoạn mục thứ i được phép neo vào. EventOrdering và ReadAloud không có vùng (luôn sau đoạn cuối).</summary>
    public IReadOnlyList<IReadOnlyList<string>> Zones { get; init; } = [];
    public CheckpointKind? Kind { get; init; }
}

/// <summary>Kế hoạch do backend tính: có loại nào, mỗi loại bao nhiêu. Thứ tự Items = thứ tự gọi AI.</summary>
public sealed record ListeningInteractionPlan(int Slots, IReadOnlyList<ListeningPlanItem> Items, IReadOnlyList<string> DialogueBlockIds)
{
    public static readonly ListeningInteractionPlan Empty = new(0, [], []);
    public int TargetAge { get; init; }
    public string? ShortfallReason { get; init; }

    /// <summary>
    /// Loại không tạo mới vì truyện thiếu nhân vật, nhưng truyện cũ có thể đã lưu. Không ghi ra JSON để dấu vân tay của job đang chạy không đổi.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ListeningPlanItem> Optional { get; init; } = [];

    public ListeningPlanItem? Find(ListeningInteractionType type) =>
        Items.FirstOrDefault(x => x.Type == type) ?? Optional.FirstOrDefault(x => x.Type == type);

    /// <summary>Các loại bắt buộc cộng với loại không bắt buộc mà truyện đã lưu.</summary>
    public IReadOnlyList<ListeningPlanItem> ItemsWithSaved(IEnumerable<ListeningInteractionType> saved) =>
        [.. Items, .. Optional.Where(x => saved.Contains(x.Type))];
}

/// <summary>Lỗi kiểm tra; cũng là một phần tử của previousErrors gửi lại cho AI.</summary>
public sealed record ListeningValidationError(string Code, int? ItemIndex = null, string? Field = null);

public sealed record ListeningOptionDraft
{
    public string Text { get; init; } = string.Empty;
    public string? Feedback { get; init; }
    public string? Counterpoint { get; init; }
    public bool IsMatch { get; init; }
    public int? CorrectOrder { get; init; }
    /// <summary>EventOrdering: đoạn chứa sự kiện.</summary>
    public string? BlockId { get; init; }
    public string? SourceQuote { get; init; }
    public int? SourceStart { get; init; }
    public int? SourceEnd { get; init; }
    public string? ImageDescription { get; init; }
    public ListeningOptionRole Role { get; init; }
    /// <summary>AlternateReading: người nói lượt này.</summary>
    public string? Speaker { get; init; }
    /// <summary>ThoughtBubble: cảm xúc của bong bóng.</summary>
    public string? Emotion { get; init; }
}

/// <summary>
/// Hình dạng chung của một tương tác trước khi lưu: kết quả AI, dữ liệu đọc từ DB và bản người duyệt sửa
/// đều đổi về đây để dùng chung ListeningInteractionRules. Offset null = chưa được mapper tính.
/// </summary>
public sealed record ListeningInteractionDraft
{
    public int? TargetAge { get; init; }
    public ListeningInteractionType Type { get; init; }
    public string AnchorBlockId { get; init; } = string.Empty;
    public int? AnchorOffset { get; init; }
    public CheckpointKind? Kind { get; init; }
    public string? Prompt { get; init; }
    public string? SourceQuote { get; init; }
    public string? TargetLabel { get; init; }
    public string? AcceptedOrdersJson { get; init; }
    public string? RelationsJson { get; init; }
    public string? LayoutJson { get; init; }
    public int? SourceStart { get; init; }
    public int? SourceEnd { get; init; }
    /// <summary>ReadAloud: block containing the passage, used to resolve its offsets.</summary>
    public string? SourceBlockId { get; init; }
    public string? CharacterName { get; init; }
    public int? BlankIndex { get; init; }
    public string? HiddenWord { get; init; }
    public string? Hint { get; init; }
    public string? RevealBlockId { get; init; }
    public int? RevealOffset { get; init; }
    public string? Explanation { get; init; }
    public string? MatchFeedback { get; init; }
    public string? NoMatchFeedback { get; init; }
    public string? WaitFeedback { get; init; }
    public IReadOnlyList<ListeningOptionDraft> Options { get; init; } = [];
}

public sealed record ListeningRuleContext
{
    public ListeningInteractionType Type { get; init; }
    public int Count { get; init; }
    public AgeBand AgeBand { get; init; }
    public int TargetAge { get; init; }
    public string Content { get; init; } = string.Empty;
    public IReadOnlyList<StoryTextBlock> Blocks { get; init; } = [];
    /// <summary>Neo của các loại khác đã lưu trên cùng version.</summary>
    public IReadOnlyCollection<int> OccupiedAnchorOffsets { get; init; } = [];
    public IReadOnlyCollection<string> DialogueBlockIds { get; init; } = [];
    /// <summary>Vùng của từng mục theo kế hoạch (ListeningPlanItem.Zones); rỗng = không kiểm tra vùng.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Zones { get; init; } = [];
    /// <summary>Văn bản để kiểm tra NOT_GROUNDED, thường là Content + Lesson.</summary>
    public string GroundingSource { get; init; } = string.Empty;
    /// <summary>Guardrail an toàn của Phase 4 (IsArtifactSafe), truyền từ service gọi.</summary>
    public Func<string, bool> IsSafe { get; init; } = _ => true;
    public IReadOnlyCollection<string> GradingWords { get; init; } = ListeningInteractionRules.DefaultGradingWords;
}

/// <summary>Ngữ cảnh, các đoạn và kế hoạch tương tác của một version.</summary>
public sealed record ListeningScope(
    StoryVersion Version, AIStoryInputContextSnapshot Context, IReadOnlyList<StoryTextBlock> Blocks, ListeningInteractionPlan Plan)
{ public int? ParentStoryPackageId { get; init; }
  public int TargetAge { get; init; } }

public sealed record ListeningGenerationResult(IReadOnlyList<ListeningInteractionDraft> Drafts, GenerationMetadataDto Metadata);

public sealed record ListeningSavedItem(
    ListeningInteraction Interaction, IReadOnlyList<ListeningInteractionOption> Options, ListeningInteractionDraft Draft, bool IsStale);

public sealed record ListeningIssue(string Code, ListeningInteractionType? Type = null, int? ItemIndex = null, string? Field = null);

public sealed record ListeningInspection(IReadOnlyList<ListeningSavedItem> Items, IReadOnlyList<ListeningIssue> Issues)
{
    public bool Valid => Issues.Count == 0;
}
