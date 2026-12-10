using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Phần trẻ đã nghe: cảnh hiện tại, các cảnh đã nghe hết, văn bản đã nghe (đã chuẩn hoá) và cảnh đang nghe dở.</summary>
public sealed record BankContext(
    int CurrentSceneIndex, IReadOnlySet<int> HeardSceneIndexes, string NormalizedHeard,
    StorytellingPartialScene? PartialScene = null);

/// <summary>
/// Chọn câu trả lời đã duyệt trong gói kể chuyện cho câu hỏi của trẻ, dựa trên mức trùng từ nội dung.
/// </summary>
public static class StorytellingResponseBankMatcher
{
    /// <summary>Từ hỏi và hư từ tiếng Việt không mang nội dung khi so khớp.</summary>
    public static readonly IReadOnlySet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "vì", "sao", "tại", "là", "gì", "ai", "nào", "đâu", "khi", "này", "đó", "kia",
        "của", "và", "hoặc", "nhưng", "mà", "thì", "có", "không", "chưa", "rồi", "đã",
        "đang", "sẽ", "được", "bị", "với", "cho", "về", "trong", "ngoài", "trên", "dưới",
        "con", "em", "bạn", "mình", "người", "câu", "chuyện", "đoạn", "truyện", "lại",
        "hỏi", "biết", "hiểu", "nói", "kể", "nghe", "thế", "như", "vậy", "nhé", "nha", "ạ"
    };

    public const double MinQuestionScore = 0.65;
    public const int MinSharedTokens = 2;
    private const double ExplicitCharacterScore = 1.0;
    private const double ImplicitCharacterScore = 0.6;

    private static readonly string[] CausalQuestionMarkers =
    [
        "vì sao", "tại sao", "do đâu", "nguyên nhân", "lý do", "sao lại"
    ];

    private static readonly string[] LessonQuestionMarkers =
    [
        "bài học", "ý nghĩa", "rút ra", "dạy chúng ta", "dạy chúng mình", "dạy em", "dạy bé",
        "dạy con", "dạy điều gì", "dạy gì", "thông điệp", "nhắn nhủ"
    ];

    /// <summary>
    /// Trả mục đã duyệt khớp nhất, hoặc null. Hỏi–đáp và nhân vật chỉ xét cảnh trẻ đã nghe hết (cảnh bị lật qua thì
    /// không) hoặc cảnh đang nghe dở mà phần đã nghe đủ làm căn cứ cho câu đáp; nhân vật còn cần tên chính đã có trong
    /// phần trẻ đã nghe. Hoà điểm → cảnh gần cảnh đang mở nhất.
    /// </summary>
    public static StorytellingPackageItemState? Match(
        IReadOnlyList<StorytellingPackageItemState> items, string? utterance, string intent, BankContext context)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(utterance);
        if (normalized.Length == 0) return null;
        var queryTokens = ContentTokens(normalized).ToHashSet(StringComparer.Ordinal);

        StorytellingPackageItemState? best = null;
        var bestScore = 0.0;
        foreach (var item in EligibleItems(items, context))
        {
            var score = StorytellingAudioCatalog.IsQuestionPart(item.PartKey)
                ? item.MatchPhrases!.Max(phrase => QuestionScore(normalized, queryTokens, phrase))
                : item.MatchPhrases!.Max(label =>
                    CharacterScore(normalized, queryTokens, StorytellingIntentResolver.NormalizeText(label), intent));

            if (score <= 0) continue;
            if (best is null || score > bestScore || (score == bestScore
                    && (DistanceFrom(item, context), -item.SceneIndex).CompareTo((DistanceFrom(best, context), -best.SceneIndex)) < 0))
            {
                best = item;
                bestScore = score;
            }
        }

        return best;
    }

    private static int DistanceFrom(StorytellingPackageItemState item, BankContext context) =>
        Math.Abs(item.SceneIndex - context.CurrentSceneIndex);

    public static IEnumerable<StorytellingPackageItemState> EligibleItems(
        IReadOnlyList<StorytellingPackageItemState> items, BankContext context)
    {
        foreach (var item in items)
        {
            if (item.MatchPhrases is not { Count: > 0 } || string.IsNullOrWhiteSpace(item.AudioStoragePath)
                || (!context.HeardSceneIndexes.Contains(item.SceneIndex)
                    && !(context.PartialScene?.SceneIndex == item.SceneIndex && context.PartialScene.Covers(item.Text))))
                continue;

            if (StorytellingAudioCatalog.IsQuestionPart(item.PartKey))
                yield return item;
            else if (StorytellingAudioCatalog.IsCharacterPart(item.PartKey))
            {
                var name = StorytellingIntentResolver.NormalizeText(item.MatchPhrases[0]);
                if (name.Length > 0 && StorytellingIntentResolver.ContainsPhrase(context.NormalizedHeard, name))
                    yield return item;
            }
        }
    }

    private static double QuestionScore(string normalizedQuery, IReadOnlySet<string> queryTokens, string phrase)
    {
        if (queryTokens.Count == 0) return 0;
        var normalizedPhrase = StorytellingIntentResolver.NormalizeText(phrase);
        var phraseTokens = ContentTokens(normalizedPhrase);
        if (phraseTokens.Count == 0) return 0;

        // Không để câu hỏi hành động/mô tả ("Bút Chì Nhỏ làm gì?") chặn câu hỏi nguyên nhân ("Vì sao Bút Chì Nhỏ ân hận?")
        // hay ngược lại chỉ vì trùng tên nhân vật nhiều từ.
        if (IsCausalQuestion(normalizedQuery) != IsCausalQuestion(normalizedPhrase))
            return 0;
        if (IsLessonQuestion(normalizedQuery)
            && !IsLessonQuestion(normalizedPhrase)
            && !StorytellingIntentResolver.ContainsPhrase(normalizedPhrase, "hiểu")
            && !StorytellingIntentResolver.ContainsPhrase(normalizedPhrase, "học"))
            return 0;

        var shared = phraseTokens.Count(queryTokens.Contains);
        var phraseCoverage = (double)shared / phraseTokens.Count;
        var queryCoverage = (double)shared / queryTokens.Count;
        return shared >= MinSharedTokens && phraseCoverage >= MinQuestionScore && queryCoverage >= MinQuestionScore
            ? (phraseCoverage + queryCoverage) / 2.0
            : 0;
    }

    private static bool IsCausalQuestion(string normalized) =>
        normalized.StartsWith("sao ", StringComparison.Ordinal)
        || CausalQuestionMarkers.Any(m => StorytellingIntentResolver.ContainsPhrase(normalized, m));

    private static bool IsLessonQuestion(string normalized) =>
        LessonQuestionMarkers.Any(m => StorytellingIntentResolver.ContainsPhrase(normalized, m));

    private static double CharacterScore(
        string normalizedQuery, IReadOnlySet<string> queryTokens, string normalizedLabel, string intent)
    {
        if (normalizedLabel.Length == 0 || !StorytellingIntentResolver.ContainsPhrase(normalizedQuery, normalizedLabel))
            return 0;
        if (intent == StorytellingIntents.CharacterInfo) return ExplicitCharacterScore;
        var labelTokens = ContentTokens(normalizedLabel);
        return queryTokens.Count > 0 && queryTokens.All(labelTokens.Contains) ? ImplicitCharacterScore : 0;
    }

    /// <summary>Các từ nội dung (≥ 2 ký tự, không phải stopword) của một chuỗi đã chuẩn hoá.</summary>
    public static IReadOnlyList<string> ContentTokens(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length >= 2 && !StopWords.Contains(token))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
}
