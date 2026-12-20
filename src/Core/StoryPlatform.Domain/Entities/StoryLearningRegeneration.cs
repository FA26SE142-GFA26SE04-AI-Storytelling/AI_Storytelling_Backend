using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>Một lần AI sinh lại một phần học liệu của truyện, dùng để đếm theo <see cref="PlanSettings.LearningRegenerationLimit"/>.</summary>
public class StoryLearningRegeneration : BaseEntity
{
    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    /// <summary>Người bấm, chỉ để tra cứu. Giới hạn đếm theo truyện.</summary>
    public int UserId { get; set; }

    /// <summary><c>vocabulary</c>, <c>quiz</c> hoặc <c>listening:&lt;loại&gt;</c>.</summary>
    public string Part { get; set; } = string.Empty;

    /// <summary>Tuổi của bộ tương tác nghe; null với từ vựng và câu hỏi.</summary>
    public int? TargetAge { get; set; }

    public LearningRegenerationStatus Status { get; set; }
}
