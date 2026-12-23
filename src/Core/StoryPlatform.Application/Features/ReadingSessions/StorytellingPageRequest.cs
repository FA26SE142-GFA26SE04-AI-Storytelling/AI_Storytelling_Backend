using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Trang bé đang đứng và trang bé vừa nghe gần nhất (đếm từ 1).</summary>
/// <param name="Last">Trang cuối của truyện; 0 = không biết.</param>
/// <param name="Next">Trang kế tiếp khi bé đã được mở trang đó; 0 = chưa tới, "đoạn sau" vẫn là hỏi trước.</param>
/// <param name="LeftOff">Trang đang nghe dở lúc bé xin quay lại đoạn trước; 0 = không có.</param>
public sealed record StorytellingPagePosition(int Current, int JustHeard, int Last = 0, int Next = 0, int LeftOff = 0, int Asked = 0);

/// <summary>
/// Đọc số đoạn bé xin nghe ("nghe lại đoạn 1 đoạn 2", "trang một và ba", "từ đoạn 1 đến đoạn 3"). Nhận cả chữ số lẫn số bằng
/// chữ vì bộ nhận dạng trả về cả hai kiểu. Chỉ đọc số; được nghe đoạn đó hay không do nơi gọi quyết định.
/// </summary>
public static partial class StorytellingPageRequest
{
    private const int MaxPages = 20;

    public static readonly IReadOnlyList<string> Nouns = ["đoạn", "trang", "cảnh", "phần"];
    private static readonly HashSet<string> Ordinals = ["số", "thứ"];
    private static readonly HashSet<string> Connectives = ["và", "với", "rồi", "cùng", "xong"];
    private static readonly HashSet<string> RangeWords = ["đến", "tới"];
    /// <summary>"một lần nữa", "một chút": số đếm, không phải số đoạn.</summary>
    private static readonly HashSet<string> CountedWords = ["lần", "chút", "tí", "xíu", "lúc", "lát", "phút"];

    private static readonly Dictionary<string, int> Units = new()
    {
        ["một"] = 1, ["mốt"] = 1, ["hai"] = 2, ["ba"] = 3, ["bốn"] = 4, ["tư"] = 4, ["năm"] = 5, ["lăm"] = 5,
        ["sáu"] = 6, ["bảy"] = 7, ["bẩy"] = 7, ["tám"] = 8, ["chín"] = 9
    };

    /// <param name="normalized">Câu đã qua <c>StorytellingIntentResolver.NormalizeText</c>.</param>
    /// <returns>Các số đoạn theo thứ tự bé nói, không lặp; rỗng khi bé không nêu số.</returns>
    public static IReadOnlyList<int> Parse(string? normalized)
    {
        var words = (normalized ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pages = new List<int>();
        var expecting = false;
        var range = false;
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (Nouns.Contains(word)) { expecting = true; continue; }
            if (expecting && Ordinals.Contains(word)) continue;
            if (word == "đầu" && i > 0 && Nouns.Contains(words[i - 1])) { pages.Add(1); continue; }
            if (expecting && ReadNumber(words, i) is { Length: > 0 } number
                && !(i + number.Length < words.Length && CountedWords.Contains(words[i + number.Length])))
            {
                if (range && pages.Count > 0 && number.Value > pages[^1])
                    pages.AddRange(Enumerable.Range(pages[^1] + 1, number.Value - pages[^1]));
                else
                    pages.Add(number.Value);
                range = false;
                i += number.Length - 1;
                continue;
            }
            if (pages.Count > 0 && RangeWords.Contains(word)) { expecting = range = true; continue; }
            if (pages.Count > 0 && Connectives.Contains(word)) { expecting = true; continue; }
            expecting = range = false;
        }

        return pages.Distinct().Take(MaxPages).ToArray();
    }

    /// <summary>Số từ 1 đến 99 bắt đầu tại <paramref name="start"/> và số chữ nó chiếm; không phải số thì độ dài 0.</summary>
    private static (int Value, int Length) ReadNumber(string[] words, int start)
    {
        var word = words[start];
        if (word.Length <= 2 && word.All(char.IsAsciiDigit)) return int.Parse(word) is var digits and > 0 ? (digits, 1) : (0, 0);
        int? next = start + 1 < words.Length && Units.TryGetValue(words[start + 1], out var unit) ? unit : null;
        if (word == "mười") return next is { } ones ? (10 + ones, 2) : (10, 1);
        if (!Units.TryGetValue(word, out var value)) return (0, 0);
        if (start + 1 >= words.Length || words[start + 1] != "mươi") return (value, 1);
        return start + 2 < words.Length && Units.TryGetValue(words[start + 2], out var tail) ? (value * 10 + tail, 3) : (value * 10, 2);
    }

    /// <summary>Lời gọi, lời xin đứng trước yêu cầu.</summary>
    private static readonly HashSet<string> AskingWords =
    [
        "cô", "chú", "bạn", "người", "ơi", "ạ", "à", "ừ", "dạ", "vâng", "con", "em", "cháu", "mình", "tớ", "tôi", "tale", "muốn", "xin",
        "cho", "hãy", "làm", "ơn", "giúp", "nhờ", "giờ", "bây", "thì", "vậy", "thế", "rồi", "xong"
    ];
    private static readonly HashSet<string> MovingWords =
    [
        "chuyển", "đi", "tới", "đến", "qua", "sang", "về", "lại", "quay", "trở", "lùi", "lên", "xuống", "vào", "nhảy", "tua", "lật", "giở",
        "đưa", "dẫn", "mở", "bật", "phát", "xem", "coi", "nghe", "kể", "đọc", "tiếp", "từ"
    ];
    private static readonly HashSet<string> ClosingWords =
    [
        "đi", "nhé", "nha", "nhá", "ạ", "à", "với", "giúp", "cho", "con", "em", "cháu", "mình", "tớ", "tôi", "luôn", "ngay", "nào", "thôi", "cái",
        "được", "không", "một", "lần", "nữa", "tiên"
    ];

    /// <summary>
    /// Cả câu chỉ là xin tới một đoạn, dù dùng động từ nào ("chuyển tới đoạn 9 giúp em"). Còn chữ khác thì bé đang hỏi hoặc đang
    /// kể ("đến đoạn 9 bạn cua khóc"), không phải xin chuyển.
    /// </summary>
    /// <param name="normalized">Câu đã qua <see cref="NamePages(string, StorytellingPagePosition)"/>.</param>
    /// <param name="needsVerb">Không nhận câu chỉ nêu số đoạn ("đoạn 9").</param>
    public static bool IsMove(string normalized, bool needsVerb = false)
    {
        var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var noun = Array.FindIndex(words, Nouns.Contains);
        if (noun < 0 || Parse(normalized).Count == 0 || Connectives.Contains(words[^1]) && !ClosingWords.Contains(words[^1])) return false;
        var before = words[..noun];
        return before.All(word => AskingWords.Contains(word) || MovingWords.Contains(word))
               && (!needsVerb || before.Any(MovingWords.Contains))
               && words[noun..].All(word => Nouns.Contains(word) || Ordinals.Contains(word) || Connectives.Contains(word) || ClosingWords.Contains(word)
                   || MovingWords.Contains(word) || Units.ContainsKey(word) || word is "mười" or "mươi" or "đầu" || word.All(char.IsAsciiDigit));
    }

    private static readonly HashSet<string> AskWords = ["gì", "sao", "ai", "đâu", "mấy", "nào"];

    /// <summary>Có thể là xin chuyển đoạn bằng cách nói lạ. Câu có chữ hỏi thì không; "qua đó nào" thì chữ cuối chỉ là giục.</summary>
    public static bool MayBeMove(string? text)
    {
        var words = StorytellingIntentResolver.NormalizeText(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return !words.Where((word, i) => AskWords.Contains(word) && !(word == "nào" && i == words.Length - 1)).Any();
    }

    private static readonly HashSet<string> SeveralWords = ["các", "những", "mấy"];
    private static readonly HashSet<string> JustWords = ["rồi", "nghe", "kể", "đọc", "xong", "nãy", "qua"];
    /// <summary>"Đoạn vừa kể gì": "kể" thuộc về câu hỏi, không thuộc tên đoạn.</summary>
    private static readonly HashSet<string> AboutWords = ["gì", "về", "những", "cái", "chuyện", "điều", "ra"];
    private static readonly HashSet<string> QuestionWords = ["gì", "sao", "nào", "dung", "tắt"];

    /// <summary>
    /// Đổi "đoạn trước", "đoạn vừa nghe", "đoạn cuối", "chỗ lúc nãy" thành số đoạn bé thấy trên màn, để mọi bước sau hiểu như khi
    /// bé nói số. Nhiều đoạn ("các đoạn trước") thì xin nghe lại là cả dãy từ đoạn đầu, hỏi nội dung là hỏi phần truyện đã nghe.
    /// </summary>
    public static string NamePages(string normalized, StorytellingPagePosition at)
    {
        var words = CallThemSections(normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        for (var pass = 0; pass < MaxNamedAtOnce && FindPages(words, at) is var (start, length, named); pass++)
            words = [.. words[..start], .. named, .. words[(start + length)..]];
        return string.Join(' ', words);
    }

    /// <summary>"Đoạn này khác gì đoạn trước": một câu có thể gọi tên vài đoạn.</summary>
    private const int MaxNamedAtOnce = 3;

    private static readonly HashSet<string> PlaceWords = ["đầu", "cuối", "trước", "sau", "tiếp", "kế", "này", "vừa", "đang", "đó", "đấy", "ấy"];

    /// <summary>"Khúc hai", "khúc cuối" cũng là đoạn; "khúc gỗ" thì không.</summary>
    private static string[] CallThemSections(string[] words) =>
        [.. words.Select((word, i) => word == "khúc" && i + 1 < words.Length
            && (PlaceWords.Contains(words[i + 1]) || Ordinals.Contains(words[i + 1]) || ReadNumber(words, i + 1).Length > 0) ? "đoạn" : word)];

    /// <summary>Như trên cho chữ có độ tin cậy: số đoạn lấy độ tin cậy thấp nhất của các chữ nó thay.</summary>
    public static IReadOnlyList<RecognizedWord> NamePages(IReadOnlyList<RecognizedWord> words, StorytellingPagePosition at)
    {
        var heard = words.Select(word => StorytellingIntentResolver.NormalizeText(word.Text)).ToArray();
        var plain = CallThemSections(heard);
        if (!plain.SequenceEqual(heard)) words = [.. words.Select((word, i) => plain[i] == heard[i] ? word : word with { Text = plain[i] })];
        for (var pass = 0; pass < MaxNamedAtOnce && FindPages(plain, at) is var (start, length, named); pass++)
        {
            var confidence = words.Skip(start).Take(length).Any(word => word.Confidence is null)
                ? null : words.Skip(start).Take(length).Min(word => word.Confidence);
            words = [.. words.Take(start), .. named.Select(word => new RecognizedWord(word, confidence)), .. words.Skip(start + length)];
            plain = [.. plain[..start], .. named, .. plain[(start + length)..]];
        }

        return words;
    }

    /// <summary>"Lúc nãy chuyện gì xảy ra": hỏi đoạn vừa nghe, không phải đoạn đầu truyện.</summary>
    [GeneratedRegex(@"^(?:(?:tale|ơi|vậy|thế|thì|à|ừ|cho|em|con|mình|hỏi) )*(?:"
        + @"(?:lúc nãy|hồi nãy|khi nãy|ban nãy|vừa nãy|vừa rồi) (?:(?:tale|mình|đã|có|vừa|truyện|chuyện) )*(?:(?:chuyện|điều|việc) gì(?: (?:đã|vừa))? (?:xảy ra|diễn ra)|(?:xảy ra|diễn ra|kể|nói|có)(?: (?:về|chuyện|điều|cái|những))* gì)"
        + @"|(?:có )?(?:chuyện|điều|việc) gì(?: (?:đã|vừa))? (?:xảy ra|diễn ra) (?:lúc nãy|hồi nãy|khi nãy|ban nãy|vừa nãy|vừa rồi)"
        + @")(?: (?:vậy|thế|nhỉ|ạ|đấy|đó))*$", RegexOptions.CultureInvariant)]
    private static partial Regex JustNow();

    private static readonly HashSet<string> BeforeAPlace = ["về", "lại", "tới", "đến", "sang", "qua", "tiếp", "từ"];
    private static readonly string[][] LeftOffPhrases = Phrases(
        "đang nghe dở", "đang kể dở", "đang nghe", "đang kể", "nghe dở", "đang dở", "dở", "lúc nãy", "khi nãy", "ban nãy", "hồi nãy", "cũ");
    private static readonly string[][] LastPhrases = Phrases(
        "cuối cùng của câu chuyện", "cuối của câu chuyện", "cuối của truyện", "cuối câu chuyện", "cuối truyện", "cuối cùng", "cuối");
    private static readonly string[][] NextPhrases = Phrases("sau đó", "sau nữa", "sau", "tiếp theo", "kế tiếp", "tiếp", "kế");

    /// <summary>Cụm dài đứng trước để được chọn trước.</summary>
    private static string[][] Phrases(params string[] texts) => [.. texts.Select(text => text.Split(' '))];

    private static int Longest(string[] words, int start, string[][] phrases) =>
        phrases.FirstOrDefault(phrase => words.AsSpan(Math.Min(start, words.Length)).StartsWith(phrase))?.Length ?? 0;

    private static (int Start, int Length, string[] Named)? FindPages(string[] words, StorytellingPagePosition at)
    {
        string At(int index) => index >= 0 && index < words.Length ? words[index] : string.Empty;
        if (JustNow().IsMatch(string.Join(' ', words))) return (0, words.Length, ["đoạn", $"{Math.Max(1, at.JustHeard)}", "kể", "chuyện", "gì"]);
        for (var i = 0; i < words.Length; i++)
        {
            if (at.LeftOff > 0 && (Nouns.Contains(words[i]) || words[i] == "chỗ") && BeforeAPlace.Contains(At(i - 1))
                && Longest(words, i + 1, LeftOffPhrases) is > 0 and var left && words[(i + 1 + left)..].All(ClosingWords.Contains))
                return (i, 1 + left, ["đoạn", $"{at.LeftOff}"]);
            if (!Nouns.Contains(words[i])) continue;
            if (!SeveralWords.Contains(At(i - 1)))
            {
                if (at.Asked > 0 && At(i + 1) is "đó" or "đấy" or "ấy") return (i, 2, [words[i], $"{at.Asked}"]);
                // Chỉ đổi khi câu còn nêu một đoạn khác; đứng một mình thì "đoạn này" vẫn luôn là đoạn đang nghe.
                if (At(i + 1) == "này" && Parse(string.Join(' ', words)).Count > 0) return (i, 2, [words[i], $"{at.Current}"]);
                if (at.Last > 0 && Longest(words, i + 1, LastPhrases) is > 0 and var final) return (i, 1 + final, [words[i], $"{at.Last}"]);
                // "Đoạn sau khi thỏ ngủ" là mốc trong truyện, không phải đoạn kế tiếp.
                if (at.Next > 0 && Longest(words, i + 1, NextPhrases) is > 0 and var next && At(i + 1 + next) is not ("khi" or "lúc"))
                    return (i, 1 + next, [words[i], $"{at.Next}"]);
            }
            var several = SeveralWords.Contains(At(i - 1));
            int end, last;
            // "Đoạn trước khi thỏ ngủ" là mốc trong truyện, không phải đoạn liền trước.
            if (At(i + 1) == "trước" && At(i + 2) is not ("khi" or "lúc" or "mắt" or "mặt"))
                (end, last) = (At(i + 2) is "đó" or "đấy" or "kia" ? i + 3 : i + 2, at.Current - 1);
            else if (At(i + 1) == "vừa" && JustWords.Contains(At(i + 2)))
                (end, last) = (At(i + 2) is "kể" or "đọc" && AboutWords.Contains(At(i + 3)) ? i + 2 : i + 3, at.JustHeard);
            else if (several && At(i + 1) == "đã" && At(i + 2) is "nghe" or "kể" or "đọc")
                (end, last) = (i + 3, at.JustHeard);
            else continue;

            last = Math.Max(1, last);
            if (several && words.Any(QuestionWords.Contains)) return (i - 1, end - i + 1, ["câu", "chuyện", "này"]);
            var count = several ? last : i > 0 && ReadNumber(words, i - 1) is { Length: 1 } said ? Math.Min(said.Value, last) : 0;
            var start = count > 0 ? i - 1 : i;
            string[] named = count > 1
                ? [words[i], $"{last - count + 1}", "đến", words[i], $"{last}"] : [words[i], $"{last}"];
            return (start, end - start, named);
        }

        return null;
    }
}
