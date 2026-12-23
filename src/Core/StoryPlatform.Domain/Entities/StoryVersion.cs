using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

public class StoryVersion : BaseEntity
{
    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    public int VersionNo { get; set; }
    public VersionEditType EditType { get; set; } = VersionEditType.Initial;

    public int? EditorUserId { get; set; }
    public virtual UserAccount? EditorUser { get; set; }

    public const int TitleMaxLength = 200;
    public string Title { get; set; } = string.Empty;
    public string? OutlineOpening { get; set; }
    public string? OutlineDevelopment { get; set; }
    public string? OutlineEnding { get; set; }
    public string? Content { get; set; }
    public string? Lesson { get; set; }

    /// <summary>Độ dài tối đa của lời nhắn: bé nghe hết trong khoảng nửa phút.</summary>
    public const int LessonMessageMaxLength = 600;

    /// <summary>
    /// Lời nhắn bé nghe sau khi đọc xong, do người duyệt cùng truyện. null: truyện không có phần này (truyện cũ, tự viết);
    /// chuỗi rỗng: truyện AI phải có nhưng còn thiếu nên chưa duyệt được.
    /// </summary>
    public string? LessonMessage { get; set; }
    public decimal? ReadabilityFkgl { get; set; }
    public decimal? ReadabilityFre { get; set; }
    public decimal? SafetyScore { get; set; }
    public bool IsCurrent { get; set; } = false;

    public int? BaseVersionId { get; set; }
    public int? RestoredFromVersionId { get; set; }
    public int AudienceRevision { get; set; } = 1;

    public StoryVersionAuthoringMetadata AuthoringMetadata { get; set; } = new();
    public StoryVersionModerationState Moderation { get; set; } = new();
    public StoryVersionMediaState MediaState { get; set; } = new();
    public virtual ICollection<StoryAuthoringOperation> AuthoringOperations { get; set; } = new List<StoryAuthoringOperation>();

    public int? OutlineApprovedByUserId { get; set; }
    public virtual UserAccount? OutlineApprovedByUser { get; set; }
    public DateTime? OutlineApprovedAt { get; set; }

}
