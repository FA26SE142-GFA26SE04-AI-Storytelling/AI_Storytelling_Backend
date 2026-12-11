using System.ComponentModel.DataAnnotations;

namespace StoryPlatform.Application.Features.MediaGeneration.Models;

public static class StorytellingFactCategories
{
    public const string Character = "Character";
    public const string Event = "Event";
    public const string Cause = "Cause";
    public const string Effect = "Effect";
    public const string Lesson = "Lesson";

    public static readonly IReadOnlyList<string> All = [Character, Event, Cause, Effect, Lesson];

    private static readonly IReadOnlyDictionary<string, string> Lookup =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Character] = Character,
            ["nhan_vat"] = Character,
            ["nhân vật"] = Character,
            [Event] = Event,
            ["su_kien"] = Event,
            ["sự kiện"] = Event,
            [Cause] = Cause,
            ["nguyen_nhan"] = Cause,
            ["nguyên nhân"] = Cause,
            [Effect] = Effect,
            ["ket_qua"] = Effect,
            ["kết quả"] = Effect,
            [Lesson] = Lesson,
            ["bai_hoc"] = Lesson,
            ["bài học"] = Lesson
        };

    public static bool TryNormalize(string? value, out string normalized)
    {
        if (!string.IsNullOrWhiteSpace(value) && Lookup.TryGetValue(value.Trim(), out var match))
        {
            normalized = match;
            return true;
        }

        normalized = string.Empty;
        return false;
    }
}

public sealed record StorytellingEvidenceSegmentDto(
    int SegmentId,
    int SceneId,
    int SceneIndex,
    int SegmentOrder,
    string Text);

public sealed record StorytellingFactDto(
    string FactId,
    string Category,
    string Title,
    string Statement,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<int> EvidenceSegmentIds,
    bool SourceMatches,
    bool IsApproved,
    int? ApprovedByUserId,
    DateTime? ApprovedAt,
    string Origin);

public sealed record StorytellingPackageItemDto(
    string ItemId,
    int SceneId,
    int SceneIndex,
    string PartKey,
    string Kind,
    string Intent,
    string? CueId,
    string Text,
    double? TriggerRatio,
    int? TimeoutMs,
    string AudioStatus,
    string? AudioUrl,
    string? ErrorCode,
    bool SourceMatches,
    IReadOnlyList<string>? MatchPhrases = null,
    string? Origin = null);

public sealed record StorytellingPackageDto(
    int StoryId,
    int StoryVersionId,
    int PackageRevision,
    bool IsConfirmed,
    int? ConfirmedByUserId,
    DateTime? ConfirmedAt,
    bool CanConfirm,
    IReadOnlyList<StorytellingPackageItemDto> Items,
    IReadOnlyList<StorytellingFactDto>? Facts = null,
    IReadOnlyList<StorytellingEvidenceSegmentDto>? Segments = null,
    bool HasLiveVersion = false);

public sealed record UpdateStorytellingItemRequest(
    [Required, StringLength(300, MinimumLength = 1)] string Text,
    IReadOnlyList<string>? MatchPhrases = null);

public sealed record AddStorytellingQuestionRequest(
    [Range(1, int.MaxValue)] int SceneId,
    [Required, MinLength(1)] IReadOnlyList<string> Phrases,
    [Required, StringLength(300, MinimumLength = 1)] string Answer);

/// <summary>Số lần bé hỏi mà chưa có lời đáp, theo cảnh và loại câu hỏi (WHO, WHERE, WHY…).</summary>
public sealed record StorytellingUnansweredDto(int SceneId, int SceneIndex, string QuestionKind, int Count);

public sealed record UpsertStorytellingFactRequest(
    [Required, StringLength(32, MinimumLength = 1)] string Category,
    [Required, StringLength(100, MinimumLength = 1)] string Title,
    [Required, StringLength(300, MinimumLength = 1)] string Statement,
    IReadOnlyList<string>? Keywords,
    [Required, MinLength(1)] IReadOnlyList<int> EvidenceSegmentIds);

public sealed record ApproveStorytellingFactRequest(bool Approved);

public sealed record ConfirmStorytellingPackageRequest(
    [Range(1, int.MaxValue)] int StoryVersionId,
    [Range(1, int.MaxValue)] int PackageRevision);

public sealed record StorytellingFactState(
    string FactId,
    string Category,
    string Title,
    string Statement,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<int> EvidenceSegmentIds,
    IReadOnlyDictionary<int, string> EvidenceSegmentHashes,
    bool IsApproved,
    int? ApprovedByUserId,
    DateTime? ApprovedAt,
    string Origin = "manual");

public sealed record StorytellingPackageItemState(
    string ItemId,
    int SceneId,
    int SceneIndex,
    int? SegmentId,
    string PartKey,
    string Kind,
    string Intent,
    string? CueId,
    string Text,
    double? TriggerRatio,
    int? TimeoutMs,
    string SourceTextHash,
    string AudioStatus,
    string? AudioStoragePath,
    string? MimeType,
    string? ErrorCode,
    IReadOnlyList<string>? MatchPhrases = null,
    string? Origin = null);

/// <param name="Approved">Bản đã xác nhận mà bé vẫn dùng trong lúc người tạo mở lại gói để bổ sung; null khi không có.</param>
public sealed record StorytellingPackageState(
    int SchemaVersion,
    int StoryId,
    int StoryVersionId,
    int PackageRevision,
    bool IsConfirmed,
    int? ConfirmedByUserId,
    DateTime? ConfirmedAt,
    List<StorytellingPackageItemState> Items,
    List<StorytellingFactState>? Facts = null,
    StorytellingPackageState? Approved = null);
