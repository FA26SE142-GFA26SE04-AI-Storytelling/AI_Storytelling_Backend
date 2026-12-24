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

    /// <summary>Chữ chung chung: trùng mỗi "đôi", "bác", "điều" thì chưa phải cùng hỏi một việc.</summary>
    private static readonly IReadOnlySet<string> GenericWords = new HashSet<string>(StringComparer.Ordinal)
        { "bác", "chú", "cô", "ông", "bà", "cậu", "anh", "chị", "điều", "cái", "chiếc", "đôi", "việc", "nhân", "vật", "làm" };

    private static readonly IReadOnlySet<string> FamilyWords = new HashSet<string>(StringComparer.Ordinal) { "bố", "mẹ", "ông", "bà" };

    private static readonly IReadOnlySet<string> VagueDeeds = new HashSet<string>(StringComparer.Ordinal) { "làm", "cảm", "thấy", "bác", "chú", "cô", "cậu", "chị", "anh" };

    public const double MinQuestionScore = 0.65;
    public const int MinSharedTokens = 2;
    /// <summary>Trùng từ ngang nhau thì ưu tiên câu cùng loại câu hỏi.</summary>
    private const double OtherKindFactor = 0.95;
    private const double ExplicitCharacterScore = 1.0;
    private const double ImplicitCharacterScore = 0.6;
    private const double MisheardCharacterScore = 0.5;
    private const string Consonants = "bcdđghklmnpqrstvx";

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
        // Trùng mỗi tên nhân vật thì chưa phải cùng một câu hỏi: "vì sao Sóc Nhỏ chạy" khác "vì sao Sóc Nhỏ khóc".
        var nameTokens = items.Where(item => StorytellingAudioCatalog.IsCharacterPart(item.PartKey) && item.MatchPhrases is { Count: > 0 })
            .SelectMany(item => ContentTokens(StorytellingIntentResolver.NormalizeText(item.MatchPhrases![0]))).ToHashSet(StringComparer.Ordinal);
        var asked = queryTokens.Where(token => !nameTokens.Contains(token)).ToHashSet(StringComparer.Ordinal);

        // "Cua đã làm gì", "cảm thấy sao" không nói lúc nào: là chuyện của đoạn đang nghe, không lấy câu của đoạn khác.
        var aboutNow = asked.Count > 0 && asked.All(VagueDeeds.Contains);

        var names = StorytellingItemLabels.NamesOf(items);
        StorytellingPackageItemState? best = null;
        var bestScore = 0.0;
        foreach (var item in EligibleItems(items, context))
        {
            if (aboutNow && StorytellingAudioCatalog.IsQuestionPart(item.PartKey) && item.SceneIndex != context.CurrentSceneIndex) continue;
            if (!StorytellingItemLabels.Fits(normalized, item, names)) continue;
            var score = StorytellingAudioCatalog.IsQuestionPart(item.PartKey)
                ? item.MatchPhrases!.Max(phrase => QuestionScore(normalized, queryTokens, asked, phrase))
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

    private static double QuestionScore(
        string normalizedQuery, IReadOnlySet<string> queryTokens, IReadOnlySet<string> asked, string phrase)
    {
        if (queryTokens.Count == 0) return 0;
        var normalizedPhrase = StorytellingIntentResolver.NormalizeText(phrase);
        var phraseTokens = ContentTokens(normalizedPhrase);
        if (phraseTokens.Count == 0 || (asked.Count > 0 && !phraseTokens.Any(asked.Contains))) return 0;
        // Hỏi bố thì không đáp chuyện của mẹ, dù mọi chữ còn lại đều trùng.
        if (queryTokens.Any(token => FamilyWords.Contains(token) && !phraseTokens.Contains(token))) return 0;
        // "Đôi cánh bị làm sao" không phải "đôi mắt trông thế nào": ít nhất nửa số chữ nói rõ điều được hỏi phải trùng.
        var specific = asked.Where(token => !GenericWords.Contains(token)).ToList();
        if (specific.Count > 0 && specific.Count(phraseTokens.Contains) * 2 < specific.Count) return 0;

        // Không để câu hỏi hành động/mô tả ("Bút Chì Nhỏ làm gì?") chặn câu hỏi nguyên nhân ("Vì sao Bút Chì Nhỏ ân hận?")
        // hay ngược lại chỉ vì trùng tên nhân vật nhiều từ.
        if (IsCausalQuestion(normalizedQuery) != IsCausalQuestion(normalizedPhrase))
            return 0;
        // "Nhím Nâu gặp ai?" và "Nhím Nâu gặp ở đâu?" trùng hết từ nội dung nhưng hỏi hai điều khác nhau.
        var queryKind = StorytellingQuestionKinds.Of(normalizedQuery);
        var phraseKind = StorytellingQuestionKinds.Of(normalizedPhrase);
        if (StorytellingQuestionKinds.Conflict(queryKind, phraseKind)
            || StorytellingQuestionKinds.AsksForAThingButGetsPlaceOrTime(queryKind, phraseKind)
            || StorytellingQuestionKinds.AsksAnotherDeed(normalizedQuery, normalizedPhrase)) return 0;
        if (StorytellingQuestionKinds.IsNegative(normalizedQuery) != StorytellingQuestionKinds.IsNegative(normalizedPhrase)) return 0;
        if (StorytellingQuestionKinds.AsksWhatCameAfter(normalizedQuery) && !StorytellingQuestionKinds.AsksWhatCameAfter(normalizedPhrase)
            && !StorytellingIntentResolver.ContainsPhrase(normalizedPhrase, "khi")) return 0;
        // "Cảm thấy sao khi về nhà" cần câu về cảm xúc, không phải câu "có thấy nhà không".
        if (StorytellingAnswerFocus.Of(normalizedQuery).Contains(StorytellingAnswerFocus.Emotion)
            && !StorytellingAnswerFocus.Of(normalizedPhrase).Contains(StorytellingAnswerFocus.Emotion)
            && !StorytellingIntentResolver.ContainsPhrase(normalizedPhrase, "cảm")) return 0;
        // "Bạn ấy có sợ không" không được trả lời bằng câu "nép ở đâu khi sợ".
        if (normalizedQuery.EndsWith(" không", StringComparison.Ordinal) && StorytellingIntentResolver.ContainsPhrase(normalizedQuery, "có")
            && StorytellingQuestionKinds.IsSpecific(phraseKind)) return 0;
        if (IsLessonQuestion(normalizedQuery)
            && !IsLessonQuestion(normalizedPhrase)
            && !StorytellingIntentResolver.ContainsPhrase(normalizedPhrase, "hiểu")
            && !StorytellingIntentResolver.ContainsPhrase(normalizedPhrase, "học"))
            return 0;

        var shared = phraseTokens.Count(queryTokens.Contains);
        var phraseCoverage = (double)shared / phraseTokens.Count;
        var queryCoverage = (double)shared / queryTokens.Count;
        return shared >= MinSharedTokens && phraseCoverage >= MinQuestionScore && queryCoverage >= MinQuestionScore
            ? (phraseCoverage + queryCoverage) / 2.0 * (queryKind == phraseKind ? 1 : OtherKindFactor)
            : 0;
    }

    /// <summary>Cách hỏi đủ từ nội dung để có ngày khớp được; "Vì sao?" thì không bao giờ khớp.</summary>
    public static bool CanMatch(string phrase) =>
        ContentTokens(StorytellingIntentResolver.NormalizeText(phrase)).Count >= MinSharedTokens;

    /// <summary>Hai cách hỏi cùng một điều: cùng từ nội dung và không khác loại câu hỏi.</summary>
    public static bool AsksTheSame(string left, string right) =>
        ContentTokens(StorytellingIntentResolver.NormalizeText(left)).ToHashSet(StringComparer.Ordinal)
            .SetEquals(ContentTokens(StorytellingIntentResolver.NormalizeText(right)))
        && !StorytellingQuestionKinds.Conflict(StorytellingQuestionKinds.Of(left), StorytellingQuestionKinds.Of(right));

    private static bool IsCausalQuestion(string normalized) =>
        StorytellingQuestionKinds.AsksWhyWithBareSao(normalized)
        || CausalQuestionMarkers.Any(m => StorytellingIntentResolver.ContainsPhrase(normalized, m));

    private static bool IsLessonQuestion(string normalized) =>
        LessonQuestionMarkers.Any(m => StorytellingIntentResolver.ContainsPhrase(normalized, m));

    private static double CharacterScore(
        string normalizedQuery, IReadOnlySet<string> queryTokens, string normalizedLabel, string intent)
    {
        if (normalizedLabel.Length == 0) return 0;
        if (!StorytellingIntentResolver.ContainsPhrase(normalizedQuery, normalizedLabel))
            return intent == StorytellingIntents.CharacterInfo && ContainsMisheardName(normalizedQuery, normalizedLabel)
                ? MisheardCharacterScore : 0;
        if (intent == StorytellingIntents.CharacterInfo) return ExplicitCharacterScore;
        var labelTokens = ContentTokens(normalizedLabel);
        return queryTokens.Count > 0 && queryTokens.All(labelTokens.Contains) ? ImplicitCharacterScore : 0;
    }

    /// <summary>
    /// Tên nhiều chữ bị nghe sai đúng một phụ âm đầu ("Nhím Nâu" → "nhím đâu"); vần và dấu phải giữ nguyên để không nhầm sang
    /// nhân vật khác ("Bác Cú" với "Bác Cò").
    /// </summary>
    private static bool ContainsMisheardName(string normalizedQuery, string normalizedLabel)
    {
        var name = normalizedLabel.Split(' ');
        var words = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (name.Length < 2) return false;
        for (var start = 0; start + name.Length <= words.Length; start++)
        {
            var wrong = Enumerable.Range(0, name.Length).Where(i => words[start + i] != name[i]).ToArray();
            if (wrong.Length == 1 && words[start + wrong[0]].TrimStart(Consonants.ToCharArray()) is { Length: > 1 } rhyme
                && rhyme == name[wrong[0]].TrimStart(Consonants.ToCharArray()))
                return true;
        }

        return false;
    }

    /// <summary>Các từ nội dung (≥ 2 ký tự, không phải stopword) của một chuỗi đã chuẩn hoá.</summary>
    public static IReadOnlyList<string> ContentTokens(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length >= 2 && !StopWords.Contains(token))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
}
