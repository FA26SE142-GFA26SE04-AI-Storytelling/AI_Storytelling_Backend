using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.GenerationFailures;

public static class GenerationFailureClassifier
{
    /// <summary>
    /// Nội dung bị chặn vì an toàn: nguyên nhân có thể là yêu cầu của người dùng hoặc AI tự viết lệch, phải quét phần người dùng
    /// nhập mới biết. Mọi mã khác (hết giờ, sai định dạng, không đạt chất lượng, mã lạ) là lỗi hệ thống.
    /// </summary>
    private static readonly HashSet<string> BlockedCodes = new(StringComparer.Ordinal)
    {
        "MODERATION_HARD_BLOCK",
        "OUTLINE_BLOCKED_CONTENT",
        "OUTLINE_RESTRICTED_CONTENT",
        "OUTLINE_CONTAINS_PII",
        "OUTLINE_PROMPT_LEAKAGE",
        "OUTLINE_GRAY_ZONE_UNRESOLVED",
        "CONTENT_SAFETY_BLOCKED",
        "CONTENT_SAFETY_SCORE_NOT_MET"
    };

    public static bool NeedsAttribution(string? errorCode) => errorCode is not null && BlockedCodes.Contains(errorCode);

    public static GenerationFailureSource SourceOf(string errorCode) =>
        NeedsAttribution(errorCode) ? GenerationFailureSource.Unknown : GenerationFailureSource.System;
}
