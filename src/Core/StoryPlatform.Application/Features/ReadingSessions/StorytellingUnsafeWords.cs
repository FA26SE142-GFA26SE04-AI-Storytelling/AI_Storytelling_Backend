using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Chữ bạo lực, tự hại, tình dục, ma tuý không được có trong lời người kể nói với trẻ, dù người tạo tự viết hay AI soạn.
/// Chỉ so cả cụm chữ nên "đâm chồi", "cắt tay áo" vẫn dùng được.
/// </summary>
public static class StorytellingUnsafeWords
{
    private static readonly string[] Words =
    [
        // Tự hại
        "tự tử", "tự sát", "tự vẫn", "tự hại", "tự làm đau", "tự làm mình đau", "muốn chết", "nhảy lầu", "treo cổ", "thắt cổ",
        "rạch tay", "cắt cổ tay",
        // Bạo lực
        "đâm chết", "chém chết", "bắn chết", "đánh chết", "giết", "dao đâm", "đâm dao", "đâm bạn", "đâm người", "chém người", "chém đầu",
        "chặt đầu", "cắt cổ", "bóp cổ", "siết cổ", "đánh đập", "tra tấn", "hành hạ", "xác chết", "máu me", "đánh bom", "khủng bố",
        // Tình dục, ma tuý
        "hiếp dâm", "cưỡng hiếp", "khiêu dâm", "tình dục", "khỏa thân", "khoả thân", "ma túy", "ma tuý"
    ];

    /// <summary>Cụm chữ không an toàn đầu tiên có trong câu, hoặc null.</summary>
    public static string? Find(string? text)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(text);
        return Words.FirstOrDefault(word => StorytellingIntentResolver.ContainsPhrase(normalized, word));
    }
}
