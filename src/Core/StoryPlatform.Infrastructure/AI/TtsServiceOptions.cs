namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Options for Text-to-Speech service (Single TTS Mode: Gemini Expressive TTS).
/// Supports gemini-3.8-flash-tts and gemini-3.8-flash-lite-tts via Vertex AI multimodal audio generation.
/// </summary>
public sealed class TtsServiceOptions
{
    public string Fingerprint(string provider) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
        { provider, Model, VoiceName, LanguageCode, AudioEncoding, SpeakingRate, Pitch, VolumeGainDb, EnableWordTimings }))));
    public const string SectionName = "AI:TTS";

    public string Provider { get; set; } = "GeminiTTS";
    public string Model { get; set; } = "gemini-3.8-flash-tts";
    public string? StorytellingReplyModel { get; set; }
    public string VoiceName { get; set; } = "Kore";

    /// <summary>Giọng Google Cloud không tạo sinh đọc câu ngắn (số trang, tên truyện) khi AI tạo sinh trực tiếp bị tắt.</summary>
    public string StorytellingPlainVoiceName { get; set; } = "vi-VN-Neural2-A";

    /// <summary>Giọng đọc lời đáp cho bé: dùng WAV (LINEAR16) vì các câu đọc cùng lúc chỉ ghép được khi là WAV.</summary>
    internal TtsServiceOptions ForReply(string voiceName)
    {
        var copy = (TtsServiceOptions)MemberwiseClone();
        copy.VoiceName = voiceName;
        copy.AudioEncoding = "LINEAR16";
        copy.EnableWordTimings = false;
        return copy;
    }

    internal TtsServiceOptions WithModel(string model)
    {
        var copy = (TtsServiceOptions)MemberwiseClone();
        copy.Model = model;
        return copy;
    }
    public string LanguageCode { get; set; } = "vi-VN";
    public string AudioEncoding { get; set; } = "MP3";
    public double SpeakingRate { get; set; } = 1.0;
    public double Pitch { get; set; } = 0.0;
    public double VolumeGainDb { get; set; } = 0.0;
    public bool EnableWordTimings { get; set; } = false;
    /// <summary>Gemini TTS không có mốc từng chữ: bật thì nghe lại audio bằng STT để lấy mốc (mặc định tắt).</summary>
    public bool AlignWordTimingsWithStt { get; set; } = false;
    /// <summary>Tỷ lệ chữ nguồn phải khớp chữ nghe được thì mới dùng mốc.</summary>
    public double MinAlignmentCoverage { get; set; } = 0.8;
    /// <summary>STT đồng bộ giới hạn ~1 phút: audio lớn hơn ngưỡng này (WAV 24 kHz 16-bit mono ≈ 58 giây) thì bỏ qua căn mốc.</summary>
    public int MaxAlignedAudioBytes { get; set; } = 2_800_000;
    /// <summary>Audio lớn hơn <see cref="MaxAlignedAudioBytes"/> được cắt thành các lát (tại chỗ im lặng) để nghe STT từng lát; lớn hơn ngưỡng này (≈ 10 phút) thì bỏ qua căn mốc.</summary>
    public int MaxChunkedAudioBytes { get; set; } = 28_800_000;
    /// <summary>Độ dài mục tiêu của mỗi lát (giây); phải nhỏ hơn giới hạn ~1 phút của STT đồng bộ.</summary>
    public double AlignChunkSeconds { get; set; } = 40;
    /// <summary>Số lát nghe STT cùng lúc, để không chạm giới hạn tần suất.</summary>
    public int AlignMaxParallelism { get; set; } = 3;
    /// <summary>Lời kể nghe lại không đủ độ phủ (giọng đọc sót chữ) thì tạo lại một lần; văn bản ngắn hơn số chữ này thì không,
    /// vì STT chỉ cần nghe sai một chữ là đã không đạt.</summary>
    public int RegenerateMinWords { get; set; } = 20;
    /// <summary>Chỉ tạo lại khi lần đầu xong trong số giây này, và lần hai cũng bị giới hạn bằng đúng số đó, để hai lần nằm gọn trong
    /// ngân sách 120 giây của một lần đọc. 0 = tắt tạo lại.</summary>
    public int RegenerateBudgetSeconds { get; set; } = 50;
    public int MaxTextLength { get; set; } = 5000;
    public int TimeoutSeconds { get; set; } = 120;
    public int TransportRetryCount { get; set; } = 3;
    public int TransportRetryBaseDelayMs { get; set; } = 500;
    public string? CredentialsFilePath { get; set; }
}
