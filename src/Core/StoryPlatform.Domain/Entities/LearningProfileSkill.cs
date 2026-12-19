namespace StoryPlatform.Domain.Entities;

/// <summary>Kỹ năng mục tiêu đọc hiểu phụ huynh chọn cho bé; mã lấy từ danh mục kỹ năng của lộ trình mẫu.</summary>
public class LearningProfileSkill : BaseEntity
{
    public int LearningProfileId { get; set; }
    public virtual LearningProfile? LearningProfile { get; set; }

    public string SkillCode { get; set; } = string.Empty;
}
