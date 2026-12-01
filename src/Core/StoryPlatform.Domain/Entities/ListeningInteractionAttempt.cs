namespace StoryPlatform.Domain.Entities;

/// <summary>Một lần trẻ thử một tương tác trong một phiên đọc ("đã thử"). Bỏ qua thì không có dòng nào.</summary>
public class ListeningInteractionAttempt : BaseEntity
{
    public int ReadingSessionId { get; set; }
    public virtual ReadingSession? ReadingSession { get; set; }

    public int ChildProfileId { get; set; }
    public virtual ChildProfile? ChildProfile { get; set; }

    public int ListeningInteractionId { get; set; }
    public virtual ListeningInteraction? ListeningInteraction { get; set; }

    public int? SelectedOptionId { get; set; }
    public virtual ListeningInteractionOption? SelectedOption { get; set; }

    public string? AnswerText { get; set; }
    public string? OrderedOptionIdsJson { get; set; }
    public bool? IsMatch { get; set; }
    /// <summary>CharacterLetter sound/trace steps: tried or skipped, without grades.</summary>
    public string? StepResultsJson { get; set; }
    public DateTime AttemptedAt { get; set; }
    /// <summary>Bé đã nghe lại cảnh và làm lại: lượt này thuộc vòng cũ, không còn quyết định tương tác đã xong hay chưa (vẫn giữ làm lịch sử).</summary>
    public bool IsSuperseded { get; set; }
    /// <summary>Lượt làm ở vòng làm lại sau khi nghe lại: không tính vào điểm kỹ năng và phản hồi cho phụ huynh.</summary>
    public bool IsRedo { get; set; }
}
