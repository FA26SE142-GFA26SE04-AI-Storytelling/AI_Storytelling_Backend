namespace StoryPlatform.Application.Features.TokenQuota.DTOs;

/// <summary>
/// Ngân sách token của lượt đang giữ của một truyện AI. <see cref="HasBudget"/> = false khi truyện không giữ lượt nào có
/// ngân sách (lượt cũ, đã trừ hoặc chưa giữ); khi đó các trường còn lại là 0 / false.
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
    /// <summary>Bỏ hoặc từ chối dàn ý ngay bây giờ thì có được trả lượt không.</summary>
    public bool RefundOnAbandon { get; set; }
}

/// <summary>Kết quả chốt lượt của một truyện: số lượt đã trả và số lượt đã trừ.</summary>
public sealed record StoryCreditSettlement(int Refunded, int Consumed);
