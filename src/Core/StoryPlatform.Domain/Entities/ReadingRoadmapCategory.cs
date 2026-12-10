namespace StoryPlatform.Domain.Entities;

/// <summary>Chủ đề gắn với bộ truyện mẫu; một bộ có thể có nhiều chủ đề.</summary>
public class ReadingRoadmapCategory : BaseEntity
{
    public int ReadingRoadmapId { get; set; }
    public virtual ReadingRoadmap? ReadingRoadmap { get; set; }
    public int ContentCategoryId { get; set; }
    public virtual ContentCategory? ContentCategory { get; set; }
}
