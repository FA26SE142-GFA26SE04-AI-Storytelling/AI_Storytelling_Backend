using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Thực thể Câu chuyện dành cho trẻ em (AI generated hoặc Manual sáng tác).
/// </summary>
public class Story : BaseEntity
{
    public const int DescriptionMaxLength = 1000;
    /// <summary>Mô tả do AI viết dài hơn mức này thì bị cắt; người dùng vẫn sửa được tới <see cref="DescriptionMaxLength"/>.</summary>
    public const int GeneratedDescriptionMaxLength = 500;

    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Content { get; set; }
    public string? CoverImageUrl { get; set; }
    public string? Genre { get; set; }
    public string? MoralLesson { get; set; }
    public string AgeBand { get; set; } = "6-8"; // e.g., 6-8, 9-10
    public int? ListeningTargetAge { get; set; }
    /// <summary>Tuổi cụ thể (6–10) truyện được viết cho; null thì chỉ so theo <see cref="AgeBand"/> (truyện tạo trước khi có trường này).</summary>
    public int? TargetAge { get; set; }
    public int? ReadingLevel { get; set; }
    public string? VocabularyLevel { get; set; }
    public string Language { get; set; } = "vi";
    public StorySource Source { get; set; } = StorySource.Ai;
    public StoryScope Scope { get; set; } = StoryScope.Parent;
    /// <summary>Sorted recipient IDs for an AI story written to a shared family audience.</summary>
    public string? FamilyAudienceChildIdsJson { get; set; }
    public StoryOutputMode OutputMode { get; set; } = StoryOutputMode.Learning;
    public StoryStatus Status { get; set; } = StoryStatus.Draft;
    public bool IsPublished { get; set; } = false;
    public DateTime? ChildVisibleAt { get; set; }
    public ArchivedReason? ArchivedReason { get; set; }

    /// <summary>Từng vào vùng xám: luôn duyệt thủ công ở mọi phiên bản sau (BR-L5B-02), không bao giờ bỏ.</summary>
    public bool EverGrayZone { get; set; } = false;
    public DateTime? PublishedAt { get; set; }
    public DateTime? UnpublishedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }

    public StoryModerationOutcome ModerationOutcome { get; set; } = StoryModerationOutcome.None;
    public string? ViolatedPartsJson { get; set; }
    public int? ModerationTargetVersionId { get; set; }
    public virtual StoryVersion? ModerationTargetVersion { get; set; }

    public bool IdeaReuseAllowed { get; set; } = false;
    public int? LatestIdeaReuseReviewId { get; set; }
    public virtual StoryIdeaReuseReview? LatestIdeaReuseReview { get; set; }
    public int? SourceStoryId { get; set; }
    public virtual Story? SourceStory { get; set; }

    public DateTime? TrashedAt { get; set; }
    public DateTime? RestoreDeadlineAt { get; set; }
    public StoryTrashKind? TrashKind { get; set; }
    public DateTime? TrashPurgeStartedAt { get; set; }
    public DateTime? WorkspaceRemovedAt { get; set; }

    public string AuthoringRevisionToken { get; set; } = Guid.NewGuid().ToString("N");
    public int AudienceRevision { get; set; } = 1;
    public string ExperienceMode { get; set; } = "reading";
    public int AuthoringLastVersionNo { get; set; }
    public string? CreateOperationId { get; set; }
    public string? CreateRequestHash { get; set; }
    public string? CreateResponseJson { get; set; }
    public string? WritingPurpose { get; set; }
    public AiActivityMode AiActivityMode { get; set; } = AiActivityMode.None;
    public DateTime? AiActivityStartedAt { get; set; }

    // Khóa ngoại tác giả / người khởi tạo
    public int AuthorUserId { get; set; }
    public virtual UserAccount? Author { get; set; }

    // Khóa ngoại tới ChildProfile sở hữu câu chuyện (theo DBML: stories.child_profile_id)
    public int? ChildProfileId { get; set; }
    public virtual ChildProfile? ChildProfile { get; set; }
}
