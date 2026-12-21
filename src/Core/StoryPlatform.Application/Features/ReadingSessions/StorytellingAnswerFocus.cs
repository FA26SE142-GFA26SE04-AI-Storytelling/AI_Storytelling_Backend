using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Bé hỏi điều gì (hành động, nguyên nhân, cảm xúc…), đọc từ chữ để hỏi. Một câu có thể hỏi nhiều điều. Dùng để AI trả lời đúng
/// trọng tâm và để biết hai câu hỏi liền nhau có hỏi hai điều khác nhau không.
/// </summary>
public static class StorytellingAnswerFocus
{
    public const string Summary = "SUMMARY";
    public const string Action = "ACTION";
    public const string Reason = "REASON";
    public const string Emotion = "EMOTION";
    public const string Character = "CHARACTER";
    public const string Relationship = "RELATIONSHIP";
    public const string Consequence = "CONSEQUENCE";
    public const string Lesson = "LESSON";
    public const string Hypothetical = "HYPOTHETICAL";

    private static readonly string[] FeelsHow = [" thấy sao", " thấy thế nào", " thấy ra sao"];
    private const double SameAnswerRatio = 0.8;

    private static readonly (string Focus, string[] Markers)[] Rules =
    [
        (Summary, ["nội dung", "kể gì", "kể về gì", "nói về gì", "kể về cái gì", "tóm tắt"]),
        (Action, ["làm gì", "làm những gì", "hoạt động", "hành động", "việc làm"]),
        (Reason, ["vì sao", "tại sao", "sao lại", "nguyên nhân", "lý do", "do đâu"]),
        (Emotion, ["cảm xúc", "tâm trạng", "cảm giác", "cảm thấy", "buồn không", "vui không", "sợ không", "lo không", "lo lắng không", "giận không"]),
        (Character, ["là ai"]),
        (Relationship, ["thân nhau", "thân không", "quan hệ", "gì của nhau", "quý nhau", "thương nhau", "yêu quý", "bạn của nhau", "chơi với nhau", "bạn tốt"]),
        (Consequence, ["dẫn đến", "kết quả", "hậu quả", "chuyện gì xảy ra", "điều gì xảy ra", "sau đó", "rồi sao"]),
        (Lesson, ["bài học", "ý nghĩa", "thông điệp", "học được gì", "học được điều gì", "truyện dạy", "chuyện dạy"])
    ];

    public static IReadOnlyList<string> Of(string? question)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(question);
        if (StorytellingChildQuestion.IsWhatIf(normalized)) return [Hypothetical];
        return Rules.Where(rule => rule.Markers.Any(marker => StorytellingIntentResolver.ContainsPhrase(normalized, marker))
                || (rule.Focus == Reason && StorytellingQuestionKinds.AsksWhyWithBareSao(normalized))
                || (rule.Focus == Emotion && FeelsHow.Any(ending => normalized.EndsWith(ending, StringComparison.Ordinal) || normalized.Contains(ending + " khi ", StringComparison.Ordinal))))
            .Select(rule => rule.Focus).ToArray();
    }

    /// <summary>
    /// Câu vừa soạn gần như lặp lại câu trả lời trước dù bé hỏi điều khác. Cùng một điều hỏi lại, hoặc không rõ hỏi gì, thì không
    /// tính: câu trả lời đúng vẫn có thể giống nhau.
    /// </summary>
    public static bool RepeatsForAnotherQuestion(string question, string answer, GroundedConversationTurn? previous)
    {
        if (previous is null) return false;
        var asked = Of(question);
        var askedBefore = Of(previous.ChildUtterance);
        if (asked.Count == 0 || askedBefore.Count == 0 || asked.ToHashSet().SetEquals(askedBefore)) return false;
        var now = Words(answer);
        var before = Words(previous.NarratorReply);
        return now.Count > 0 && before.Count > 0 && (double)now.Intersect(before).Count() / now.Union(before).Count() >= SameAnswerRatio;

        static HashSet<string> Words(string text) =>
            StorytellingGroundedAnswerVerifier.SubstantiveTokens(StorytellingIntentResolver.NormalizeText(text));
    }
}
