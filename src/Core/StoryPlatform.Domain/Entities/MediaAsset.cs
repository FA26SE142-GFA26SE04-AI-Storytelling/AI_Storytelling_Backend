using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Generated binary asset (image or audio) attached to a StoryVersion.
///
/// Phase 5 extensions:
///   - StorySegmentId is set for TTS audio (1 asset per StorySegment).
///   - StoryVocabularyId is set for VocabularyAudio (1 pronunciation clip per StoryVocabulary).
///   - ValidationStatus separates "binary produced" (MediaStatus.Generated) from
///     "passed alignment + safety checks" (ValidationStatus.Passed → MediaStatus.Ready).
///   - Provider/Model/ProviderRequestId/ProviderAssetId trace provenance for audit + retry.
///   - AttemptCount tracks BUSINESS-level regeneration (excludes transport retries).
/// </summary>
public class MediaAsset : BaseEntity
{
    public MediaAssetSource Source { get; set; } = MediaAssetSource.AiGenerated;
    public int? ParentStoryPackageId { get; set; }

    public bool IsCurrent { get; set; } = true;
    public int? ReplacesMediaAssetId { get; set; }
    public int? RequestedPackageRevision { get; set; }
    public DateTime? ReplacementResolvedAt { get; set; }
    /// <summary>Mục lỗi kiểm duyệt đã yêu cầu tạo lại ảnh này (ảnh ứng viên); null với ảnh sinh lại thường.</summary>
    public int? ModerationFindingId { get; set; }
    /// <summary>Ghi chú của kiểm duyệt viên được đưa vào prompt khi sinh ảnh này.</summary>
    public string? RegenerationFeedback { get; set; }
    public int StoryVersionId { get; set; }
    public virtual StoryVersion? StoryVersion { get; set; }

    public int? StorySceneId { get; set; }
    public virtual StoryScene? StoryScene { get; set; }

    public int? IllustrationBeatId { get; set; }
    public virtual IllustrationBeat? IllustrationBeat { get; set; }

    public int? StorySegmentId { get; set; }
    public virtual StorySegment? StorySegment { get; set; }

    public int? StoryVocabularyId { get; set; }
    public virtual StoryVocabulary? StoryVocabulary { get; set; }

    public int? ListeningInteractionId { get; set; }
    public virtual ListeningInteraction? ListeningInteraction { get; set; }

    public int? ListeningInteractionOptionId { get; set; }
    public virtual ListeningInteractionOption? ListeningInteractionOption { get; set; }

    /// <summary>QuizAudio: giọng đọc của một câu đố sau truyện.</summary>
    public int? QuizItemId { get; set; }
    public virtual QuizItem? QuizItem { get; set; }

    /// <summary>
    /// ListeningAudio: prompt, wait, match, noMatch, hint (mức tương tác) hoặc text, feedback (mức option).
    /// QuizAudio: question, choice:{n}, correct, notMatched.
    /// </summary>
    public string? AudioPartKey { get; set; }

    public MediaType Type { get; set; }
    public MediaStatus Status { get; set; } = MediaStatus.Queued;
    public ValidationStatus ValidationStatus { get; set; } = ValidationStatus.Pending;

    public int? SceneIndex { get; set; }
    public string? Url { get; set; }
    /// <summary>Bản WebP nhẹ của <see cref="Url"/>, dùng cho ảnh bìa và tranh trong màn đọc; null khi chưa có.</summary>
    public string? PreviewUrl { get; set; }
    public string? WordTimings { get; set; }
    /// <summary>Audio hiện tại đã nghe lại mà không căn được chữ: không gọi Google nghe lại nữa. Audio mới thì tính lại.</summary>
    public bool WordTimingUnavailable { get; set; }
    public string? MimeType { get; set; }
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public string? ProviderRequestId { get; set; }
    public string? ProviderAssetId { get; set; }
    public string? ValidationResultJson { get; set; }
    public int? ReferenceImageAssetId { get; set; }
    public int AttemptCount { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? LastValidationReason { get; set; }
}
