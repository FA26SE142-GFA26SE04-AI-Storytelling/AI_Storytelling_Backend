using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Mức bé nhớ truyện khi kể lại. Chỉ để khen và gợi ý, không phải điểm: không có mức "sai" hay "kém".</summary>
public static class StorytellingRetellLevels
{
    public const string Great = "GREAT";
    public const string Good = "GOOD";
    public const string Started = "STARTED";
    /// <summary>Chưa nhận ra đoạn nào của truyện: vẫn cảm ơn và gợi ý đoạn đầu.</summary>
    public const string Listening = "LISTENING";
}

/// <summary>
/// Bé kể lại truyện cho Tale nghe. Lời khen là câu cố định; phần thay đổi chỉ gồm tên nhân vật và tóm tắt đã được duyệt trong
/// gói hội thoại, nên không có câu nào do AI soạn đến tai bé.
/// </summary>
public static class StorytellingRetellPolicy
{
    /// <summary>Khoảng 60 giây WAV 12 kHz; màn đọc dừng ghi ở 55 giây vì nhận dạng đồng bộ chỉ nhận dưới 1 phút.</summary>
    public const int MaxAudioBytes = 1_500_000;
    public const int MaxTranscriptLength = 1500;
    public const double MinWordConfidence = 0.5;
    public const int MaxNamedCharacters = 3;

    public const string StoryNotFinishedMessage = "Mình nghe hết truyện rồi em kể lại nhé.";
    public const string NotHeardText = "Mình chưa nghe rõ. Em kể lại to hơn một chút nhé.";
    /// <summary>Bé kể hoặc nhận xét giữa truyện. Không khẳng định bé kể đúng vì chưa kiểm được.</summary>
    public const string AcknowledgeText = "Cảm ơn em đã kể cho mình nghe. Em nghe truyện chăm chú lắm!";

    private static readonly string[] RequestPhrases =
        ["cho con", "cho em", "cho mình", "kể về", "nói về", "kể lại", "kể thêm", "giải thích", "đọc lại",
            "hãy", "chỉ ra", "cho biết", "so sánh"];
    private static readonly string[] QuestionEndings = ["không", "chưa", "nhỉ", "hả", "à", "sao", "đâu", "chứ"];

    public static string LevelOf(int told, int total) =>
        told <= 0 || total <= 0 ? StorytellingRetellLevels.Listening
        : told >= total * 0.7 ? StorytellingRetellLevels.Great
        : told >= total * 0.35 ? StorytellingRetellLevels.Good
        : StorytellingRetellLevels.Started;

    /// <summary>
    /// Nhận ra đoạn bé đã kể bằng chữ, khi không dùng được AI: chỉ tính các chữ riêng của đoạn (không có ở quá nửa số đoạn),
    /// để tên nhân vật có mặt khắp truyện không làm mọi đoạn đều "đã kể".
    /// </summary>
    public static IReadOnlyList<int> MatchScenes(IReadOnlyList<RetellScene> scenes, string normalizedRetelling)
    {
        var said = StorytellingResponseBankMatcher.ContentTokens(normalizedRetelling).ToHashSet(StringComparer.Ordinal);
        var tokens = scenes.Select(scene =>
            StorytellingResponseBankMatcher.ContentTokens(StorytellingIntentResolver.NormalizeText(scene.Text))).ToList();
        var seenIn = tokens.SelectMany(list => list).GroupBy(token => token, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var common = Math.Max(1, scenes.Count / 2);
        return scenes.Where((_, i) =>
        {
            var own = tokens[i].Where(token => seenIn[token] <= common).ToList();
            return own.Count(said.Contains) >= Math.Clamp((int)Math.Ceiling(own.Count * 0.2), 2, 5);
        }).Select(scene => scene.SceneIndex).ToList();
    }

    /// <param name="hint">Câu đầu của tóm tắt đã duyệt cho đoạn đầu tiên bé chưa kể.</param>
    public static string Compose(string level, string? names, string? hint, bool complete)
    {
        var praise = level switch
        {
            StorytellingRetellLevels.Great when complete => "Em kể hay quá! Em nhớ cả câu chuyện luôn.",
            StorytellingRetellLevels.Great => "Em kể hay quá! Em nhớ gần hết câu chuyện rồi.",
            StorytellingRetellLevels.Good => "Em kể tốt lắm! Em nhớ được nhiều đoạn rồi.",
            StorytellingRetellLevels.Started => "Em bắt đầu kể tốt rồi!",
            _ => "Cảm ơn em đã kể cho mình nghe."
        };
        if (names is not null) praise += $" Em còn nhớ cả {names} nữa.";
        if (complete) return $"{praise} Em thử kể cho ba mẹ nghe nữa nhé.";
        if (hint is null) return $"{praise} Em kể thêm đoạn còn lại cho mình nghe nhé.";
        return level == StorytellingRetellLevels.Listening
            ? $"{praise} Mình cùng nhớ lại nhé. {hint} Em kể tiếp cho mình nghe nhé."
            : $"{praise} Còn đoạn này nữa nhé. {hint} Em kể tiếp cho mình nghe nhé.";
    }

    /// <summary>Bé đang kể hoặc nhận xét về phần đã nghe, không hỏi và không nhờ người kể làm gì.</summary>
    public static bool IsAboutHeardStory(string transcript, string normalizedHeard)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(transcript);
        if (normalized.Length == 0 || StorytellingIntentResolver.IsStoryQuestionText(transcript)
            || StorytellingQuestionKinds.Of(transcript) != StorytellingQuestionKinds.Other
            || QuestionEndings.Contains(normalized.Split(' ')[^1])
            || RequestPhrases.Any(phrase => StorytellingIntentResolver.ContainsPhrase(normalized, phrase)))
            return false;
        var heard = StorytellingResponseBankMatcher.ContentTokens(normalizedHeard).ToHashSet(StringComparer.Ordinal);
        return StorytellingResponseBankMatcher.ContentTokens(normalized).Count(heard.Contains) >= 2;
    }
}

/// <summary>Trò chuyện sau khi truyện đã hết: không còn gì để "nghe tiếp" nên lời của Tale phải đổi theo.</summary>
public static class StorytellingAfterStory
{
    /// <summary>Chỉ trò chuyện ngay sau khi đọc xong; phiên cũ không mở lại được.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(2);

    public const string InviteText = "Truyện kể xong rồi. Em hỏi mình về câu chuyện nhé.";
    public const string UnknownText = "Truyện không kể điều này. Em hỏi ba mẹ thêm nhé.";
    public const string AskAgainText = "Mình chưa nghe rõ. Em hỏi lại giúp mình nhé.";

    private static readonly string[] MoreStoryPhrases = ["kể tiếp", "nghe tiếp", "cùng nghe truyện"];

    /// <summary>Câu thay cho lời đáp chỉ đúng khi truyện còn đang kể; null = giữ nguyên lời đáp.</summary>
    public static string? Rephrase(StorytellingInteractResponseDto response)
    {
        // Lời AI trò chuyện sau truyện có thể kết bằng câu hỏi; đó không phải "chưa nghe rõ".
        if (response.AnswerSource == ChildStorytellingService.GroundedAiSource) return null;
        if (response.ListenAgain || response.ReplyKey == StorytellingFixedReplies.NotHeardAgain.Key) return AskAgainText;
        if (response.ReplyKey is { } key)
        {
            if (key == StorytellingFixedReplies.NotTold.Key || key == StorytellingFixedReplies.SectionUnfinished.Key) return UnknownText;
            // Lời về an toàn và nhu cầu giữ nguyên từng chữ và bản thu đã duyệt.
            if (StorytellingFixedReplies.Find(key) is not { PausesStory: false } reply) return null;
            var kept = WithoutMoreStory(reply.Text);
            return kept == reply.Text ? null : kept.Length > 0 ? kept : InviteText;
        }

        if (response.IsFallback) return UnknownText;
        // "Nghe lại đoạn 3" sau khi truyện hết: màn đọc xong tự kể lại đúng đoạn đó.
        if (response is { Action: StorytellingActions.ReplaySegment, ReplayPages.Count: > 0 }) return null;
        return response.Action == StorytellingActions.PlayApprovedResponse ? null : InviteText;
    }

    /// <summary>
    /// Bé đã nghe hết truyện nhưng phiên đọc chưa khép lại (đang ở đoạn cuối, hay mở lại truyện cũ): không còn phần nào để "nghe tiếp xem
    /// sao". Lệnh phát vẫn dùng được nên không đổi. Null = giữ nguyên lời đáp.
    /// </summary>
    /// <param name="finishedNow">Đoạn cuối vừa đọc xong. Còn đang nghe lại thì "mình kể tiếp nhé" vẫn đúng.</param>
    public static string? RephraseWhenAllHeard(StorytellingInteractResponseDto response, bool finishedNow)
    {
        if (response.AnswerSource == ChildStorytellingService.GroundedAiSource || response.ResponseText is not { Length: > 0 } text) return null;
        if (response.ReplyKey == StorytellingFixedReplies.NotTold.Key) return UnknownText;
        if (!response.IsFallback && !(finishedNow && response.ReplyKey is not null)) return null;
        // Lời về an toàn và nhu cầu giữ nguyên từng chữ và bản thu đã duyệt.
        if (response.ReplyKey is { } key && StorytellingFixedReplies.Find(key) is not { PausesStory: false }) return null;
        var kept = WithoutMoreStory(text);
        return kept == text || kept.Length == 0 ? null : kept;
    }

    private static string WithoutMoreStory(string text) => string.Join(' ', Sentences(text).Where(sentence =>
        !MoreStoryPhrases.Any(phrase => sentence.Contains(phrase, StringComparison.OrdinalIgnoreCase))));

    private static IEnumerable<string> Sentences(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('.' or '!' or '?')) continue;
            yield return text[start..(i + 1)].Trim();
            start = i + 1;
        }
        if (text[start..].Trim() is { Length: > 0 } tail) yield return tail;
    }
}
