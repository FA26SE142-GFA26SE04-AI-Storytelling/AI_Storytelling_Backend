using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Khoảng thời gian lượt đọc truyện của một phụ huynh được chia tiền. Thống kê đếm lại lượt đọc của cả kỳ đã chốt,
/// nên khoảng chỉ được mở và đóng tại thời điểm hiện tại, không sửa quá khứ.
/// </summary>
public class ParentIncomeWindow : BaseEntity
{
    public int UserId { get; set; }
    public virtual UserAccount? User { get; set; }

    public ParentIncomeWindowKind Kind { get; set; } = ParentIncomeWindowKind.Approved;
    public DateTime StartsAt { get; set; }

    /// <summary>Thời điểm ngừng tính tiền (không gồm chính thời điểm này); null là chưa có hạn.</summary>
    public DateTime? EndsAt { get; set; }

    /// <summary>Lý do Admin tạm dừng; phụ huynh thấy lý do này.</summary>
    public string? EndReason { get; set; }

    /// <summary>Admin đã mở; null khi do migration chuyển tiếp.</summary>
    public int? OpenedByUserId { get; set; }
    public int? ClosedByUserId { get; set; }

    public bool Covers(DateTime at) => StartsAt <= at && (EndsAt == null || at < EndsAt);
}
