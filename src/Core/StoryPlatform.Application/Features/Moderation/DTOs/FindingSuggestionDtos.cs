using System.Text.Json;
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

/// <summary>Một lượt gợi ý. <c>Suggested</c> luôn null khi <c>Status = SafetyRejected</c> (không bao giờ lộ nội dung bị chặn).</summary>
public sealed class FindingSuggestionDto
{
    public int Id { get; init; }
    public int FindingId { get; init; }
    public string PartType { get; init; } = string.Empty;
    public int? PartId { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingSuggestionStatus Status { get; init; }
    public JsonElement Original { get; init; }
    public JsonElement? Suggested { get; init; }
    public string? Explanation { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? AppliedAt { get; init; }
}

public sealed class FindingSuggestionListDto
{
    public IReadOnlyList<FindingSuggestionDto> Items { get; init; } = [];
    public int AttemptsUsed { get; init; }
    public int AttemptsMax { get; init; }
    /// <summary>Chỉ phần tương tác nghe: loại và vai trò từng lựa chọn. Null với mọi phần khác.</summary>
    public FindingInteractionDto? Interaction { get; init; }
}

public sealed class FindingInteractionDto
{
    /// <summary>TrueFalse, FollowAction, Checkpoint…</summary>
    public string Type { get; init; } = string.Empty;
    public IReadOnlyList<FindingInteractionOptionDto> Options { get; init; } = [];
}

/// <summary><c>SortOrder</c> khớp <c>options[].sortOrder</c> trong <c>original</c> / <c>suggested</c>.</summary>
public sealed class FindingInteractionOptionDto
{
    public int SortOrder { get; init; }
    public bool IsMatch { get; init; }
    /// <summary>None, Item, Target, Result, Clue, Node, Card, Fact.</summary>
    public string Role { get; init; } = "None";
}

/// <summary>Body tùy chọn khi nhờ AI gợi ý: Creator nói rõ muốn sửa thế nào, vì ghi chú của Moderator có thể quá ngắn để AI hiểu.</summary>
public sealed class CreateFindingSuggestionRequest
{
    public const int MaxNoteLength = 1000;
    [System.ComponentModel.DataAnnotations.StringLength(MaxNoteLength)]
    public string? CreatorNote { get; set; }
}

/// <summary>Body tùy chọn của Apply: Creator chỉnh tay phần AI gợi ý (cùng hình dạng với <c>suggested</c>).</summary>
public sealed class ApplyFindingSuggestionRequest
{
    public JsonElement? EditedJson { get; set; }
}
