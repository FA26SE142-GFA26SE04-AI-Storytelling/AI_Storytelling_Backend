using System.Text.Json;
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

public sealed record FindingDraftSet(List<ChangeRequestPartDto> Parts, List<ModerationReviewFinding> Findings, List<string> ViolatedParts);

public sealed class ModerationFindingDto
{
    public int Id { get; init; }
    public int StoryVersionId { get; init; }
    public string PartType { get; init; } = string.Empty;
    public int? PartId { get; init; }
    public int? SceneIndex { get; init; }
    public string? Quote { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingSeverity Severity { get; init; } = FindingSeverity.Minor;
    public IReadOnlyList<string> SafetyReasons { get; init; } = [];
    public JsonElement Snapshot { get; init; }
    public string Note { get; init; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingCreatorResponse? CreatorResponse { get; init; }
    public string? CreatorResponseText { get; init; }
    public DateTime? RespondedAt { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingVerdict? Verdict { get; init; }
    public DateTime? VerdictAt { get; init; }
    public int? PreviousFindingId { get; init; }
}

public sealed class FindingVerdictDto
{
    public int FindingId { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingVerdict Verdict { get; set; }
    /// <summary>Ghi chú mới cho mục bị chuyển sang vòng sau (chỉ dùng khi NotPassed trong request-changes).</summary>
    public string? NoteOverride { get; set; }
}

public sealed class FindingResponseRequest
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingCreatorResponse Response { get; set; }
    public string? Text { get; set; }
}

public sealed class ApproveRequestDto
{
    public List<FindingVerdictDto>? FindingVerdicts { get; set; }
}
