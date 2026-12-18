namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Token của một lần Core gọi AI API, kể cả lần lỗi. Tổng các dòng gắn với một lượt đang giữ
/// là phần đã dùng của ngân sách token của lượt đó (<see cref="CreditUsage.TokenBudget"/>).
/// </summary>
public class StoryAiTokenUsage : BaseEntity
{
    /// <summary>
    /// Truyện của lời gọi. null khi lời gọi không gắn truyện (Gợi ý, hỗ trợ viết, mở rộng dàn ý...) hoặc truyện đã bị xóa hẳn;
    /// dòng đó vẫn tính vào chi phí nhưng không thuộc lượt nào.
    /// </summary>
    public int? StoryId { get; set; }
    public virtual Story? Story { get; set; }

    public int? GenerationJobId { get; set; }
    public virtual StoryGenerationJob? GenerationJob { get; set; }

    /// <summary>Lượt đang giữ của truyện lúc ghi; null nếu truyện không giữ lượt nào (lượt đã trừ hoặc chưa giữ).</summary>
    public int? CreditUsageId { get; set; }
    public virtual CreditUsage? CreditUsage { get; set; }

    /// <summary>Path của AI API, ví dụ <c>api/ai/outline</c>.</summary>
    public string Endpoint { get; set; } = string.Empty;

    public int HttpStatus { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }

    /// <summary>
    /// Chi phí (VND) của lần gọi, tính theo đơn giá trong <see cref="PlanSettings"/> lúc ghi. null khi chưa có giá.
    /// </summary>
    public decimal? CostVnd { get; set; }

    /// <summary>Token của job lỗi không do người dùng: không tính vào ngân sách của lượt, vẫn tính vào thống kê chi phí.</summary>
    public bool ExcludedFromBudget { get; set; }
}
