namespace StoryPlatform.Infrastructure.AI;

/// <summary>Cấu hình bước AI đoán ý câu hỏi của bé (Gemini qua Vertex AI). Chỉ gửi khi đủ mọi điều kiện.</summary>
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

    /// <summary>
    /// Cho phép gọi AI tạo sinh ngay lúc trẻ đang dùng: đoán ý, soạn và kiểm câu trả lời, giọng đọc tạo tại chỗ, chirp_3.
    /// Google Cloud Service Specific Terms (mục Generative AI Services, Age Restrictions) cấm dùng trong ứng dụng hướng tới
    /// người dưới 18 tuổi. Chỉ đặt true trên máy phát triển do người lớn thử, hoặc khi đã có xác nhận bằng văn bản của
    /// nhà cung cấp. Đồng ý của phụ huynh không thay thế điều kiện này.
    /// </summary>
    public bool LiveGenerativeAiEnabled { get; set; }

    /// <summary>Tuỳ chọn: thinkingLevel cho model hỗ trợ (ví dụ "minimal"); null thì không gửi.</summary>
    public string? ThinkingLevel { get; set; }

    /// <summary>Tuỳ chọn: thinkingBudget cho model hỗ trợ (ví dụ 0 để tắt suy nghĩ trên Gemini 2.5); ưu tiên hơn ThinkingLevel nếu có giá trị.</summary>
    public int? ThinkingBudget { get; set; }

    /// <summary>Ngân sách thời gian (ms) cho một lượt hỏi đáp căn cứ dữ kiện (Gemini + kiểm tra + TTS).</summary>
    public int GroundedTurnTimeoutMs { get; set; } = 14000;

    /// <summary>Các cổng Vertex dùng thay khi cổng chính chậm hoặc báo quá tải, theo thứ tự; để trống thì chỉ dùng cổng chính.</summary>
    public string[] FallbackLocations { get; set; } = [];
}
