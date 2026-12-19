using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.MediaGeneration.Models;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>
/// Nhận ra các nhân vật có tên trong chữ của truyện: "Đom Đóm Bạc" là một nhân vật, từ chỉ viết hoa vì đứng đầu câu thì không tính.
/// Chỉ dựa vào chữ truyện (không dùng ô Nhân vật) để mọi nơi lập kế hoạch tương tác ra cùng kết quả, kể cả truyện tự viết.
/// </summary>
public static class StoryCharacterNames
{
    // Từ mở câu hoặc xưng hô hay viết hoa nhưng không phải tên.
    internal static readonly string[] SentenceWords = ["Một", "Ngày", "Hôm", "Sáng", "Chiều", "Tối", "Sau", "Khi", "Rồi", "Và", "Nhưng",
        "Cuối", "Trong", "Ngoài", "Bỗng", "Đó", "Đoạn", "Ai", "Con", "Các", "Có", "Không", "Cả", "Mọi", "Chúng", "Nó",
        "Bên", "Dưới", "Trên", "Chú", "Bạn", "Cậu", "Cô", "Bác", "Đến", "Bé", "Thế", "Từ", "Mỗi", "Vì", "Vừa", "Thật", "Cùng", "Tất", "Những",
        "The", "An", "It", "They", "He", "She", "We", "Then", "Once", "One", "In", "At", "On", "There", "But", "That", "This"];

    // Từ đứng ngay trước một địa danh hoặc dịp lễ ("hồ Sen", "thành phố Huế", "lễ Vu Lan").
    private static readonly HashSet<string> PlaceWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "làng", "hồ", "sông", "núi", "rừng", "phố", "tỉnh", "đảo", "trường", "quốc", "xứ", "đồi", "suối", "biển", "chợ", "hội", "tết", "lễ",
        "đường", "nước", "miền", "vùng", "xóm", "bản", "lũng", "tinh", "tháng", "mùa"
    };
    private static readonly HashSet<string> KnownPlaces = new(StringComparer.OrdinalIgnoreCase) { "Việt Nam", "Hà Nội", "Trung Thu" };

    // Không thêm vào SentenceWords: danh sách đó còn quyết định cách chia vùng của các truyện đã tạo.
    private static readonly HashSet<string> NotNames = new(StringComparer.Ordinal)
        { "Họ", "Tiếng", "Cháu", "Mình", "Em", "Anh", "Chị", "Ông", "Bà", "Mẹ", "Bố", "Tết" };

    private static readonly Regex CapitalizedRun = new(@"(?<![\p{L}\p{N}])\p{Lu}\p{Ll}+(?: \p{Lu}\p{Ll}+)*(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
    private static readonly Regex WordBefore = new(@"(\p{L}+) $", RegexOptions.CultureInvariant);
    private static readonly Regex JoinedWithName = new(@"\G(?:,| và) \p{Lu}\p{Ll}", RegexOptions.CultureInvariant);

    /// <summary>Mỗi phần tử là một nhân vật, gồm tên đầy đủ nhất và các cách gọi ngắn hơn ("Cú Mèo Đêm", "Cú Mèo").</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Find(IReadOnlyList<StoryTextBlock> blocks)
    {
        var certain = new HashSet<string>(StringComparer.Ordinal);
        var places = new HashSet<string>(KnownPlaces, StringComparer.Ordinal);
        var openings = new List<string>();
        foreach (var block in blocks)
        foreach (Match match in CapitalizedRun.Matches(block.Text))
        {
            var opensSentence = OpensSentence(block.Text, match.Index);
            var words = match.Value.Split(' ');
            // "Bác Cú Mèo", "Bỗng Mai": bỏ từ xưng hô hoặc từ mở câu đứng trước tên.
            if (words.Length > 1 && SentenceWords.Contains(words[0], StringComparer.Ordinal) && (opensSentence || words[0] != "An"))
                (words, opensSentence) = (words[1..], false);
            // "Đêm Trung thu" là dịp lễ, không phải tên.
            if (words[^1] == "Trung" && block.Text.AsSpan(match.Index + match.Length).StartsWith(" thu")) words = words[..^1];
            var phrase = string.Join(' ', words);
            if (words.Length == 0 || NotNames.Contains(phrase)) continue;
            if (words.Length > 1 && PlaceWords.Contains(words[0]) ||
                !opensSentence && WordBefore.Match(block.Text[..match.Index]) is { Success: true } before && PlaceWords.Contains(before.Groups[1].Value))
                places.Add(phrase);
            else if (opensSentence && !(words.Length == 1 && JoinedWithName.IsMatch(block.Text, match.Index + match.Length)))
            {
                // Chữ mở đầu lời thoại ("Vui quá", "Đi nào") hầu như không phải tên đứng một mình.
                if (words.Length > 1 || match.Index == 0 || !IsQuote(block.Text[match.Index - 1])) openings.Add(phrase);
            }
            else if (words.Length > 1 || phrase == "An" || !SentenceWords.Contains(phrase, StringComparer.Ordinal))
                certain.Add(phrase);
        }
        foreach (var group in openings.GroupBy(x => x, StringComparer.Ordinal))
        {
            var words = group.Key.Split(' ');
            if (words.Length > 1)
            {
                // "Chợt Mai", "Dịp Trung Thu": phần sau đã biết là tên hoặc địa danh thì từ đầu chỉ là từ mở câu.
                var rest = string.Join(' ', words[1..]);
                if (!certain.Contains(rest) && !places.Contains(rest)) certain.Add(group.Key);
            }
            // Tên một chữ chỉ đứng đầu câu: phải lặp lại nhiều và không bao giờ viết thường ("Đôi", "Cháu" thì có).
            else if (group.Count() >= 3 && !SentenceWords.Contains(group.Key, StringComparer.Ordinal) &&
                !blocks.Any(b => Regex.IsMatch(b.Text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(group.Key.ToLowerInvariant())}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant)))
                certain.Add(group.Key);
        }
        var characters = new List<List<string>>();
        foreach (var name in certain.Where(x => !places.Contains(x)).OrderByDescending(x => x.Length).ThenBy(x => x, StringComparer.Ordinal))
        {
            if (characters.FirstOrDefault(x => $" {x[0]} ".Contains($" {name} ", StringComparison.Ordinal)) is { } known) known.Add(name);
            else characters.Add([name]);
        }
        return characters;
    }

    // Phân biệt hoa thường: "Bạc" là tên còn "màu bạc" thì không.
    public static bool AppearsIn(IReadOnlyList<string> character, string text) =>
        character.Any(name => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant));

    /// <summary>Số cặp nhân vật từng cùng có mặt trong một đoạn.</summary>
    public static int PairsTogether(IReadOnlyList<IReadOnlyList<string>> characters, IReadOnlyList<StoryTextBlock> blocks, int minimumBlocks = 1) =>
        characters.SelectMany((a, i) => characters.Skip(i + 1).Select(b => (a, b)))
            .Count(pair => blocks.Count(block => AppearsIn(pair.a, block.Text) && AppearsIn(pair.b, block.Text)) >= minimumBlocks);

    private static bool IsQuote(char c) => c is '"' or '“' or '”' or '\'' or '‘' or '’';

    private static bool OpensSentence(string text, int index)
    {
        var at = index - 1;
        if (at >= 0 && IsQuote(text[at])) return true;
        while (at >= 0 && text[at] is ' ' or '\t' or '(') at--;
        return at < 0 || text[at] is '\n' or '\r' or '.' or '!' or '?' or '…' or ':' or ';' or '-' or '–' or '—' or '"' or '“' or '”';
    }
}
