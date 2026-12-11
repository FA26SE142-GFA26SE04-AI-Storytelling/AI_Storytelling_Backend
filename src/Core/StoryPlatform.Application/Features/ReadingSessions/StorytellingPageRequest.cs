namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Đọc số đoạn bé xin nghe ("nghe lại đoạn 1 đoạn 2", "trang một và ba", "từ đoạn 1 đến đoạn 3"). Nhận cả chữ số lẫn số bằng
/// chữ vì bộ nhận dạng trả về cả hai kiểu. Chỉ đọc số; được nghe đoạn đó hay không do nơi gọi quyết định.
/// </summary>
public static class StorytellingPageRequest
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
}
