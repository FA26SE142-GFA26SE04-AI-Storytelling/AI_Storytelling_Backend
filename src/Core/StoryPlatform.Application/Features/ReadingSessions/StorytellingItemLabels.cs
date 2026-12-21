using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Nhãn của một câu đã duyệt: ai là người làm, và đó là lời nói hay hành động. Nhãn đọc từ chính câu đã duyệt và các cách hỏi của
/// nó nên gói cũ cũng có, không phải sửa hay duyệt lại. Câu sai người hoặc sai việc thì bỏ qua để AI trả lời theo truyện.
/// </summary>
public static partial class StorytellingItemLabels
{
    private static readonly string[] SpeechWords =
    [
        "nói", "bảo", "hỏi", "đáp", "trả lời", "khen", "dặn", "khuyên", "nhắc", "nhắc nhở", "gọi", "kêu", "reo", "thốt", "kể", "rủ", "mời", "hứa",
        "động viên", "an ủi", "cất lời", "cất tiếng", "cảm ơn", "xin lỗi"
    ];

    private static readonly string[] PlaceWords =
        ["ở", "tại", "trên", "dưới", "trong", "ngoài", "cạnh", "bên", "giữa", "gần", "sát", "tới", "đến", "về", "qua", "từ", "khắp", "quanh", "trước", "sau"];
    private static readonly string[] NumberWords =
        ["một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín", "mười", "cả", "đôi", "nhiều", "duy nhất", "không"];
    private static readonly string[] ColorWords =
        ["màu", "sắc", "đỏ", "vàng", "xanh", "hồng", "trắng", "đen", "tím", "cam", "nâu", "xám", "bạc"];
    private static readonly string[] Groups = ["hai bạn", "ba bạn", "các bạn", "cả hai", "cả ba", "cả nhóm", "mọi người", "họ"];
    private static readonly string[] Pronouns = ["cậu", "bác", "chú", "cô", "chị", "anh", "bé", "bạn", "mẹ"];

    [GeneratedRegex(@"\b(?:nói|hỏi|bảo|đáp|trả lời|kêu|reo|dặn|khuyên|nhắc)(?: (?!làm )\S+){0,6}? (?:gì|điều gì|câu gì|những gì|cái gì)(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex AsksForWords();

    [GeneratedRegex(@"\blàm (?:những )?gì(?:\s|$)|\bgiúp(?: \S+){0,5}? (?:thế nào|ra sao|bằng cách nào)(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex AsksForADeed();

    public static IReadOnlyList<string> NamesOf(IEnumerable<StorytellingPackageItemState> items) => items
        .Where(item => StorytellingAudioCatalog.IsCharacterPart(item.PartKey) && item.MatchPhrases is { Count: > 0 })
        .Select(item => StorytellingIntentResolver.NormalizeText(item.MatchPhrases![0]))
        .Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <param name="question">Câu đã qua <c>StorytellingIntentResolver.NormalizeText</c>.</param>
    /// <returns>False khi bé hỏi lời nói hoặc hành động của một nhân vật mà câu này kể về người khác hoặc việc khác.</returns>
    public static bool Fits(string question, StorytellingPackageItemState item, IReadOnlyList<string> names)
    {
        if (!TellsThatKind(question, item)) return false;
        // Một cách hỏi đã duyệt cho thấy ngược vai là đủ: cách khác có thể viết tắt "cảm ơn bác".
        if ((item.MatchPhrases ?? []).Any(phrase => StorytellingQuestionKinds.SwapsWhoDoesIt(question, StorytellingIntentResolver.NormalizeText(phrase)))) return false;
        var words = AsksForWords().Match(question);
        var deed = words.Success ? words : AsksForADeed().Match(question);
        if (!deed.Success) return true;
        if (StorytellingAudioCatalog.IsCharacterPart(item.PartKey)) return false;

        var told = StorytellingIntentResolver.NormalizeText(item.Text);
        if (words.Success && !item.Text.Contains('"') && !item.Text.Contains('“')
            && !SpeechWords.Any(word => StorytellingIntentResolver.ContainsPhrase(told, word))) return false;

        var askedAbout = Mentioned(question[..deed.Index], names);
        if (askedAbout.Count == 0) return true;
        // "Hai bạn kể lại cho bác nghe" không phải việc một mình bác làm.
        if (askedAbout.Count == 1 && Groups.Any(word => told.StartsWith(word + " ", StringComparison.Ordinal))) return false;
        // "Bác bay phía trước", "Cậu không nhờ Tẩy Trắng": câu mở đầu bằng chữ thay tên thì người làm nằm trong cách hỏi đã duyệt.
        var tellsOf = Mentioned(told, names);
        if (tellsOf.Count == 0 && !Pronouns.Any(word => told.StartsWith(word + " ", StringComparison.Ordinal)))
            // "Gió thổi tắt nến" không nêu ai: chỉ nhận khi cách hỏi đã duyệt cũng hỏi đúng người đó làm gì.
            return (item.MatchPhrases ?? []).Select(StorytellingIntentResolver.NormalizeText).Any(phrase =>
                (AsksForWords().Match(phrase) is { Success: true } said ? said : AsksForADeed().Match(phrase)) is { Success: true } asked
                && askedAbout.All(Mentioned(phrase[..asked.Index], names).Contains));
        if (tellsOf.Count == 0 || Pronouns.Any(word => told.StartsWith(word + " ", StringComparison.Ordinal) && !told.StartsWith(tellsOf[0], StringComparison.Ordinal)
                && !told.StartsWith($"{word} {tellsOf[0]}", StringComparison.Ordinal)))
            tellsOf = (item.MatchPhrases ?? []).Select(phrase => Mentioned(StorytellingIntentResolver.NormalizeText(phrase), names))
                .FirstOrDefault(found => found.Count > 0) ?? [];
        return tellsOf.Count == 0 || (askedAbout.Contains(tellsOf[0]) && (askedAbout.Count == 1 || askedAbout.All(tellsOf.Contains)));
    }

    /// <summary>
    /// Nhãn nơi chốn, số lượng, màu sắc, nguyên nhân: hỏi "ở đâu" thì câu phải nói tới nơi chốn; câu giới thiệu nhân vật không trả
    /// lời được "vì sao".
    /// </summary>
    private static bool TellsThatKind(string question, StorytellingPackageItemState item)
    {
        var kind = StorytellingQuestionKinds.Of(question);
        if (kind == StorytellingQuestionKinds.Why) return !StorytellingAudioCatalog.IsCharacterPart(item.PartKey);
        var evidence = kind switch
        {
            StorytellingQuestionKinds.Where => PlaceWords,
            StorytellingQuestionKinds.HowMany => NumberWords,
            StorytellingQuestionKinds.Color => ColorWords,
            _ => null
        };
        if (evidence is null) return true;
        var told = StorytellingIntentResolver.NormalizeText(item.Text);
        return evidence.Any(word => StorytellingIntentResolver.ContainsPhrase(told, word))
               || (StorytellingAudioCatalog.IsQuestionPart(item.PartKey) && (item.MatchPhrases ?? []).Any(phrase => StorytellingQuestionKinds.Of(phrase) == kind));
    }

    /// <summary>Tên có trong câu, theo thứ tự nhắc tới. Bé hay bỏ bớt chữ cuối: "bác cú mèo" là Cú Mèo Đêm.</summary>
    private static List<string> Mentioned(string text, IReadOnlyList<string> names)
    {
        var found = new List<(string Name, int At)>();
        foreach (var name in names)
        {
            var at = IndexOf(text, name);
            if (at < 0) at = IndexOf(text, Short(name, names));
            if (at >= 0) found.Add((name, at));
        }

        return found.OrderBy(entry => entry.At).Select(entry => entry.Name).ToList();
    }

    private static string Short(string name, IReadOnlyList<string> names)
    {
        var parts = name.Split(' ');
        if (parts.Length < 3) return string.Empty;
        var shorter = string.Join(' ', parts[..^1]);
        return names.Count(other => other.StartsWith(shorter, StringComparison.Ordinal)) == 1 ? shorter : string.Empty;
    }

    private static int IndexOf(string text, string name) =>
        name.Length == 0 ? -1 : $" {text} ".IndexOf($" {name} ", StringComparison.Ordinal);
}
