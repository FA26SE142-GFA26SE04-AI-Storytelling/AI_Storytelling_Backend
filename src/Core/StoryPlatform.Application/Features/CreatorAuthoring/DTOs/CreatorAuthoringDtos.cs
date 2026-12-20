using System.ComponentModel.DataAnnotations;

namespace StoryPlatform.Application.Features.CreatorAuthoring.DTOs;

public abstract record CreatorCommand
{
    [Required, StringLength(100, MinimumLength = 1)]
    public string OperationId { get; init; } = string.Empty;
}

public sealed record CreateCreatorDraftRequest : CreatorCommand
{
    [StringLength(200)] public string Title { get; init; } = string.Empty;
    [StringLength(1000)] public string Description { get; init; } = string.Empty;
    [Required, StringLength(10)] public string Language { get; init; } = "vi";
    [Required, StringLength(20)] public string AgeBand { get; init; } = "6-8";
    [Range(6, 10)] public int? Age { get; init; }
    [Range(1, 5)] public int? ReadingLevel { get; init; }
    public string? OutputMode { get; init; }
    [StringLength(50)] public string Genre { get; init; } = string.Empty;
    [Required] public string ExperienceMode { get; init; } = "reading";
    [Range(1, int.MaxValue)] public int? SourceStoryId { get; init; }
}

/// <summary>Đặt tuổi cụ thể (6–10) của truyện, chỉ trong nhóm tuổi truyện đã được duyệt.</summary>
public sealed record UpdateCreatorTargetAgeRequest
{
    [Range(6, 10)] public int Age { get; init; }
}

public abstract record CreatorVersionCommand : CreatorCommand
{
    [Required] public string RevisionToken { get; init; } = string.Empty;
    public int? BaseVersionId { get; init; }
}

public sealed record SaveCreatorContentRequest : CreatorVersionCommand
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceReference[]? AssistanceReferences { get; init; }
    [StringLength(200)] public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    [StringLength(2000)] public string SourceDeclaration { get; init; } = string.Empty;
    [StringLength(2000)] public string RightsDeclaration { get; init; } = string.Empty;
}

public sealed record PreviewCreatorImportRequest : CreatorCommand
{
    [Required] public string RevisionToken { get; init; } = string.Empty;
    [Required] public string Content { get; init; } = string.Empty;
}

public sealed record ConfirmCreatorImportRequest : CreatorVersionCommand
{
    [Required] public string PreviewToken { get; init; } = string.Empty;
    [Required] public string Content { get; init; } = string.Empty;
    [StringLength(200)] public string Title { get; init; } = string.Empty;
    [Required, StringLength(2000)] public string SourceDeclaration { get; init; } = string.Empty;
    [Required, StringLength(2000)] public string RightsDeclaration { get; init; } = string.Empty;
}

public sealed record RestoreCreatorVersionRequest : CreatorVersionCommand
{
    [Range(1, int.MaxValue)] public int SourceVersionId { get; init; }
}

public sealed record CreatorDraftDto(int StoryId, int AuthorUserId, string Title, string Description,
    string Language, string AgeBand, string Genre, string ExperienceMode, int AudienceRevision,
    string RevisionToken, int? SelectedVersionId, int LastVersionNo, DateTime CreatedAt, DateTime? UpdatedAt,
    string Source = "Manual", string Status = "Draft", string? CoverImageUrl = null,
    bool IsPublished = false, string? ReviewStatus = null)
{
    public int? Age { get; init; }
    public int? ReadingLevel { get; init; }
    public string OutputMode { get; init; } = "reading_media_only";
    public int? OpenItemId { get; init; }
    public string? OpenItemType { get; init; }
    public string? OpenItemStatus { get; init; }
    public string ModerationOutcome { get; init; } = "None";
    public int? TargetVersionId { get; init; }
    public bool IsLocked { get; init; }
    public bool IsArchived { get; init; }
    public List<string> ViolatedParts { get; init; } = new();
    public bool HasSavedInput { get; init; }
    public bool CanReuseIdea { get; init; }
    public bool CanMoveToTrash { get; init; }
    /// <summary>Số bé đang có quyền đọc truyện này qua gói đã giao (truyện phụ huynh tự soạn); 0 khi chưa giao hoặc đã thu hồi hết.</summary>
    public int DeliveredChildCount { get; init; }
    public DateTime? TrashedAt { get; init; }
    public DateTime? RestoreDeadlineAt { get; init; }

    public bool Equals(CreatorDraftDto? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return StoryId == other.StoryId
            && AuthorUserId == other.AuthorUserId
            && Title == other.Title
            && Description == other.Description
            && Language == other.Language
            && AgeBand == other.AgeBand
            && Genre == other.Genre
            && ExperienceMode == other.ExperienceMode
            && AudienceRevision == other.AudienceRevision
            && RevisionToken == other.RevisionToken
            && SelectedVersionId == other.SelectedVersionId
            && LastVersionNo == other.LastVersionNo
            && CreatedAt == other.CreatedAt
            && UpdatedAt == other.UpdatedAt
            && Source == other.Source
            && Status == other.Status
            && CoverImageUrl == other.CoverImageUrl
            && IsPublished == other.IsPublished
            && ReviewStatus == other.ReviewStatus
            && Age == other.Age
            && ReadingLevel == other.ReadingLevel
            && OutputMode == other.OutputMode
            && OpenItemId == other.OpenItemId
            && OpenItemType == other.OpenItemType
            && OpenItemStatus == other.OpenItemStatus
            && ModerationOutcome == other.ModerationOutcome
            && TargetVersionId == other.TargetVersionId
            && IsLocked == other.IsLocked
            && IsArchived == other.IsArchived
            && ViolatedParts.SequenceEqual(other.ViolatedParts)
            && HasSavedInput == other.HasSavedInput
            && CanReuseIdea == other.CanReuseIdea
            && CanMoveToTrash == other.CanMoveToTrash
            && TrashedAt == other.TrashedAt
            && RestoreDeadlineAt == other.RestoreDeadlineAt;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(StoryId);
        hash.Add(AuthorUserId);
        hash.Add(Title);
        hash.Add(RevisionToken);
        hash.Add(SelectedVersionId);
        hash.Add(LastVersionNo);
        hash.Add(Status);
        hash.Add(IsPublished);
        hash.Add(ModerationOutcome);
        hash.Add(IsLocked);
        hash.Add(ViolatedParts.Count);
        return hash.ToHashCode();
    }
}

public sealed record CreatorVersionDto(int VersionId, int StoryId, int VersionNo, int? BaseVersionId,
    int? RestoredFromVersionId, int EditorUserId, string Title, string Content, string Origin,
    string SourceDeclaration, string RightsDeclaration, string? ImportFileName, string? ImportSourceHash,
    int AudienceRevision, DateTime CreatedAt,
    StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceProvenance? Assistance = null);

public sealed record CreatorContentSavedDto(CreatorDraftDto Story, CreatorVersionDto Version);
public sealed record ManualListeningTypeDto(string Type, bool Done);
public sealed record ManualListeningStatusDto(int StoryId, int VersionId, int Age,
    IReadOnlyList<ManualListeningTypeDto> Types, bool Complete, string? ShortfallReason = null)
{
    /// <summary>Truyện đủ đoạn để tạo bộ nghe; thiếu vài loại mà truyện không làm được thì vẫn tạo được các loại còn lại.</summary>
    public bool CanGenerate { get; init; }
}
public sealed record CreatorImportPreviewDto(string PreviewToken, int StoryId, string Content,
    string InputMethod, string? FileName, string SourceHash, DateTime ExpiresAt);
