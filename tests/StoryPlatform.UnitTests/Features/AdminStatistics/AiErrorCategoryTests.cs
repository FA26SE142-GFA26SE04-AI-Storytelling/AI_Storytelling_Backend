using StoryPlatform.Application.Features.AdminStatistics.Services;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class AiErrorCategoryTests
{
    [Theory]
    [InlineData("BLOCKED_TERM", "blockedContent")]
    [InlineData("GRAY_ZONE_BLOCKED", "blockedContent")]
    [InlineData("GEMINI_IMAGE_LIKENESS_REFUSED", "blockedContent")]
    [InlineData("OUTLINE_CONTAINS_PII", "blockedContent")]
    [InlineData("CONTENT_SAFETY_SCORE_NOT_MET", "blockedContent")]
    [InlineData("AI_OUTPUT_REJECTED", "blockedContent")]
    [InlineData("GEMINI_IMAGE_HTTP_429", "providerBusy")]
    [InlineData("LISTENING_PROVIDER_RATE_LIMITED", "providerBusy")]
    [InlineData("MEDIA_CIRCUIT_OPEN", "providerBusy")]
    [InlineData("MEDIA_PROVIDER_WAIT_EXCEEDED", "providerBusy")]
    [InlineData("AI_TIMEOUT", "timeout")]
    [InlineData("INPUT_CHECK_TIMEOUT", "timeout")]
    [InlineData("GEMINI_TTS_HTTP_499", "timeout")]
    [InlineData("AI_OPERATION_INTERRUPTED", "interrupted")]
    [InlineData("INPUT_CHECK_LEASE_EXPIRED", "interrupted")]
    [InlineData("CHILD_CONTEXT_CHANGED", "contextChanged")]
    [InlineData("EDITOR_CONTEXT_STALE", "contextChanged")]
    [InlineData("CONTENT_QUALITY_NOT_MET", "qualityNotMet")]
    [InlineData("QUIZ_VALIDATION_FAILED", "qualityNotMet")]
    [InlineData("ILLUSTRATION_RETRY_EXHAUSTED", "qualityNotMet")]
    [InlineData("AI_OUTPUT_INVALID", "invalidOutput")]
    [InlineData("GEMINI_IMAGE_NO_INLINE_DATA", "invalidOutput")]
    [InlineData("GEMINI_IMAGE_HTTP_500", "providerUnavailable")]
    [InlineData("AI_SERVICE_UNAVAILABLE", "providerUnavailable")]
    [InlineData("GEMINI_IMAGE_PROVIDER_FAILED", "providerUnavailable")]
    [InlineData("SOMETHING_NEW", "other")]
    [InlineData("ai_timeout", "other")]
    [InlineData("", "other")]
    [InlineData(null, "other")]
    public void Of_FirstMatchingRuleWins(string? code, string expected) =>
        Assert.Equal(expected, AiErrorCategory.Of(code));

    [Theory]
    [InlineData("AI_TIMEOUT", "AI_TIMEOUT")]
    [InlineData(null, "UNKNOWN")]
    [InlineData("", "UNKNOWN")]
    [InlineData("Bé An kể chuyện TIMEOUT", "UNKNOWN")]
    public void SafeCode_NeverReturnsFreeText(string? code, string expected) =>
        Assert.Equal(expected, AiErrorCategory.SafeCode(code));

    [Fact]
    public void SafeCode_TooLong_IsUnknown() =>
        Assert.Equal("UNKNOWN", AiErrorCategory.SafeCode(new string('A', 101)));

    [Theory]
    [InlineData("AI_OPERATION_CANCELLED", true)]
    [InlineData("INPUT_CHECK_CANCELLED", true)]
    [InlineData("MANUAL_VERSION_SUPERSEDED", true)]
    [InlineData("STORY_ARCHIVED", true)]
    [InlineData("STALE_MEDIA_RESULT", true)]
    [InlineData("EDITOR_CONTEXT_STALE", false)]
    [InlineData("AI_TIMEOUT", false)]
    [InlineData(null, false)]
    public void IsIgnored(string? code, bool expected) => Assert.Equal(expected, AiErrorCategory.IsIgnored(code));
}
