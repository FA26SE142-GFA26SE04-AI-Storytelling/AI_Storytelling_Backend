namespace StoryPlatform.Application.Features.MediaGeneration;

public sealed class MediaGenerationOptions
{
    public const string SectionName = "AI:MediaGeneration";

    public int JobLeaseMinutes { get; set; } = 5;
    public int AssetMaxAttempts { get; set; } = 3;
    public bool WorkerEnabled { get; set; }
    public int IdleDelaySeconds { get; set; } = 2;
    /// <summary>Khi rảnh, thời gian nghỉ của worker media tăng dần tới mức này; lưu job mới thì worker được đánh thức ngay.</summary>
    public int MaxIdleDelaySeconds { get; set; } = 30;
    /// <summary>Các hàm tạo bù đã hết việc thì chỉ kiểm lại sau chừng này giây.</summary>
    public int BackfillIntervalSeconds { get; set; } = 120;
    public int TransientFailureDelaySeconds { get; set; } = 2;
    public int PermanentFailureDelaySeconds { get; set; } = 300;

    public string ImageProvider { get; set; } = "VertexAI";
    public string TtsProvider { get; set; } = "GeminiTTS";
    public string AlignmentEvaluator { get; set; } = "VertexAI";
    public string SafetyEvaluator { get; set; } = "VertexAI";
    public string LogLevel { get; set; } = "Summary";
    public MediaBranchOptions Images { get; set; } = new()
    {
        Concurrency = 3,
        RateLimit = new() { RequestsPerMinute = 12, BurstSize = 1 }
    };
    /// <summary>Concurrency là số truyện được đọc cùng lúc; mỗi truyện còn gọi song song theo AudioClipConcurrencyPerStory.</summary>
    public MediaBranchOptions Audio { get; set; } = new() { Concurrency = 2 };
    /// <summary>Số truyện được chuẩn bị media (chia cảnh, lập kế hoạch tranh) cùng lúc (giới hạn 1..4; 1 là lần lượt như trước).</summary>
    public int CoordinatorConcurrency { get; set; } = 2;
    public bool EnableNarrationPreview { get; set; }
    /// <summary>Thử nghiệm: bản nghe thử dùng chỉ dẫn do Gemini viết (lỗi thì dùng luật). Chỉ có tác dụng khi bật EnableNarrationPreview.</summary>
    public bool EnableAiNarrationDirector { get; set; }
    public bool EnableStorytellingAudio { get; set; }
    /// <summary>Gemini soạn sẵn lời mời / tóm tắt / giải thích / hỏi–đáp / nhân vật theo từng cảnh khi tạo gói hội thoại
    /// (người tạo vẫn phải duyệt). Tắt hoặc lỗi thì dùng câu mẫu.</summary>
    public bool EnableAiStorytellingResponses { get; set; }
    public bool EnableAiIntentFallback { get; set; }
    /// <summary>Số câu của gói kể chuyện được đọc TTS + upload cùng lúc (giới hạn 1..8). Mỗi câu mất vài giây TTS và upload,
    /// chạy lần lượt thì gói 3–5 cảnh mất vài phút.</summary>
    public int StorytellingAudioConcurrency { get; set; } = 4;
    /// <summary>Số câu của một truyện được gọi TTS cùng lúc trong nhánh giọng đọc (giới hạn 1..8; 1 là lần lượt như trước).</summary>
    public int AudioClipConcurrencyPerStory { get; set; } = 4;
    public int MaxConcurrentImagesPerStory { get; set; } = 3;
    public int IllustrationPlanningConcurrency { get; set; } = 2;
    public int IllustrationsPerSceneWithInteractions { get; set; } = 1;
    public bool ParallelImageEvaluation { get; set; } = true;
    /// <summary>Tries per alignment/safety check of one generated image before the image attempt fails.</summary>
    public int ImageEvaluationAttempts { get; set; } = 2;

    public CircuitBreakerConfig CircuitBreaker { get; set; } = new();
    public RateLimitConfig RateLimit { get; set; } = new();
}

public sealed class MediaBranchOptions
{
    public int Concurrency { get; set; } = 1;
    public int ProviderTimeoutSeconds { get; set; } = 120;
    public int QuotaRetryBaseDelaySeconds { get; set; } = 15;
    public int QuotaRetryMaxDelaySeconds { get; set; } = 120;
    /// <summary>Chỉ áp dụng cho ảnh: quá tải liên tục quá số phút này thì dừng tự thử lại (giới hạn 5..1440).</summary>
    public int MaxProviderWaitMinutes { get; set; } = 30;
    public CircuitBreakerConfig CircuitBreaker { get; set; } = new();
    public RateLimitConfig RateLimit { get; set; } = new();
}

public sealed class CircuitBreakerConfig
{
    public int FailureThreshold { get; set; } = 5;
    public double FailureRatio { get; set; } = 0.8;
    public int SamplingDurationSeconds { get; set; } = 60;
    public int DurationOfBreakSeconds { get; set; } = 300;
}

public sealed class RateLimitConfig
{
    public int RequestsPerMinute { get; set; } = 60;
    public int BurstSize { get; set; } = 10;
}
