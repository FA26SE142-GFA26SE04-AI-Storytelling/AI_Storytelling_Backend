using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Một lần bé được đăng ký học một bộ truyện mẫu (chép bộ vào lộ trình của bé). Các truyện chép từ bộ mang
/// <see cref="ChildRoadmapItem.EnrollmentId"/> của đăng ký này. Bộ mẫu đã công khai không sửa tại chỗ (sửa tạo bản nhân bản
/// có Id mới) nên <see cref="ReadingRoadmapId"/> là phiên bản bé đã đăng ký.
/// </summary>
public class ChildRoadmapEnrollment : BaseEntity
{
    public int ChildProfileId { get; set; }
    public virtual ChildProfile? ChildProfile { get; set; }

    public int ReadingRoadmapId { get; set; }
    public virtual ReadingRoadmap? ReadingRoadmap { get; set; }

    public ChildRoadmapEnrollmentStatus Status { get; set; } = ChildRoadmapEnrollmentStatus.NotStarted;

    public int EnrolledByUserId { get; set; }
    public virtual UserAccount? EnrolledByUser { get; set; }

    public DateTime EnrolledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    /// <summary>Null khi hệ thống tự hủy (không còn truyện nào đọc được và chưa đọc xong truyện nào).</summary>
    public int? CancelledByUserId { get; set; }
    public virtual UserAccount? CancelledByUser { get; set; }
}
