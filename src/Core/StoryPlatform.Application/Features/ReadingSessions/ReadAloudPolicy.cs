namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Luật luyện đọc thành tiếng (Luồng 3 mục 4). Không giới hạn lượt, không thưởng.</summary>
public static class ReadAloudPolicy
{
    /// <summary>Chữ khớp nhưng máy nghe kém tin cậy hơn ngưỡng này thì xếp vào retry.</summary>
    public const double LowConfidence = 0.5;

    public const string UnavailableMessage = "Micro đang bận một chút, bé đọc tiếp truyện nhé.";
    /// <summary>WAV 12 kHz mà web gửi: khoảng 58 giây, vẫn dưới mức 1 phút của lần nhận dạng đồng bộ.</summary>
    public const int MaxAudioBytes = 1_400_000;

    public static readonly IReadOnlySet<string> AudioContentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "audio/webm", "audio/ogg", "audio/wav", "audio/x-wav", "audio/wave", "audio/mpeg", "audio/mp3",
        "audio/mp4", "audio/x-m4a", "audio/flac"
    };

    public const string VoiceOffMessage = "Bố mẹ chưa bật đọc bằng giọng nói cho bé.";
    public const string EmptyAudioMessage = "Bé bấm micro rồi đọc lại nhé.";
    public const string AudioTooLargeMessage = "Đoạn ghi âm dài quá, bé đọc ngắn hơn nhé.";
    public const string UnsupportedAudioMessage = "Định dạng ghi âm chưa được hỗ trợ.";
    public const string SessionEndedMessage = "Phiên đọc này đã kết thúc.";

    /// <summary>Thư mục gốc trong kho lưu trữ cho bản ghi đọc to (chỉ chủ hồ sơ nghe).</summary>
    public const string StorageFolder = "read-aloud";
    /// <summary>Link nghe bản ghi đọc to cho chủ hồ sơ hết hạn sau 15 phút.</summary>
    public static readonly TimeSpan ListenUrlLifetime = TimeSpan.FromMinutes(15);

    public static string Message(int good, int total) =>
        good == 0 ? "Bé đọc to hơn một chút nhé!"
        : good == total ? "Bé đọc hay quá!"
        : "Bé đọc hay quá! Thử đọc lại các chữ màu vàng nhé.";

    public static bool IsSupportedContentType(string? contentType) =>
        !string.IsNullOrWhiteSpace(contentType) && AudioContentTypes.Contains(contentType.Split(';')[0].Trim());
}
