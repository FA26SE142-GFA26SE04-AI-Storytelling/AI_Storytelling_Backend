using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.Application.Features.ParentAuthoring;

/// <summary>
/// Đổi kết quả AI kiểm tra an toàn thành cảnh báo cho phụ huynh, dùng chung cho gói từng bé và truyện giao một bé.
/// Mức nguy hiểm thấp hoặc AI không kiểm tra được chỉ cảnh báo; mức cao vẫn chặn.
/// </summary>
internal static partial class ParentSafetyAssessment
{
    public const string ContentSafety = "ContentSafety";
    public const string GrayZone = "GrayZone";
    private const string GrayZoneUnavailableReason =
        "Chưa kiểm tra được nội dung nhạy cảm bằng AI. Bạn hãy tự đọc lại truyện và xác nhận trước khi tiếp tục.";

    /// <summary>AI hỏng, quá giờ hoặc chưa cấu hình; không gồm lỗi nghiệp vụ hay lỗi lập trình.</summary>
    public static bool IsEvaluatorFailure(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested && ex is OperationCanceledException) return false;
        if (ex is AppException app)
            return app is ConflictException && HasEvaluatorPrefix(app.Message)
                // Nhà cung cấp AI vùng xám báo lỗi bằng mã GRAY_ZONE_* kèm trạng thái 5xx.
                || app.StatusCode >= 500 && app.Message.StartsWith("GRAY_ZONE_", StringComparison.Ordinal);
        if (ex is InvalidOperationException) return HasEvaluatorPrefix(ex.Message);
        return ex is StoryPlatform.Application.Abstractions.AI.AIServiceRequestException or HttpRequestException
            or TimeoutException or JsonException or FormatException or OperationCanceledException;
    }

    public static ParentPackageAssessmentWarning GrayZoneUnavailable(Exception ex) =>
        Unavailable(GrayZone, ex, "MODERATION_UNAVAILABLE", GrayZoneUnavailableReason);

    public static ParentPackageAssessmentWarning Unavailable(string source, Exception ex, string fallbackCode, string reason)
    {
        var raw = ex is StoryPlatform.Application.Abstractions.AI.AIServiceRequestException ai && !string.IsNullOrWhiteSpace(ai.ErrorCode) ? ai.ErrorCode :
            ex is TimeoutException or OperationCanceledException ? "AI_EVALUATION_TIMEOUT" :
            ex is HttpRequestException ? "AI_PROVIDER_UNAVAILABLE" : ex.Message ?? "";
        return new(source, StableCode().IsMatch(raw) ? raw : fallbackCode, reason, [], DateTime.UtcNow);
    }

    /// <summary>Cảnh báo vùng xám (cho đi tiếp) hoặc lý do bị chặn, kèm câu trích từ truyện đã che thông tin cá nhân.</summary>
    public static ParentPackageAssessmentWarning FromGrayZone(bool blocked, IEnumerable<(string Category, string Reason, string? Evidence)> findings)
    {
        var items = findings.ToArray();
        // Mã tiêu chí nội bộ (GZ03...) không có nghĩa với phụ huynh, chỉ giữ tên đọc được.
        var reasons = Clean(items.Select(f => f.Category switch
        {
            // Luật có sẵn chỉ ghi "Hard rule matched", nên nói rõ lý do ở đây.
            "pii" => "Truyện có email hoặc số điện thoại",
            "blocked_topic" => "Truyện nhắc tới chủ đề đang bị chặn với bé",
            _ => string.IsNullOrWhiteSpace(f.Category) || CriterionCode().IsMatch(f.Category) ? f.Reason : $"{f.Category}: {f.Reason}"
        }));
        return new(GrayZone, blocked ? "MODERATION_HARD_BLOCK" : "GRAY_ZONE_WARNING",
            reasons.Length > 0 ? string.Join("; ", reasons) : "Nội dung có chi tiết cần phụ huynh tự đọc lại.",
            Clean(items.Select(f => f.Evidence)), DateTime.UtcNow);
    }

    /// <summary>AI cho phép truyện nhưng vẫn thấy rủi ro: báo mức độ, chủ đề và câu liên quan thay vì im lặng.</summary>
    public static ParentPackageAssessmentWarning? FromAllowedContentSafety(EvaluateContentSafetyResponse response)
    {
        if (response.RiskLevel == "none") return null;
        var low = response.RiskLevel == "low";
        var topics = Clean((response.Violations ?? []).Where(x => !StableCode().IsMatch(x)));
        return new(ContentSafety, low ? "CONTENT_SAFETY_LOW_RISK" : "CONTENT_SAFETY_MODERATE_RISK",
            (low ? "AI thấy truyện có chi tiết cần lưu ý ở mức thấp" : "AI thấy truyện có chi tiết cần lưu ý ở mức vừa")
                + (topics.Length > 0 ? ": " + string.Join(", ", topics) : "") + ".",
            Clean(response.Evidence ?? []), DateTime.UtcNow);
    }

    private static string[] Clean(IEnumerable<string?> values) => values.Where(x => !string.IsNullOrWhiteSpace(x))
        .Select(x => GrayZoneEvaluator.Redact(x!)).Distinct().ToArray();

    private static bool HasEvaluatorPrefix(string message) => message.StartsWith("MODERATION_", StringComparison.Ordinal)
        || message.StartsWith("CONTENT_SAFETY_", StringComparison.Ordinal) || message.StartsWith("AI_", StringComparison.Ordinal);

    [GeneratedRegex("^[A-Z][A-Z0-9_]{2,99}$")] private static partial Regex StableCode();
    [GeneratedRegex(@"^[A-Z]{2,}\d+$")] private static partial Regex CriterionCode();
}
