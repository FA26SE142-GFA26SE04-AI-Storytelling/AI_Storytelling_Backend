using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Đọc đủ những gì có trong một lời nói: vừa là lệnh phát vừa là câu hỏi, hoặc nhiều câu hỏi. Đây chỉ là danh sách đối chiếu để
/// không rơi mất ý nào; hiểu nghĩa và trả lời là việc của AI.
/// </summary>
public static partial class StorytellingSpokenRequest
{
    private const string Me = "(?:con|em|cháu|mình|tớ|tôi)";

    private const string Link = "(?:rồi|và|xong|sau đó|nhưng|mà|với lại|nhân tiện|tiện thể)";
    private const string Tell = "(?:nói|chỉ|kể|giải thích)";

    /// <summary>Chỗ bắt đầu một ý mới; chữ nối ở lại đầu ý sau để không mất chữ nào.</summary>
    [GeneratedRegex(@" (?=" + Link + @" )(?<!\b" + Link + @" )| (?<!\b(?:" + Link + "|" + Tell + @") )(?=(?:" + Tell + " )?cho " + Me
        + @" (?:biết|hỏi) )| (?<!\b" + Link + " )(?=" + Me + " (?:muốn )?hỏi )", RegexOptions.CultureInvariant)]
    private static partial Regex PartStart();

    [GeneratedRegex("^(?:" + Link + " )+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingLink();

    [GeneratedRegex(@"\b(?:không hỏi|không phải|đâu phải|à không|nhầm|ý (?:con|em|mình|tớ) là)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Correction();

    [GeneratedRegex(@"\b(?:bạn|cậu|bác|chú|cô|anh|chị|ông|bà|bé|con|cái) (?:ấy|đó|này)\b|\b(?:họ|nó)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Pronoun();

    [GeneratedRegex(@"^(?:(?:ở|trong|nội dung) )*(?:đoạn|trang|cảnh|phần) (?:số )?\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyASection();

    /// <summary>"Nghe lại đoạn 1 rồi cho em biết vì sao Thỏ buồn": tách lệnh và câu hỏi. Chỉ có một trong hai thì null.</summary>
    /// <param name="normalized">Câu đã qua <see cref="StorytellingIntentResolver.NormalizeText"/>.</param>
    public static (string Command, string Question)? Split(string normalized)
    {
        List<string> commands = [], questions = [], lead = [];
        List<string>? into = null;
        foreach (var part in PartStart().Split(normalized))
        {
            var bare = LeadingLink().Replace(part, string.Empty);
            if (StorytellingIntentResolver.IsLeadingPlaybackCommand(bare)) into = commands;
            else if (IsQuestion(bare)) into = questions;
            if (into is null) { lead.Add(part); continue; }
            into.AddRange(lead);
            lead.Clear();
            into.Add(part);
        }

        return commands.Count == 0 || questions.Count == 0 ? null : (Text(commands), Text(questions));

        static string Text(List<string> parts) => LeadingLink().Replace(string.Join(' ', parts), string.Empty);
    }

    /// <summary>Lời nói có từ hai câu hỏi trở lên: "truyện tên là gì và vì sao thỏ khóc".</summary>
    public static bool AsksSeveralThings(string normalized) => Parts(normalized).Count(IsQuestion) > 1;

    /// <summary>Câu có thể gồm nhiều ý nên AI phải kê khai từng ý. Câu ngắn một ý thì không cần, để lời đáp tới nhanh.</summary>
    public static bool MayHaveSeveralParts(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > ShortQuestionWords
        || $" {normalized} ".Contains(" và ", StringComparison.Ordinal) || StorytellingAnswerFocus.Of(normalized).Count > 1
        || AsksSeveralThings(normalized);

    private const int ShortQuestionWords = 12;

    /// <summary>Từng vế của lời nói, đã bỏ chữ nối ở đầu.</summary>
    public static IEnumerable<string> Parts(string normalized) =>
        PartStart().Split(normalized).Select(part => LeadingLink().Replace(part, string.Empty));

    private static bool IsQuestion(string part) =>
        StorytellingTopicMatcher.AsksTitle(part) || StorytellingTopicMatcher.AsksProgress(part) || StorytellingAnswerFocus.Of(part).Count > 0 || StorytellingQuestionKinds.Of(part) != StorytellingQuestionKinds.Other
        || StorytellingIntentResolver.IsStoryQuestionText(part);

    /// <summary>
    /// Điều có trong lời bé mà AI không ghi nhận: loại câu hỏi (vì sao, làm gì…) và nhân vật đã gặp. Bé tự sửa lời ("em không hỏi
    /// Thỏ, em hỏi Gấu") thì tên không còn là căn cứ. AI không kê khai các ý thì không kết luận được, coi như đủ. Tên đã có trong
    /// chính lời đáp, hoặc được hỏi tiếp bằng "bạn ấy", "bác ấy", thì không tính là sót; xin tóm tắt thì cả lời đáp là phần tóm tắt nên cũng không xét.
    /// </summary>
    public static IReadOnlyList<string> Missed(
        string question, IReadOnlyList<GroundedQuestionPart>? parts, IReadOnlyList<GroundedSentenceInput> heardSentences, string answer = "")
    {
        if (parts is not { Count: > 0 }) return [];
        var said = StorytellingIntentResolver.NormalizeText(question);
        if (Correction().IsMatch(said)) return [];
        var quotes = parts.Select(part => StorytellingIntentResolver.NormalizeText(part.Quote)).ToArray();
        var told = StorytellingIntentResolver.NormalizeText(answer);
        var names = quotes.Any(quote => Pronoun().IsMatch(quote)) ? [] : heardSentences.SelectMany(sentence => StorytellingGroundedAnswerVerifier.ExtractNames(sentence.Text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(name => StorytellingIntentResolver.NormalizeText(name) is { Length: > 0 } plain
                           && StorytellingIntentResolver.ContainsPhrase(said, plain)
                           && !StorytellingIntentResolver.ContainsPhrase(told, plain)
                           && !quotes.Any(quote => StorytellingIntentResolver.ContainsPhrase(quote, plain)));
        // "Đoạn 1 và đoạn 4 khác nhau chỗ nào" được kê thành "đoạn 1", "đoạn 4": cả câu hỏi đã được xét theo từng đoạn.
        if (quotes.Length > 1 && quotes.All(quote => OnlyASection().IsMatch(quote))) return [.. names];
        return [.. StorytellingAnswerFocus.Of(said).Where(focus => focus != StorytellingAnswerFocus.Summary)
            .Except(quotes.SelectMany(StorytellingAnswerFocus.Of)), .. names];
    }
}
