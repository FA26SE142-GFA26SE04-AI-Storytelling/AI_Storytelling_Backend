namespace StoryPlatform.Domain.Enums;

/// <summary>
/// Cách một lượt tạo truyện AI (<see cref="CreditUsageReason.StoryRequest"/>) được chốt. Dùng cho thống kê chi phí AI;
/// null với lượt chưa chốt, lượt chốt trước khi có cột này và lượt của lý do khác.
/// </summary>
public enum CreditSettlement
{
    /// <summary>AI sinh xong nội dung đạt kiểm tra: lượt bị trừ.</summary>
    Completed = 1,
    /// <summary>Hết ngân sách token, người dùng dùng thêm 1 lượt: lượt cũ bị trừ.</summary>
    ToppedUp = 2,
    /// <summary>Bỏ dở (từ chối dàn ý, xoá nháp, dàn ý bị chặn, dọn lượt treo) khi đã dùng từ ngưỡng token trở lên: lượt bị trừ.</summary>
    AbandonedCharged = 3,
    /// <summary>Lượt được trả lại.</summary>
    Refunded = 4
}
