namespace StoryPlatform.Domain.Entities;

public sealed class ParentOutlineExpansion : BaseEntity
{
    public int StoryId { get; set; }
    public int OwnerUserId { get; set; }
    public string CreateOperationId { get; set; } = "";
    public string CreateRequestHash { get; set; } = "";
    public string SectionKey { get; set; } = "";
    public string OutlineJson { get; set; } = "";
    public string OutlineHash { get; set; } = "";
    public int? SourceVersionId { get; set; }
    public string SourceRevisionToken { get; set; } = "";
    public string SnapshotHash { get; set; } = "";
    public int AudienceRevision { get; set; }
    public string Language { get; set; } = "";
    public string AgeBand { get; set; } = "";
    public string Purpose { get; set; } = "free";
    public string ContextJson { get; set; } = "";
    public string Status { get; set; } = "Open";
    public string? ActiveOperationId { get; set; }
    public string? LastOperationId { get; set; }
    public int DraftCount { get; set; }
    public DateTime? LastDraftAt { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public int TaskRevision { get; set; } = 1;
    public string? ResultJson { get; set; }
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public string? PromptVersion { get; set; }
    public string? ErrorCode { get; set; }
    public string? CreateResponseJson { get; set; }
}
