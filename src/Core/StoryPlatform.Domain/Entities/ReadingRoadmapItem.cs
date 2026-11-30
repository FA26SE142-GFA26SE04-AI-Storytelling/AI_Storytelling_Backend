using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

public class ReadingRoadmapItem : BaseEntity
{
    public int ReadingRoadmapId { get; set; }
    public virtual ReadingRoadmap? ReadingRoadmap { get; set; }

    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    public int Position { get; set; }

    /// <summary>null = dùng ReadingRoadmap.DefaultDaysPerStory.</summary>
    public int? Days { get; set; }
    /// <summary>Giai đoạn sư phạm Làm quen / Rèn luyện / Vận dụng (khác "chặng" trên bản đồ của bé).</summary>
    public RoadmapPhase? Phase { get; set; }
    /// <summary>Tương tác trọng tâm của truyện trong lộ trình; phải thuộc kỹ năng của bộ.</summary>
    public ListeningInteractionType? FocusInteractionType { get; set; }
}
