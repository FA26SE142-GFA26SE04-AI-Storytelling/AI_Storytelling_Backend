namespace StoryPlatform.Application.Abstractions.AI;

/// <summary>Nhóm việc của các lần Core gọi thẳng Google khi làm media.</summary>
public static class AiMediaOperations
{
    public const string Image = "image";
    public const string Speech = "speech";
    public const string WordTiming = "wordTiming";
    public const string ImageReview = "imageReview";
    public const string MediaPlanning = "mediaPlanning";
    public const string Storytelling = "storytelling";
}

/// <summary>Số dùng Google báo về cho một lần gọi.</summary>
public sealed record AiMediaUsageEntry(int? StoryId, int? GenerationJobId, string Operation, string Model, int HttpStatus,
    int InputTokens, int TextOutputTokens, int MediaOutputTokens, int BilledSeconds);

/// <summary>
/// Ghi chi phí của một lần gọi Google khi làm media, trong scope riêng để không dính transaction của job đang chạy.
/// Không ném lỗi: ghi thất bại chỉ log cảnh báo.
/// </summary>
public interface IAiMediaUsageRecorder
{
    Task RecordAsync(AiMediaUsageEntry entry, CancellationToken cancellationToken = default);
}
