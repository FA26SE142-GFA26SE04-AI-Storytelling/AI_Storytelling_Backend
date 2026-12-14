using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Loại câu hỏi đọc từ chữ để hỏi (ai, ở đâu, khi nào…). Dùng để không trả lời nhầm giữa các câu chỉ khác chữ để hỏi, và để
/// báo cho người tạo truyện biết bé hay hỏi loại nào mà không phải lưu lời bé.
/// </summary>
public static class StorytellingQuestionKinds
{
    public const string Meaning = "MEANING";
    public const string Other = "OTHER";
    private const string What = "WHAT";
    private const string How = "HOW";
    private const string Why = "WHY";

    /// <summary>Xét theo thứ tự: chữ để hỏi cụ thể trước, chung sau.</summary>
    private static readonly (string Kind, string[] Markers)[] Rules =
    [
        (Meaning, ["nghĩa là gì", "có nghĩa là", "là sao"]),
        (Why, ["vì sao", "tại sao", "do đâu", "nguyên nhân", "lý do", "sao lại"]),
        ("WHEN", ["khi nào", "lúc nào", "bao giờ", "hôm nào", "mấy giờ"]),
        ("HOW_MANY", ["mấy", "bao nhiêu"]),
        ("COLOR", ["màu gì", "màu nào", "màu sắc"]),
        ("WHO", ["ai", "bạn nào", "người nào"]),
        ("WHERE", ["ở đâu", "đi đâu", "về đâu", "đến đâu", "tới đâu", "từ đâu", "chỗ nào", "nơi nào"]),
        (How, ["thế nào", "như nào", "ra sao", "làm sao", "cách nào"]),
        (What, ["gì", "nào"])
    ];

    public static string Of(string? text)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(text);
        if (normalized.StartsWith("sao ", StringComparison.Ordinal)) return Why;
        foreach (var (kind, markers) in Rules)
            if (markers.Any(marker => StorytellingIntentResolver.ContainsPhrase(normalized, marker)))
                return kind;
        return Other;
    }

    /// <summary>Hai câu hỏi hai điều khác hẳn nhau ("ở đâu" với "khi nào"); loại chung chung thì không kết luận.</summary>
    public static bool Conflict(string left, string right) => left != right && !IsGeneral(left) && !IsGeneral(right);

    private static bool IsGeneral(string kind) => kind is What or How or Other;
}
