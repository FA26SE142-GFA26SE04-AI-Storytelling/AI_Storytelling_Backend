namespace StoryPlatform.Application.Features.TokenQuota.DTOs;

/// <summary>
/// Ngân sách token của lượt mà một truyện AI đang dùng (đang giữ, hoặc đã trừ vì bỏ dở nhưng còn làm tiếp được).
/// <see cref="HasBudget"/> = false khi truyện không có lượt như vậy; khi đó chỉ <see cref="RetryAvailableAt"/> có thể có giá trị.
/// Truyện tự viết của nhà sáng tạo: <see cref="HasBudget"/> = true khi đang giữ lượt; lượt đó không giới hạn token nên các số token đều là 0.
/// </summary>
public class StoryAiBudgetDto
{
    public bool HasBudget { get; set; }
    public int BudgetTokens { get; set; }
    public long UsedTokens { get; set; }
    /// <summary>Phần trăm đã dùng, số nguyên, tối đa 100.</summary>
    public int UsedPercent { get; set; }
    /// <summary>Đã dùng hết ngân sách: thử lại bị chặn, cần dùng thêm 1 lượt.</summary>
    public bool Exhausted { get; set; }
    /// <summary>Đã hết ngân sách mà tài khoản cũng không còn lượt nào để dùng thêm cho truyện này: phải mua thêm lượt.</summary>
    public bool OutOfCredits { get; set; }
    /// <summary>Bỏ hoặc từ chối dàn ý ngay bây giờ thì có được trả lượt còn dùng được không.</summary>
    public bool RefundOnAbandon { get; set; }
    /// <summary>Hạn dùng (UTC) của lượt sau khi trả; null khi không hết hạn hoặc không được trả.</summary>
    public DateTime? RefundUsableUntil { get; set; }
    /// <summary>Hệ thống AI lỗi liên tiếp, hoặc học liệu đã thử lại quá nhiều lần, nên tạm khoá thử lại tới thời điểm này (UTC); null khi không bị khoá.</summary>
    public DateTime? RetryAvailableAt { get; set; }
}

/// <summary>Kết quả chốt lượt của một truyện: số lượt đã trả và số lượt đã trừ.</summary>
public sealed record StoryCreditSettlement(int Refunded, int Consumed);
