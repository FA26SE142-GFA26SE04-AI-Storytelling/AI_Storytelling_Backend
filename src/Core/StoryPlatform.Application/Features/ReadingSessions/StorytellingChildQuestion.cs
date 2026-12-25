using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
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

    /// <summary>"Sao bạn lại nói chỉ có hai", "bạn trả lời sai rồi": bé nói về câu Tale vừa đáp, không hỏi nguyên nhân trong truyện.</summary>
    [GeneratedRegex(@"\b(?:bạn|tale|người kể)(?: (?:lại|chỉ|vừa|đã|cứ|toàn|nãy|giờ|mới|đang|có))* (?:nói|bảo|trả lời|đáp|kể|đếm)\b(?=.*\b(?:sai|nhầm|thiếu|chưa đủ|không đủ|chưa đúng|không đúng)\b)"
        + @"|\bsao(?: \S+)? (?:bạn|tale|người kể)(?: (?:lại|chỉ|vừa|đã|cứ|toàn|nãy|giờ|mới|đang))* (?:nói|bảo|trả lời|đáp|kể|đếm)\b"
        + @"|^(?:(?:à|ơ|ủa|mà|tale|ơi) )*(?:sai|nhầm|thiếu|không đúng|chưa đúng|chưa đủ|không phải) rồi\b", Options)]
    private static partial Regex Doubts();

    public static bool DoubtsTheReply(string? said) => Doubts().IsMatch(StorytellingIntentResolver.NormalizeText(said));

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

    [GeneratedRegex(@"\b(?:điều|việc|hành động|chuyện|chi tiết) (?:đó|ấy|này)\b|\bnhư (?:vậy|thế)\b|\b(?:chưa|không) hiểu\b|\bcách khác\b", Options)]
    private static partial Regex PointsAtTheLastAnswer();

    /// <summary>"Giải thích rõ hơn đi" không nêu điều gì khác thì cũng là xin giảng lại lời đáp vừa rồi.</summary>
    [GeneratedRegex(@"\b(?:chưa|không) hiểu\b|\bcách khác\b|\bdễ hiểu hơn\b"
        + @"|\b(?:(?:rõ|kỹ|chi tiết|cụ thể) hơn|giải thích thêm)(?: (?:đi|nhé|nha|ạ|nữa|một|chút|được không|cho (?:em|con|mình)))*$", Options)]
    private static partial Regex Puzzled();

    [GeneratedRegex(@"\b(?:chi tiết|câu|chỗ|điều) (?:nào|gì)\b.*\b(?:điều|chuyện|việc) (?:đó|ấy|này)\b|\bsao (?:(?:em|con|mình|tale) )?biết (?:thế|vậy|điều đó)\b|^(?:(?:thế|vậy|mà|vì|tại|làm) )*sao (?:(?:em|con|mình|tale) )?biết(?: được)?$", Options)]
    private static partial Regex Proof();

    /// <summary>Bé chưa hiểu lời đáp vừa rồi. Câu tự nêu điều cần hiểu ("vì sao nhân vật quyết định…") thì không tính.</summary>
    public static bool DidNotFollow(string question) =>
        Puzzled().IsMatch(question) && !Regex.IsMatch(question, @"\b(?:vì|tại) sao\b", Options);

    /// <summary>Bé hỏi căn cứ của lời đáp vừa rồi: "chi tiết nào cho thấy điều đó".</summary>
    public static bool AsksForProof(string question) => Proof().IsMatch(question);

    /// <summary>
    /// Câu nối tiếp câu trước ("bạn ấy", "điều đó", "con chưa hiểu"). Có "nhân vật" thì "bạn ấy" chỉ ngay nhân vật trong câu này.
    /// </summary>
    public static bool PointsBack(string question) => !StorytellingIntentResolver.ContainsPhrase(question, "nhân vật")
        && (HasPronoun(question) || PointsAtTheLastAnswer().IsMatch(question));

    private static readonly string[] StoryWords = ["nhân vật", "câu chuyện", "truyện", "đoạn"];

    /// <summary>Câu hỏi nhắc tới truyện hoặc một nhân vật đã nghe, dù điều được hỏi không có trong truyện.</summary>
    public static bool IsAboutTheStory(string question, IReadOnlyList<GroundedSentenceInput> heard)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(question);
        return HasPronoun(normalized) || StoryWords.Any(word => StorytellingIntentResolver.ContainsPhrase(normalized, word))
            || StorytellingStoryWords.NamesIn(heard.Select(sentence => sentence.Text)).Select(StorytellingIntentResolver.NormalizeText)
                // "Mẹ ngựa vằn" là hỏi về Ngựa Vằn Nhỏ: người nghe hay gọi tắt.
                .Any(name => StorytellingIntentResolver.ContainsPhrase(normalized, name)
                    || name.Split(' ') is { Length: > 2 } words && StorytellingIntentResolver.ContainsPhrase(normalized, $"{words[0]} {words[1]}"));
    }

    private static readonly string[] MeaningEndings = [" nghĩa là gì", " có nghĩa là gì", " là cái gì", " là gì"];

    /// <summary>"Cỏ dại là gì" khi truyện có nhắc tới cỏ dại: hỏi nghĩa một chữ vừa nghe, không phải hỏi chuyện khác.</summary>
    public static bool AsksWhatAHeardThingIs(string question, IReadOnlyList<GroundedSentenceInput> heard)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(question);
        if (MeaningEndings.FirstOrDefault(ending => normalized.EndsWith(ending, StringComparison.Ordinal)) is not { } asked) return false;
        var thing = normalized[..^asked.Length].Trim();
        // "Lọ bong bóng mây" trong truyện là "lọ thổi bong bóng mây thần kỳ": người nghe hay gọi tắt.
        return thing.Length > 0 && heard.Any(sentence =>
            StorytellingIntentResolver.NormalizeText(sentence.Text).Split(' ').ToHashSet(StringComparer.Ordinal).IsSupersetOf(thing.Split(' ')));
    }

    private static readonly string[] DayWords = ["hôm nay", "ngày mai", "thời tiết", "trời"];

    /// <summary>"Hôm nay là ngày gì" là hỏi về truyện khi truyện có kể "hôm nay là sinh nhật bà".</summary>
    public static bool AsksOfTheStoryDay(string question, string normalizedHeard) => DayWords.Any(word =>
        StorytellingIntentResolver.ContainsPhrase(question, word) && StorytellingIntentResolver.ContainsPhrase(normalizedHeard, word));

    public static bool AsksYesOrNo(string question) =>
        StorytellingIntentResolver.NormalizeText(question).Split(' ')[^1] is "không" or "chưa";

    public static bool AsksWhatComesNext(string question) =>
        StorytellingIntentResolver.ContainsPhrase(StorytellingIntentResolver.NormalizeText(question), "sẽ");

    /// <summary>Bé hỏi chuyện sắp tới ("bạn ấy sẽ trả lại chứ") mà lời đáp nói một việc "sẽ" xảy ra truyện chưa kể.</summary>
    public static bool GuessesWhatComesNext(string question, string? answer, IReadOnlyList<GroundedSentenceInput> heard)
    {
        if (!AsksWhatComesNext(question)) return false;
        var told = StorytellingIntentResolver.NormalizeText(string.Join(' ', heard.Select(sentence => sentence.Text)));
        return Will().Matches(StorytellingIntentResolver.NormalizeText(answer ?? string.Empty))
            .Any(match => !StorytellingIntentResolver.ContainsPhrase(told, match.Value));
    }

    [GeneratedRegex(@"\bsẽ \p{L}+", Options)]
    private static partial Regex Will();

    public static bool HasPronoun(string question) => Pronoun().IsMatch(question);
    public static string WithName(string question, string normalizedName) => Pronoun().Replace(question, normalizedName);
    /// <summary>Như trên, nhưng "bác ấy" không thể là Bướm Xanh: lối gọi không hợp với tên thì giữ nguyên lời bé.</summary>
    public static string WithFittingName(string question, string normalizedName) => Pronoun().Replace(question, match =>
        match.Value.Split(' ')[0] is "bạn" or "cậu" or "em" or "nó" || StorytellingIntentResolver.ContainsPhrase(normalizedName, match.Value.Split(' ')[0])
            ? normalizedName : match.Value);
    [GeneratedRegex(@"\s+(?:thì|sao|(?:chuyện|điều|việc) gì)\b.*$", Options)]
    private static partial Regex WhatThen();

    [GeneratedRegex(@"^(?:là )?(?:con|em|cháu|mình|tớ|tôi)\b(?! \w+ (?:ấy|đó|kia))", Options)]
    private static partial Regex AboutTheChild();

    /// <summary>
    /// "Nếu Gấu không tặng cà rốt thì sao" → hỏi truyện đã kể gì về việc Gấu tặng cà rốt. Null khi bé giả định về chính mình: truyện
    /// không có việc nào để kể.
    /// </summary>
    public static string? DeedSupposed(string question)
    {
        var supposed = WhatThen().Replace(WhatIf().Replace(question, string.Empty).Trim(), string.Empty).Trim();
        if (supposed.Length == 0 || AboutTheChild().IsMatch(supposed)) return null;
        return $"trong truyện đã kể gì về việc {string.Join(' ', supposed.Split(' ').Where(word => word is not ("không" or "chẳng")))}";
    }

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
