namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Hồ sơ kiểm duyệt ý tưởng đầu vào (Saved Input) của truyện bị gỡ &amp; khóa để quyết định có cho phép Creator dùng lại ý tưởng hay không.
/// </summary>
public class StoryIdeaReuseReview : BaseEntity
{
    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    public int StoryGenerationRequestId { get; set; }
    public virtual StoryGenerationRequest? StoryGenerationRequest { get; set; }

    public string ReviewedInputSnapshotJson { get; set; } = string.Empty;
    public bool NoCopyrightInfringement { get; set; }
    public bool NoBlockedSensitiveContent { get; set; }
    public bool IsAllowed { get; set; }

    public int ReviewerUserId { get; set; }
    public virtual UserAccount? ReviewerUser { get; set; }
    public DateTime ReviewedAt { get; set; }
    public string Reason { get; set; } = string.Empty;
}
