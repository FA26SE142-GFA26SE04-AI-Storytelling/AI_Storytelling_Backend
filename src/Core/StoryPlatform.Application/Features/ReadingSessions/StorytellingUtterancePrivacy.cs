using System.Text;
using System.Text.RegularExpressions;

namespace StoryPlatform.Application.Features.ReadingSessions;

internal static partial class StorytellingUtterancePrivacy
{
    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    // Chạy trên chuỗi đã bỏ dấu, chữ thường, các từ cách nhau một khoảng trắng. P = đại từ trẻ hay dùng để tự xưng.
    // Chặn: tự khai tên ("tớ tên là…", "con là…"), nơi ở/học ("nhà con ở…", "cháu sống ở…"), số điện thoại,
    // số nhà/ngõ ("đoạn số 2" là đoạn truyện, không phải địa chỉ). Câu hỏi về nhân vật (… là gì/ai, … ở đâu/nào) không bị chặn.
    private const string P = "(?:con|em|minh|toi|to|chau|be|tui|tao)";
    private const string NotQuestion = @"(?!\s+(?:gi|ai|dau|nao|sao)\b)";

    [GeneratedRegex(
        @"\b" + P + @"\s+(?:ten(?:\s+cua\s+" + P + @")?\s+la|song\s+o|o\s+tai|hoc\s+o|hoc\s+truong)\b" + NotQuestion
        + @"|\b" + P + @"\s+so\s+dien\s+thoai\b"
        + @"|\b(?:ten|nha|dia\s+chi|truong|so\s+dien\s+thoai)\s+(?:cua\s+)?" + P + @"\s+(?:la|o|tai)\b" + NotQuestion
        + @"|^" + P + @"\s+la\b" + NotQuestion
        + @"|\b(?<!\b(?:doan|trang|canh|phan)\s)so\s+(?:nha\s+)?\d+|\d+\s+(?:duong|pho|ngo|hem)\b|\b(?:ngo|hem|kiet)\s+\d+",
        RegexOptions.CultureInvariant)]
    private static partial Regex SelfDisclosure();

    /// <summary>Đủ cho một lượt nói dài nhất màn đọc ghi (15 giây).</summary>
    public const int MaxLength = 400;

    public static string? Sanitize(string utterance, string? nickname, int maxLength = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(utterance) || utterance.Length > maxLength) return null;
        var words = Words().Matches(utterance);
        var normalized = words.Select(word => Fold(word.Value)).ToArray();
        if (normalized.Length == 0 || SelfDisclosure().IsMatch(string.Join(' ', normalized))) return null;

        var name = Words().Matches(nickname ?? string.Empty).Select(word => Fold(word.Value)).ToArray();
        if (name.Length == 0) return utterance;

        var result = new StringBuilder(utterance.Length);
        var cursor = 0;
        for (var i = 0; i <= normalized.Length - name.Length; i++)
        {
            if (!normalized.AsSpan(i, name.Length).SequenceEqual(name)) continue;
            result.Append(utterance.AsSpan(cursor, words[i].Index - cursor)).Append("[TÊN_BÉ]");
            i += name.Length - 1;
            cursor = words[i].Index + words[i].Length;
        }

        return result.Append(utterance.AsSpan(cursor)).ToString();
    }

    private static string Fold(string value) => string.Concat(value.ToLowerInvariant().Replace('đ', 'd')
        .Normalize(NormalizationForm.FormD).Where(character => char.GetUnicodeCategory(character)
            != System.Globalization.UnicodeCategory.NonSpacingMark));
}
