namespace StoryPlatform.Domain.Enums;

/// <summary>Trạng thái một lộ trình mẫu bé đã được đăng ký học. Lưu dạng chuỗi. Completed và Cancelled là trạng thái kết thúc.</summary>
public enum ChildRoadmapEnrollmentStatus
{
    NotStarted = 1,
    InProgress = 2,
    Completed = 3,
    Cancelled = 4
}
