using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Đọc cách bé đặt câu hỏi (đã chuẩn hoá): nhiều ý trong một câu, "bạn ấy", giả định, hỏi lại, hỏi trống không, hỏi ngoài đời.
/// Chỉ đọc chữ, không tra truyện.
/// </summary>
public static partial class StorytellingChildQuestion
{
    private const string Pronouns = "(?:(?:bạn|cậu|cô|chú|bác|ông|bà|anh|chị|em) (?:ấy|đó|kia)|nó)";
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    /// <summary>Chữ chỉ trỏ: bỏ đi mà không còn gì thì câu hỏi chưa đủ rõ.</summary>
    private static readonly HashSet<string> Pointing = new(StringComparer.Ordinal) { "cái", "điều", "chuyện", "chỗ", "thứ", "việc", "ấy", "tale", "ơi" };

    [GeneratedRegex(@"\b" + Pronouns + @"\b", Options)]
    private static partial Regex Pronoun();

    [GeneratedRegex(@"\b(?:gì|sao|ai|đâu|nào|mấy|bao nhiêu)\b|\bcó .+ không$", Options)]
    private static partial Regex Asks();

    [GeneratedRegex(@"^(?:(?:tale|ơi|thế|vậy|nhưng|mà|con hỏi|em hỏi) )*(?:nếu|giả sử|lỡ như|nhỡ)\b", Options)]
    private static partial Regex WhatIf();

    [GeneratedRegex(@"\bngoài đời\b|\btrong thực tế\b|\bở ngoài (?:thật|thực tế)\b", Options)]
    private static partial Regex RealWorld();

    [GeneratedRegex(@"^(?:(?:con|em|mình|vẫn|tale|ơi) )*(?:(?:chưa|không) hiểu|(?:giải thích|nói|kể) (?:lại )?(?:cho (?:con|em) )?(?:lại|(?:dễ hiểu|rõ|đơn giản) hơn|cho dễ hiểu))(?: (?:hơn|lắm|đi|nhé|ạ|với|giúp|con|em|gì|cả))*$", Options)]
    private static partial Regex ExplainAgain();

    [GeneratedRegex(@"^(?:(?:tale|ơi|thế|vậy) )*(?:đã có |có )?(?:chuyện|điều|việc) gì (?:đã |đang |vừa )?(?:xảy ra|xảy đến)(?: (?:với|cho) (?<who>.+))?$", Options)]
    private static partial Regex Happened();

    /// <summary>"Chuyện gì xảy ra với Đom Đóm Bạc": tên được hỏi, rỗng khi không nêu ai, null khi câu hỏi nêu thêm điều khác.</summary>
    public static string? WhatHappenedTo(string question) =>
        Happened().Match(question) is { Success: true } match ? match.Groups["who"].Value : null;

    public static bool HasPronoun(string question) => Pronoun().IsMatch(question);
    public static string WithName(string question, string normalizedName) => Pronoun().Replace(question, normalizedName);
    public static bool IsWhatIf(string question) => WhatIf().IsMatch(question);
    public static bool IsAboutRealWorld(string question) => RealWorld().IsMatch(question);
    public static bool AsksToExplainAgain(string question) => ExplainAgain().IsMatch(question);

    /// <summary>"Cái đó là gì", "tại sao vậy": không có tên, việc hay vật nào để tìm câu trả lời.</summary>
    public static bool HasNothingToLookUp(string question) =>
        Asks().IsMatch(question) && StorytellingResponseBankMatcher.ContentTokens(question).All(Pointing.Contains);

    /// <summary>
    /// "Thỏ làm gì và vì sao bạn ấy làm thế" là hai câu hỏi; "Thỏ và Sóc sống ở đâu" chỉ là một vì vế đầu chưa hỏi gì.
    /// </summary>
    public static IReadOnlyList<string> Parts(string question)
    {
        var parts = new List<string>();
        var pending = string.Empty;
        foreach (var piece in question.Split(" và ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            pending = pending.Length == 0 ? piece : $"{pending} và {piece}";
            if (!Asks().IsMatch(pending)) continue;
            parts.Add(pending);
            pending = string.Empty;
        }

        if (pending.Length == 0) return parts;
        if (parts.Count == 0) return [pending];
        parts[^1] = $"{parts[^1]} và {pending}";
        return parts;
    }
}
