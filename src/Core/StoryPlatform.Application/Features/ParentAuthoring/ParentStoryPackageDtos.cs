using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed record ParentPackageComponents(bool Vocabulary = false, bool Quiz = false, bool Listening = false,
    bool Images = false, bool Narration = false, bool Conversation = false);
public sealed record ParentPackageRecipient([Range(1, int.MaxValue)] int ChildProfileId, ParentPackageComponents Components);
public sealed record CreateParentPackagesRequest : CreatorVersionCommand
{
    [Required, MinLength(1), MaxLength(100)] public ParentPackageRecipient[] Recipients { get; init; } = [];
}
public record ParentPackageCommand : CreatorCommand
{
    [Required] public string PackageToken { get; init; } = "";
}
public sealed record ParentPackageConfirmRequest : ParentPackageCommand
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AcknowledgeAssessmentWarnings { get; init; }
}
public static class ParentPackageAssessmentStatus
{
    public const string Passed = "Passed";
    public const string Warning = "Warning";
    public const string Blocked = "Blocked";
    public const string Unavailable = "Unavailable";
    public const string NotRun = "NotRun";
}
public sealed record ParentPackageAssessmentWarning(
    string Source,
    string Code,
    string Reason,
    string[] Evidence,
    DateTime OccurredAtUtc);
public sealed record ParentPackageAssessmentAcknowledgement(
    int PackageId,
    int PackageRevision,
    int AcknowledgedByUserId,
    DateTime AcknowledgedAtUtc,
    string SourceFingerprint,
    string ContextFingerprint,
    ParentPackageAssessmentWarning[] Warnings);
public sealed record ParentPackageRetryRequest : ParentPackageCommand
{
    public string[] Components { get; init; } = [];
}
public sealed record ParentPackageReviseRequest : ParentPackageCommand
{
    [Required] public ParentPackageComponents Components { get; init; } = new();
    public string[] Regenerate { get; init; } = [];
}
public sealed record ParentPackageFinalizeRequest : CreatorVersionCommand;
public sealed record ParentPackageBatchGrantRequest : CreatorCommand
{
    [Required, MinLength(1), MaxLength(100)] public ParentPackageGrantItem[] Packages { get; init; } = [];
}
public sealed record ParentPackageGrantItem([Range(1, int.MaxValue)] int PackageId, [Required] string PackageToken);
public sealed record ParentContentFinalizationDto(int StoryId, int StoryVersionId, string ContentHash, bool IsFinalized);
public sealed record ParentPackageCheck(bool Passed, string[] Errors, decimal? SafetyScore = null,
    string? SafetyRuleVersion = null, string[]? Evidence = null, string? ReasonCode = null,
    string[]? Violations = null, StoryPlatform.Contracts.AI.Models.GenerationMetadataDto? Metadata = null)
{
    public bool? BackendPassed { get; init; }
    public string? SafetyStatus { get; init; }
    public string? GrayZoneStatus { get; init; }
    public ParentPackageAssessmentWarning[] Warnings { get; init; } = [];
    public bool RequiresParentAcknowledgement { get; init; }
    public ParentPackageAssessmentAcknowledgement? Acknowledgement { get; init; }
}
public sealed record ParentPackageManifest(int[] VocabularyIds, int[] QuizIds, int[] ListeningIds, int[] SceneIds,
    int[] SegmentIds, int[] MediaAssetIds, int? StorytellingRevision = null)
{
    public static ParentPackageManifest Empty => new([], [], [], [], [], []);

    /// <summary>Hội thoại chỉ bật khi gói đã ghi đúng bản gói hội thoại phụ huynh xác nhận cho phiên bản truyện này.</summary>
    public bool AllowsConversation(int? approvedRevision) => StorytellingRevision is int pinned && pinned == approvedRevision;
}
public sealed record ParentPackageDto(int PackageId, int StoryId, int StoryVersionId, int ChildProfileId, int Revision,
    string PackageToken, string Status, ParentPackageComponents Components, ParentPackageCheck? Check,
    string? LastErrorCode, DateTime? ConfirmedAt)
{
    public IReadOnlyDictionary<string, string> ComponentStatus { get; init; } = new Dictionary<string, string>();
    public int VocabularyCount { get; init; }
    public int QuizCount { get; init; }
    public int ListeningCount { get; init; }
    /// <summary>Dấu mờ, đổi khi danh sách hoặc trạng thái tranh và âm thanh của gói đổi; client chỉ so sánh bằng nhau. Rỗng khi chưa có.</summary>
    public string MediaRevision { get; init; } = "";
}
public sealed record ParentPackagePreviewDto(ParentPackageDto Package, string Title, string Content,
    ParentPackageManifest Manifest, object Vocabulary, object Quiz, object Listening, ParentPackagePreviewMediaDto[] Media)
{
    public ParentPackagePreviewSceneDto[] Scenes { get; init; } = [];
}
public sealed record ParentPackagePreviewSceneDto(int SceneIndex, string Text);
public sealed record ParentPackagePreviewMediaDto(int AssetId, string Type, string Status, int? SceneIndex,
    int? Order, string? Excerpt, string? PreviewUrl,
    int? StoryVocabularyId = null, int? ListeningInteractionId = null, int? ListeningInteractionOptionId = null, string? AudioPartKey = null);
public sealed record ParentPackageWorkState
{
    public string[] Regenerate { get; init; } = [];
    public string[] Completed { get; set; } = [];
    /// <summary>Hoạt động nghe AI viết không đạt nên gói này không có; cùng dạng khóa với Completed.</summary>
    public string[] SkippedListening { get; set; } = [];
    public Dictionary<string, StoryPlatform.Application.Features.ListeningInteractions.Models.ListeningJobState> ListeningStates { get; set; } = new();
}
