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
}

/// <summary>Body tùy chọn của Apply: Creator chỉnh tay phần AI gợi ý (cùng hình dạng với <c>suggested</c>).</summary>
public sealed class ApplyFindingSuggestionRequest
{
    public JsonElement? EditedJson { get; set; }
}
