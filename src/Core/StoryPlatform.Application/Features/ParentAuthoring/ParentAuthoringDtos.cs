using System.ComponentModel.DataAnnotations;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed record CreateParentDraftRequest : CreatorCommand
{
    [Range(1, int.MaxValue)] public int? ChildProfileId { get; init; }
    [StringLength(200)] public string Title { get; init; } = "Truyện của gia đình";
    public string AgeBand { get; init; } = "6-8";
    public string? Language { get; init; }
    public string? Purpose { get; init; }
    public string ExperienceMode { get; init; } = "reading";
}
public sealed record ParentDraftDto(CreatorDraftDto Story, int? ChildProfileId, string Purpose,
    bool IsReadOnly = false, string? ReadOnlyReason = null,
    bool CanUseAiAssistance = false, string? AiUnavailableReason = null,
    IReadOnlyList<string>? BlockedCategoryCodes = null);
public sealed record ParentSetupRequest : CreatorVersionCommand
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AgeBand { get; init; }
    public string? Purpose { get; init; }
    public string? Language { get; init; }
    public string? ExperienceMode { get; init; }
    /// <summary>Tên thể loại (tên hiển thị của danh mục nội dung); null giữ nguyên, chuỗi rỗng bỏ thể loại.</summary>
    [StringLength(50)] public string? Genre { get; init; }
}
public sealed record ParentCheckRequest : CreatorVersionCommand;
public sealed record ParentChecklist(bool IntendedMeaning, bool SuitableForChild, bool PrivacyChecked, bool EndingChecked);
public sealed record ParentContentConfirmRequest : CreatorVersionCommand
{
    public int CheckId { get; init; }
    public ParentChecklist? Checklist { get; init; }
    /// <summary>Bắt buộc true khi lần kiểm tra có cảnh báo (<see cref="ParentCheckDto.RequiresParentAcknowledgement"/>).</summary>
    public bool AcknowledgeAssessmentWarnings { get; init; }
}
public sealed record ParentPrepareRequest : CreatorVersionCommand
{
    public int ContentConfirmationId { get; init; }
    // UTF-16 exclusive ends. Null uses the shared deterministic paragraph splitter.
    public int[]? SegmentEnds { get; init; }
}
public sealed record ParentMediaGenerateRequest : CreatorVersionCommand
{
    [Range(1, int.MaxValue)] public int ContentConfirmationId { get; init; }
    public string? NarrationMode { get; init; }
}
public sealed record ParentMediaGenerationDto(int StoryId, int StoryVersionId, int JobId, int PackageRevision,
    string ProgressUrl, string PackageUrl);
public sealed record ParentFamilyConfirmRequest : CreatorVersionCommand
{
    public int PreparationId { get; init; }
}
public sealed record ParentFamilyRevokeRequest : CreatorVersionCommand
{
    public int ConfirmationId { get; init; }
}
public sealed record ParentCheckDto(int CheckId, int StoryVersionId, string ContextFingerprint,
    bool CanPrepare, string[] Errors, string[] Warnings, string Coverage)
{
    /// <summary>Kết quả AI kiểm tra nội dung nhạy cảm (<see cref="ParentPackageAssessmentStatus"/>); null khi hệ thống không cấu hình AI này.</summary>
    public string? GrayZoneStatus { get; init; }
    public ParentPackageAssessmentWarning[] AssessmentWarnings { get; init; } = [];
    public bool RequiresParentAcknowledgement { get; init; }
}
public sealed record ParentContentConfirmationDto(int ConfirmationId, int StoryVersionId, int CheckId, ParentChecklist Checklist)
{
    public bool AssessmentWarningsAcknowledged { get; init; }
}
public sealed record ParentSegmentDto(int Order, int StartOffset, int EndOffset, string Text);
public sealed record ParentPreparationDto(int PreparationId, int StoryId, int StoryVersionId, int ChildProfileId, int AudienceRevision,
    string ContextFingerprint, string Title, string Language, string ExperienceMode,
    ParentSegmentDto[] Segments, bool IsReady, string[] MissingRequirements)
{
    public int? ParentStoryPackageId { get; init; }
    public int? MediaPackageRevision { get; init; }
    public StoryPlatform.Application.Features.MediaGeneration.Models.StoryMediaPackage? Media { get; init; }
}
public sealed record ParentFamilyConfirmationDto(int ConfirmationId, int StoryId, int StoryVersionId,
    int ChildProfileId, int PreparationId, DateTime ConfirmedAt)
{ public int? ParentStoryPackageId { get; init; } public string? Title { get; init; } }
public sealed record ParentOperationDto(int Id, string Kind, int? StoryVersionId, bool SourceIsCurrent,
    DateTime? RevokedAt, System.Text.Json.JsonElement Result);
