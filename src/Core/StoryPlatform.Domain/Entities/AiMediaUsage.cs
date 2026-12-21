namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Số dùng và chi phí của một lần Core gọi thẳng Google khi làm media: tạo ảnh, giọng đọc, nghe lại, kiểm tra ảnh, chuẩn bị.
/// Chỉ phục vụ thống kê chi phí, không tham gia ngân sách token hay luật trừ/trả lượt.
/// </summary>
public class AiMediaUsage : BaseEntity
{
    /// <summary>null khi lời gọi không gắn truyện hoặc truyện đã bị xóa hẳn.</summary>
    public int? StoryId { get; set; }
    public virtual Story? Story { get; set; }

    public int? GenerationJobId { get; set; }
    public virtual StoryGenerationJob? GenerationJob { get; set; }

    /// <summary>Nhóm việc: image, speech, wordTiming, imageReview, mediaPlanning, storytelling.</summary>
    public string Operation { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public int HttpStatus { get; set; }

    public int InputTokens { get; set; }
    /// <summary>Token văn bản đầu ra, gồm cả phần suy nghĩ.</summary>
    public int TextOutputTokens { get; set; }
    /// <summary>Token ảnh hoặc âm thanh đầu ra.</summary>
    public int MediaOutputTokens { get; set; }
    /// <summary>Số giây âm thanh bị tính tiền khi nghe lại.</summary>
    public int BilledSeconds { get; set; }

    /// <summary>Chi phí (VND) theo đơn giá trong <see cref="PlanSettings"/> lúc ghi; null khi thiếu một giá cần dùng.</summary>
    public decimal? CostVnd { get; set; }
}
