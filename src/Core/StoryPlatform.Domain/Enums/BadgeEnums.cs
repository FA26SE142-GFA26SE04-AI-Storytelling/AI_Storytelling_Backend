namespace StoryPlatform.Domain.Enums;

/// <summary>Điều kiện trao huy hiệu; mỗi loại khớp một điểm trao trong ChildRewardService.</summary>
public enum BadgeCriteriaType
{
    StoriesCompleted = 1,
    StreakDays = 2,
    QuizPerfectRun = 3,
    WordsCollected = 4,
    RoadmapFinished = 5
}

/// <summary>Moderator soạn (Draft) và gửi duyệt; chỉ Admin đưa sang Active hoặc Retired.</summary>
public enum BadgeDefinitionStatus
{
    Draft = 1,
    PendingApproval = 2,
    Active = 3,
    Retired = 4
}
