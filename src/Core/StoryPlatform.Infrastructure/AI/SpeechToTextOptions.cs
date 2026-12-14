namespace StoryPlatform.Infrastructure.AI;

/// <summary>Google Cloud Speech-to-Text V2 cho luyện đọc (Luồng 3 mục 4).</summary>
public sealed class SpeechToTextOptions
{
    public const string SectionName = "AI:STT";

    /// <summary>Để trống thì dùng AI:Vertex:ProjectId.</summary>
    public string ProjectId { get; set; } = string.Empty;
    public string Location { get; set; } = "global";
    public string Model { get; set; } = "long";
    public string LanguageCode { get; set; } = "vi-VN";
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Model nghe tên gọi "Tale ơi". Model "long" không nhận gợi ý từ cho vi-VN nên nghe sai tên; chirp_3 nhận được
    /// nhưng chỉ có ở vùng "us" và "eu" (thử 10/12/2026).
    /// </summary>
    public string WakeModel { get; set; } = "chirp_3";
    public string WakeLocation { get; set; } = "us";
    public int WakeTimeoutSeconds { get; set; } = 8;
}
