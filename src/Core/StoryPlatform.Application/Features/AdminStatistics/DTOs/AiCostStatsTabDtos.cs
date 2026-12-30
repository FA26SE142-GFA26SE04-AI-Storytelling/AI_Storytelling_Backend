using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class AiCostStatsQuery : AdminStatisticsQueryDto
{
    /// <summary>
    /// Lọc theo phạm vi truyện; rỗng là cả Parent và Creator. Doanh thu dùng cho <c>costToRevenueRate</c> không lọc theo
    /// phạm vi vì doanh thu không gắn với truyện.
    /// </summary>
    public List<StoryScope> Scopes { get; set; } = [];
}

/// <summary>
/// Tab "Chi phí AI": token và chi phí của các lần Core gọi AI cho truyện, cùng số liệu để chỉnh ngân sách token mỗi lượt.
/// Series có các khoá <c>tokens</c>, <c>failedTokens</c>, <c>costVnd</c>.
/// </summary>
public class AiCostStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatBreakdownRowDto> ByOperationTokens { get; set; } = [];
    public List<StatBreakdownRowDto> ByOperationCost { get; set; } = [];
    public List<StatBreakdownRowDto> ByOutcome { get; set; } = [];
    public List<StatBreakdownRowDto> ByScope { get; set; } = [];
    /// <summary>Số lượt đã chốt trong kỳ theo phần trăm ngân sách đã dùng: lt10, 10to30, 30to50, 50to100, exhausted.</summary>
    public List<StatBreakdownRowDto> BudgetUsage { get; set; } = [];
    /// <summary>Số bước dàn ý/nội dung lỗi trong kỳ theo nguồn lỗi; luôn đủ 3 dòng system, user, unknown.</summary>
    public List<StatBreakdownRowDto> FailuresBySource { get; set; } = [];
    /// <summary>
    /// Chi phí trọn vẹn (văn bản, ảnh, giọng đọc) trung bình của các truyện hoàn thành trong kỳ có đủ số liệu. Khoá: costedStories,
    /// fullCostPerStoryVnd, textCostPerStoryVnd, imageCostPerStoryVnd, speechCostPerStoryVnd, otherMediaCostPerStoryVnd,
    /// maxCostPerStoryVnd, uncostedMediaCalls (số lần gọi làm media trong kỳ chưa có giá).
    /// </summary>
    public Dictionary<string, StatMetricDto> StoryCost { get; set; } = [];
    /// <summary>Doanh thu đã thanh toán trong kỳ, là mẫu số của costToRevenueRate. Bằng 0 thì tỉ lệ đó không có ý nghĩa.</summary>
    public decimal RevenueVnd { get; set; }
    public AiCostBudgetSettingsDto CurrentBudget { get; set; } = new();
}

/// <summary>Cấu hình hiện tại, để so với số liệu thực tế trên cùng màn hình.</summary>
public class AiCostBudgetSettingsDto
{
    public int TokenBudgetPerCredit { get; set; }
    public decimal InputPricePerMillionVnd { get; set; }
    public decimal OutputPricePerMillionVnd { get; set; }
    public decimal ImageOutputPricePerMillionVnd { get; set; }
    public decimal SpeechOutputPricePerMillionVnd { get; set; }
    public decimal SpeechToTextPricePerMinuteVnd { get; set; }
}
