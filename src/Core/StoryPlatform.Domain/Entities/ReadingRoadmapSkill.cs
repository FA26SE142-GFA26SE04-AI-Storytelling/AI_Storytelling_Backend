namespace StoryPlatform.Domain.Entities;

public class ReadingRoadmapSkill : BaseEntity
{
    public int ReadingRoadmapId { get; set; }
    public virtual ReadingRoadmap? ReadingRoadmap { get; set; }
    public string SkillCode { get; set; } = string.Empty;
}
