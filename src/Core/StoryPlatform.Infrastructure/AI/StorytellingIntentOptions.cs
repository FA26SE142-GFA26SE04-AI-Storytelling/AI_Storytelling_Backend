namespace StoryPlatform.Infrastructure.AI;

/// <summary>Cấu hình bước AI đoán ý câu hỏi của bé (Gemini qua Vertex AI). Chỉ gửi khi đủ cả ba điều kiện.</summary>
public sealed class StorytellingIntentOptions
{
    public const string SectionName = "AI:StorytellingIntent";

    /// <summary>Tên model Gemini trên Vertex AI; để trống thì không gọi.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// Chỉ đặt true sau khi project Google Cloud đã tắt caching và được miễn ghi log chống lạm dụng
    /// (hoặc có hợp đồng loại trừ), và không bật request-response logging.
    /// </summary>
    public bool ZeroDataRetentionConfirmed { get; set; }

    /// <summary>Tuỳ chọn: thinkingLevel cho model hỗ trợ (ví dụ "minimal"); null thì không gửi.</summary>
    public string? ThinkingLevel { get; set; }

    /// <summary>Tuỳ chọn: thinkingBudget cho model hỗ trợ (ví dụ 0 để tắt suy nghĩ trên Gemini 2.5); ưu tiên hơn ThinkingLevel nếu có giá trị.</summary>
    public int? ThinkingBudget { get; set; }

    /// <summary>Ngân sách thời gian (ms) cho một lượt hỏi đáp căn cứ dữ kiện (Gemini + kiểm tra + TTS).</summary>
    public int GroundedTurnTimeoutMs { get; set; } = 14000;
}
