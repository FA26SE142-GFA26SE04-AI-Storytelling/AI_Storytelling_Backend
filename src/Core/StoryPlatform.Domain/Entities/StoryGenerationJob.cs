using System;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

public class StoryGenerationJob : BaseEntity
{
    public int? ParentStoryPackageId { get; set; }

    public int? ParentJobId { get; set; }
    public int? MediaContextId { get; set; }
    public int? MediaPackageRevision { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    public int? PromptCatalogVersionId { get; set; }
    public virtual PromptCatalogVersion? PromptCatalogVersion { get; set; }

    public int? GenerationRequestId { get; set; }
    public virtual StoryGenerationRequest? GenerationRequest { get; set; }

    public int? StoryVersionId { get; set; }
    public virtual StoryVersion? StoryVersion { get; set; }

    public int? BaseStoryVersionId { get; set; }
    public virtual StoryVersion? BaseStoryVersion { get; set; }

    public int? RequestedByUserId { get; set; }
    public virtual UserAccount? RequestedByUser { get; set; }
    public string? OperationKey { get; set; }

    public GenerationJobOperation Operation { get; set; } = GenerationJobOperation.GenerateOutline;
    /// <summary>Chỉ có giá trị khi Operation = GenerateListeningInteraction.</summary>
    public ListeningInteractionType? ListeningInteractionType { get; set; }
    public JobStage Stage { get; set; } = JobStage.InputValidated;
    public GenerationJobStatus Status { get; set; } = GenerationJobStatus.Pending;
    public int AttemptNo { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public string ConcurrencyToken { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime? LeaseExpiresAt { get; set; }
    public GuardrailResult? GuardrailResult { get; set; }
    public string? FallbackMessage { get; set; }
    public string? ErrorCode { get; set; }
    /// <summary>Lỗi do ai, chỉ có ở job dàn ý/nội dung thất bại; null (job cũ) thì coi như lỗi hệ thống.</summary>
    public GenerationFailureSource? FailureSource { get; set; }
    /// <summary>Mã loại vi phạm khi nội dung bị chặn, cách nhau bằng dấu phẩy. Không lưu nội dung bị chặn.</summary>
    public string? FailureCategories { get; set; }
    public string? GenerationMetadataJson { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}
