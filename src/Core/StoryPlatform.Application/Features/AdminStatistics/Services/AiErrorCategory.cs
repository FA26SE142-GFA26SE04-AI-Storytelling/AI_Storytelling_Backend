using StoryPlatform.Application.Features.GenerationFailures;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

/// <summary>Gom mã lỗi AI thành nhóm dễ đọc cho Admin. Quy tắc xét từ trên xuống, dừng ở dòng khớp đầu tiên.</summary>
public static class AiErrorCategory
{
    public const string BlockedContent = "blockedContent";
    public const string ContextChanged = "contextChanged";
    public const string Other = "other";
    public const string UnknownCode = "UNKNOWN";
    private const int MaxCodeLength = 100;

    /// <summary>Khoá và nhãn theo đúng thứ tự xét.</summary>
    public static readonly (string Key, string Label)[] All =
    [
        (BlockedContent, "Nội dung không phù hợp"), ("providerBusy", "Dịch vụ AI quá tải"), ("timeout", "AI phản hồi quá lâu"),
        ("interrupted", "Bị ngắt giữa chừng"), (ContextChanged, "Truyện hoặc hồ sơ bé đã thay đổi"),
        ("qualityNotMet", "Kết quả AI chưa đạt yêu cầu"), ("invalidOutput", "AI trả kết quả sai định dạng"),
        ("providerUnavailable", "Dịch vụ AI gặp sự cố"), (Other, "Lỗi khác")
    ];

    /// <summary>Người dùng tự huỷ hoặc phiên bản đã bị thay thế: không phải lỗi.</summary>
    public static bool IsIgnored(string? code) =>
        code is "AI_OPERATION_CANCELLED" or "INPUT_CHECK_CANCELLED" or "MANUAL_VERSION_SUPERSEDED" or "STORY_ARCHIVED"
        || code?.StartsWith("STALE_", StringComparison.Ordinal) == true;

    /// <summary>Chỉ trả mã cố định; chuỗi khác có thể là thông báo chứa nội dung truyện nên không được lộ ra.</summary>
    public static string SafeCode(string? code) =>
        !string.IsNullOrEmpty(code) && code.Length <= MaxCodeLength
            && code.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) || character == '_')
            ? code
            : UnknownCode;

    public static string Of(string? rawCode)
    {
        var code = SafeCode(rawCode);
        bool Ends(params string[] suffixes) => suffixes.Any(suffix => code.EndsWith(suffix, StringComparison.Ordinal));
        bool Starts(string prefix) => code.StartsWith(prefix, StringComparison.Ordinal);
        bool Has(string part) => code.Contains(part, StringComparison.Ordinal);

        if (GenerationFailureClassifier.NeedsAttribution(code) || Starts("BLOCKED_") || Ends("_BLOCKED", "_REFUSED")
            || code is "AI_OUTPUT_REJECTED" or "MEDIA_PROVIDER_PRIVACY_REVIEW_REQUIRED")
            return BlockedContent;
        if (Ends("_429", "_RATE_LIMITED") || code is "MEDIA_CIRCUIT_OPEN" or "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_PROVIDER_WAIT_EXCEEDED" or "AI_RETRY_COOLDOWN")
            return "providerBusy";
        if (Has("TIMEOUT") || Ends("_HTTP_408", "_HTTP_499", "_HTTP_504")) return "timeout";
        if (code is "AI_OPERATION_INTERRUPTED" or "INPUT_CHECK_LEASE_EXPIRED" or "CONTENT_ARTIFACT_HANDOFF_FAILED")
            return "interrupted";
        if (Ends("_CHANGED", "_STALE")
            || code is "ASSISTANCE_CONTEXT_UNAVAILABLE" or "ASSISTANCE_ACCESS_REVOKED" or "PARENT_STORY_FINALIZED")
            return ContextChanged;
        if (Has("QUALITY") || Ends("_NOT_MET", "_VALIDATION_FAILED", "_RETRY_EXHAUSTED") || Starts("ILLUSTRATION_"))
            return "qualityNotMet";
        if (code == "AI_OUTPUT_TRUNCATED" || Ends("_INVALID", "_EMPTY_DATA", "_NO_CANDIDATES", "_NO_INLINE_DATA"))
            return "invalidOutput";
        if (Has("_HTTP_") || Ends("_UNAVAILABLE", "_PROVIDER_FAILED", "_PROVIDER_ERROR", "_REQUEST_FAILED",
            "_NOT_CONFIGURED", "_ACCESS_DENIED", "_SERVICE_FAILED"))
            return "providerUnavailable";
        return Other;
    }
}
