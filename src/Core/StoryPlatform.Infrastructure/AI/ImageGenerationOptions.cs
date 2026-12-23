namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Transport-level options for the image generation HTTP call to Gemini / Vertex AI.
/// Business retry counts live in Application-layer MediaGenerationOptions.
/// </summary>
public sealed class ImageGenerationOptions
{
    public const string SectionName = "AI:ImageGeneration";

    public string Provider { get; set; } = "VertexAI";
    public string Model { get; set; } = "gemini-3.1-flash-image";
    public string AspectRatio { get; set; } = "16:9";
    /// <summary>
    /// Cỡ ảnh tranh truyện chính (vd. "1K"). Trống là bỏ trường imageSize.
    /// </summary>
    public string? IllustrationImageSize { get; set; } = "1K";
    /// <summary>
    /// Cỡ ảnh thẻ tương tác và chân dung nhân vật (vd. "512"). Trống là bỏ trường imageSize, model dùng cỡ mặc định.
    /// </summary>
    public string? ListeningImageSize { get; set; } = "512";
    /// <summary>
    /// Model nhanh cho ảnh vẽ riêng (vẽ lại, ảnh lẻ), có hạn mức tách khỏi Model. Chỉ vẽ cỡ 1K và chỉ có ở location "global".
    /// Trống là không dùng. Chỉ có tác dụng với Vertex AI khi UseSheets bật.
    /// </summary>
    public string? FastModel { get; set; } = "gemini-3.1-flash-lite-image";
    /// <summary>
    /// Vẽ chung nhiều ảnh của một truyện trong một lần gọi rồi cắt ra (xem ImageSheetProvider). Tắt thì mỗi ảnh một lần gọi.
    /// </summary>
    public bool UseSheets { get; set; } = true;
    /// <summary>Chờ thêm chừng này sau ảnh xin vẽ gần nhất rồi mới vẽ tấm chung (giới hạn 50..3000).</summary>
    public int SheetGatherMilliseconds { get; set; } = 700;
    /// <summary>Cỡ của tấm chung; mỗi ô của tấm 2x2 cỡ "2K" xấp xỉ một ảnh "1K".</summary>
    public string? SheetImageSize { get; set; } = "2K";
    /// <summary>Cỡ của tấm 3x3 cho tranh truyện; mỗi ô của tấm "4K" lớn hơn một ảnh "1K".</summary>
    public string? LargeSheetImageSize { get; set; } = "4K";
    /// <summary>
    /// Mức suy luận gửi trong generationConfig.thinkingConfig.thinkingLevel (vd. "MINIMAL", "LOW"). Trống là bỏ trường này.
    /// </summary>
    public string? ThinkingLevel { get; set; } = "MINIMAL";
    /// <summary>
    /// Các modality phản hồi gửi trong generationConfig.responseModalities (mặc định ["IMAGE"]).
    /// </summary>
    public string[] ResponseModalities { get; set; } = ["IMAGE"];
    public string SafetySetting { get; set; } = "block_some";
    public string PersonGeneration { get; set; } = "allow_adult";
    public int NumberOfImages { get; set; } = 1;
    public int TimeoutSeconds { get; set; } = 60;
    public int TransportRetryCount { get; set; } = 3;
    public int TransportRetryBaseDelayMs { get; set; } = 500;

    /// <summary>
    /// Vertex AI Priority PayGo: giá mỗi ảnh cao hơn, đổi lại được xử lý trước khi Google nghẽn (HTTP 429).
    /// Hết chỗ ưu tiên thì Google tự chuyển về Standard PayGo. Chỉ dùng với Vertex AI ở location "global".
    /// </summary>
    public bool UsePriorityPayGo { get; set; }

    /// <summary>
    /// Chế độ Priority PayGo: "Off", "OnThrottle", hoặc "Always". Trống là theo UsePriorityPayGo.
    /// </summary>
    public string PriorityMode { get; set; } = string.Empty;

    /// <summary>
    /// Giới hạn số lượt Priority PayGo mỗi giờ (0 = không giới hạn).
    /// </summary>
    public int PriorityMaxCallsPerHour { get; set; }

    /// <summary>
    /// Khu vực Vertex AI dự phòng (vd. "us", "eu"), thử lần lượt khi khu vực chính hết lượt vẽ. Mỗi khu vực có lượt riêng.
    /// Trống là chỉ dùng AI:Vertex:Location. Nội dung cảnh sẽ được xử lý tại khu vực đó.
    /// </summary>
    public string[] FallbackLocations { get; set; } = [];

    /// <summary>Trả về chế độ chuẩn hóa ("Off", "OnThrottle", hoặc "Always"), giữ tương thích ngược với UsePriorityPayGo.</summary>
    public string ResolvedPriorityMode()
    {
        var normalized = PriorityMode?.Trim();
        if (string.Equals(normalized, "Always", StringComparison.OrdinalIgnoreCase))
            return "Always";
        if (string.Equals(normalized, "OnThrottle", StringComparison.OrdinalIgnoreCase))
            return "OnThrottle";
        if (string.Equals(normalized, "Off", StringComparison.OrdinalIgnoreCase))
            return "Off";
        return UsePriorityPayGo ? "Always" : "Off";
    }

    public ImageGenerationOptions WithFastModel()
    {
        var options = WithPriority(false);
        options.Model = FastModel!.Trim();
        options.IllustrationImageSize = options.ListeningImageSize = "1K";
        return options;
    }

    public ImageGenerationOptions WithPriority(bool usePriority) => new()
    {
        Provider = Provider,
        Model = Model,
        AspectRatio = AspectRatio,
        IllustrationImageSize = IllustrationImageSize,
        ListeningImageSize = ListeningImageSize,
        FastModel = FastModel,
        UseSheets = UseSheets,
        SheetGatherMilliseconds = SheetGatherMilliseconds,
        SheetImageSize = SheetImageSize,
        LargeSheetImageSize = LargeSheetImageSize,
        ThinkingLevel = ThinkingLevel,
        ResponseModalities = ResponseModalities is null ? [] : [.. ResponseModalities],
        SafetySetting = SafetySetting,
        PersonGeneration = PersonGeneration,
        NumberOfImages = NumberOfImages,
        TimeoutSeconds = TimeoutSeconds,
        TransportRetryCount = TransportRetryCount,
        TransportRetryBaseDelayMs = TransportRetryBaseDelayMs,
        UsePriorityPayGo = usePriority,
        PriorityMode = PriorityMode,
        PriorityMaxCallsPerHour = PriorityMaxCallsPerHour,
        FallbackLocations = FallbackLocations is null ? [] : [.. FallbackLocations]
    };
}
