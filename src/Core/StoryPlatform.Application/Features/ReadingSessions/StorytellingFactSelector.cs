using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record StorytellingFactSelection(
    IReadOnlyList<StorytellingFactState> SelectedHeardFacts,
    IReadOnlyList<StorytellingFactState> AllHeardFacts,
    IReadOnlyList<StorytellingFactState> UnheardFacts,
    bool TargetsUnheardFact);

/// <summary>
/// Lọc dữ kiện đã duyệt theo đúng phạm vi đoạn truyện bé đã thực sự nghe hết, phát hiện câu hỏi nhắm vào
/// dữ kiện chưa nghe (vd bài học trước cảnh cuối), và chọn một tập nhỏ dữ kiện liên quan nhất để gửi Gemini.
/// </summary>
public static class StorytellingFactSelector
{
    public const int MaxSelectedFacts = 6;
    private const int FallbackContextFacts = 4;

    private static readonly string[] LessonQueryCues =
    [
        "bài học", "ý nghĩa", "rút ra", "học được", "dạy điều gì", "dạy gì",
        "dạy chúng ta", "dạy chúng mình", "dạy em", "dạy bé", "dạy con", "dạy các bạn",
        "nhắc chúng ta", "nhắc em", "nhắc bé", "nhắn nhủ", "muốn dạy",
        "thông điệp"
    ];

    private static readonly string[] EndOfStoryQueryCues =
    [
        "cuối cùng", "kết thúc", "đoạn cuối", "về sau", "sau này",
        "từ đó về sau", "cuối truyện", "hết truyện"
    ];

    private static readonly string[] CauseQueryCues =
    [
        "vì sao", "tại sao", "do đâu", "lý do", "nguyên nhân", "tại vì sao"
    ];

    private static readonly string[] EffectQueryCues =
    [
        "kết quả", "cuối cùng", "điều gì xảy ra", "chuyện gì xảy ra", "ra sao", "như thế nào"
    ];

    private static readonly string[] CharacterQueryCues =
    [
        "là ai", "nhân vật", "bạn nào", "tính cách", "như thế nào"
    ];

    public static StorytellingFactSelection Select(
        IReadOnlyList<StorytellingFactState>? packageFacts,
        IReadOnlySet<int> heardSegmentIds,
        string? utterance,
        string intent,
        StorytellingPartialScene? partialScene = null,
        string? normalizedHeardStory = null,
        string? normalizedFutureStory = null,
        IReadOnlyList<GroundedConversationTurn>? recentTurns = null)
    {
        if (packageFacts is null || packageFacts.Count == 0)
            return new StorytellingFactSelection([], [], [], false);

        var approved = packageFacts
            .Where(f => f.IsApproved && f.EvidenceSegmentIds is { Count: > 0 })
            .ToList();
        if (approved.Count == 0)
            return new StorytellingFactSelection([], [], [], false);

        var heard = new List<StorytellingFactState>();
        var unheard = new List<StorytellingFactState>();
        foreach (var fact in approved)
        {
            if (IsHeard(fact, heardSegmentIds, partialScene))
                heard.Add(fact);
            else
                unheard.Add(fact);
        }

        var normalizedQuery = StorytellingIntentResolver.NormalizeText(utterance);
        var queryTokens = StorytellingResponseBankMatcher.ContentTokens(normalizedQuery)
            .ToHashSet(StringComparer.Ordinal);
        var asksLesson = LessonQueryCues.Any(cue => StorytellingIntentResolver.ContainsPhrase(normalizedQuery, cue));
        var asksCause = CauseQueryCues.Any(cue => StorytellingIntentResolver.ContainsPhrase(normalizedQuery, cue));
        var asksEffect = EffectQueryCues.Any(cue => StorytellingIntentResolver.ContainsPhrase(normalizedQuery, cue));
        var asksCharacter = intent == StorytellingIntents.CharacterInfo
                            || CharacterQueryCues.Any(cue => StorytellingIntentResolver.ContainsPhrase(normalizedQuery, cue));

        // Nếu bé hỏi về bài học trong khi bài học chỉ mở sau các đoạn chưa nghe (và chưa có bài học nào đã nghe)
        // thì trả trạng thái nhắm dữ kiện chưa nghe để Core phát lời mời nghe tiếp.
        if (asksLesson
            && unheard.Any(f => f.Category == StorytellingFactCategories.Lesson)
            && !heard.Any(f => f.Category == StorytellingFactCategories.Lesson))
        {
            return new StorytellingFactSelection([], heard, unheard, TargetsUnheardFact: true);
        }

        IReadOnlySet<string>? recentTokens = null;
        if (recentTurns is { Count: > 0 })
        {
            var lastTurn = recentTurns[^1];
            recentTokens = StorytellingResponseBankMatcher.ContentTokens(
                StorytellingIntentResolver.NormalizeText($"{lastTurn.ChildUtterance} {lastTurn.NarratorReply}"))
                .ToHashSet(StringComparer.Ordinal);
        }

        var scoredHeard = heard
            .Select(f => (Fact: f, Lexical: LexicalScore(f, normalizedQuery, queryTokens),
                Total: TotalScore(f, normalizedQuery, queryTokens, asksLesson, asksCause, asksEffect, asksCharacter, recentTokens)))
            .OrderByDescending(x => x.Total)
            .ThenByDescending(x => x.Lexical)
            .ThenByDescending(x => x.Fact.EvidenceSegmentIds.Max())
            .ToList();

        var maxHeardLexical = scoredHeard.Count > 0 ? scoredHeard.Max(x => x.Lexical) : 0;
        var maxUnheardLexical = unheard.Count > 0
            ? unheard.Max(f => LexicalScore(f, normalizedQuery, queryTokens))
            : 0;

        // Chống tiết lộ sớm cả khi câu hỏi trùng tên nhân vật đã nghe nhưng hỏi tới phần kết/nhân vật chưa xuất hiện,
        // đồng thời tránh báo nhầm khi lời kể đã nghe (verbatim) có đủ căn cứ.
        if (TargetsUnheardContext(
                utterance, normalizedQuery, queryTokens, unheard,
                maxHeardLexical, maxUnheardLexical, normalizedHeardStory, normalizedFutureStory))
        {
            return new StorytellingFactSelection([], heard, unheard, TargetsUnheardFact: true);
        }

        var positive = scoredHeard.Where(x => x.Total > 0).Take(MaxSelectedFacts).Select(x => x.Fact).ToList();
        if (positive.Count == 0 && heard.Count > 0)
        {
            positive = heard
                .OrderByDescending(f => f.EvidenceSegmentIds.Max())
                .Take(FallbackContextFacts)
                .ToList();
        }
        else if (positive.Count < MaxSelectedFacts)
        {
            // Bổ sung các dữ kiện đồng cảnh / liên quan đã nghe nếu còn chỗ (nhất là nhân vật cùng xuất hiện)
            // để Gemini đủ căn cứ trả lời nhưng vẫn giữ tập nhỏ.
            var pickedIds = positive.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            var pickedSegments = positive.SelectMany(f => f.EvidenceSegmentIds).ToHashSet();
            foreach (var extra in scoredHeard
                         .Where(x => !pickedIds.Contains(x.Fact.FactId)
                                     && x.Fact.EvidenceSegmentIds.Any(pickedSegments.Contains))
                         .Take(MaxSelectedFacts - positive.Count))
            {
                positive.Add(extra.Fact);
            }
        }

        return new StorytellingFactSelection(positive, heard, unheard, TargetsUnheardFact: false);
    }

    /// <summary>
    /// Đã nghe hết mọi đoạn căn cứ; hoặc chỉ còn đoạn đang nghe dở mà phần đã nghe đủ làm căn cứ cho dữ kiện.
    /// Bài học đúc kết từ cả đoạn nên luôn chờ nghe hết.
    /// </summary>
    private static bool IsHeard(
        StorytellingFactState fact, IReadOnlySet<int> heardSegmentIds, StorytellingPartialScene? partialScene)
    {
        if (fact.EvidenceSegmentIds.All(heardSegmentIds.Contains)) return true;
        return partialScene is not null
               && fact.Category != StorytellingFactCategories.Lesson
               && fact.EvidenceSegmentIds.All(id => id == partialScene.SegmentId || heardSegmentIds.Contains(id))
               && partialScene.Covers($"{fact.Title} {fact.Statement}");
    }

    private static bool TargetsUnheardContext(
        string? utterance,
        string normalizedQuery,
        IReadOnlySet<string> queryTokens,
        IReadOnlyList<StorytellingFactState> unheard,
        double maxHeardLexical,
        double maxUnheardLexical,
        string? normalizedHeardStory,
        string? normalizedFutureStory)
    {
        var hasFutureStory = !string.IsNullOrWhiteSpace(normalizedFutureStory);

        // 1. Khi truyện chưa kể xong, câu hỏi về phần kết ("cuối cùng", "kết thúc", "về sau"...) là chưa kể tới,
        // trừ khi cụm đó đã xuất hiện trong phần đã nghe.
        if (hasFutureStory && EndOfStoryQueryCues.Any(cue =>
                StorytellingIntentResolver.ContainsPhrase(normalizedQuery, cue)
                && (string.IsNullOrWhiteSpace(normalizedHeardStory)
                    || !StorytellingIntentResolver.ContainsPhrase(normalizedHeardStory, cue))))
        {
            return true;
        }

        // 2. Tên riêng nhiều chữ trong câu hỏi (nhân vật/sự vật) chỉ xuất hiện ở phần chưa nghe -> chống tiết lộ sớm.
        if (hasFutureStory && !string.IsNullOrWhiteSpace(utterance))
        {
            foreach (var phrase in ExtractCapitalizedPhrases(utterance))
            {
                var normEntity = StorytellingIntentResolver.NormalizeText(phrase);
                if (normEntity.Contains(' ', StringComparison.Ordinal)
                    && StorytellingIntentResolver.ContainsPhrase(normalizedFutureStory!, normEntity)
                    && (string.IsNullOrWhiteSpace(normalizedHeardStory)
                        || !StorytellingIntentResolver.ContainsPhrase(normalizedHeardStory, normEntity)))
                {
                    return true;
                }
            }

            foreach (var fact in unheard)
            {
                IEnumerable<string> candidates = fact.Keywords ?? [];
                if (fact.Category == StorytellingFactCategories.Character)
                    candidates = candidates.Prepend(fact.Title);

                foreach (var kw in candidates)
                {
                    var normKw = StorytellingIntentResolver.NormalizeText(kw);
                    if (normKw.Contains(' ', StringComparison.Ordinal)
                        && StorytellingIntentResolver.ContainsPhrase(normalizedQuery, normKw)
                        && StorytellingIntentResolver.ContainsPhrase(normalizedFutureStory!, normKw)
                        && (string.IsNullOrWhiteSpace(normalizedHeardStory)
                            || !StorytellingIntentResolver.ContainsPhrase(normalizedHeardStory, normKw)))
                    {
                        return true;
                    }
                }
            }
        }

        // 3. Nếu câu hỏi khớp dữ kiện chưa nghe nhưng không khớp dữ kiện đã nghe nào:
        // tránh báo nhầm nếu văn bản truyện đã nghe (verbatim) thực sự nhắc tới nhiều từ nội dung trong câu hỏi.
        if (maxUnheardLexical >= 1.5 && maxHeardLexical == 0)
        {
            if (string.IsNullOrWhiteSpace(normalizedHeardStory)) return true;
            var heardStoryTokens = StorytellingResponseBankMatcher.ContentTokens(normalizedHeardStory)
                .ToHashSet(StringComparer.Ordinal);
            var heardOverlap = queryTokens.Count(heardStoryTokens.Contains);
            return heardOverlap < 2;
        }

        return false;
    }

    private static IEnumerable<string> ExtractCapitalizedPhrases(string text)
    {
        var current = new List<string>();
        var rawTokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in rawTokens)
        {
            var token = raw.Trim(',', '.', '!', '?', ';', ':', '"', '\'', '(', ')', '[', ']', '…');
            var hasTerminalBreak = raw.Length > 0 && raw[^1] is '.' or '!' or '?' or ',' or ';';
            if (token.Length >= 2 && char.IsLetter(token[0]) && char.IsUpper(token[0]))
            {
                current.Add(token);
                if (hasTerminalBreak)
                {
                    if (current.Count >= 2) yield return string.Join(' ', current);
                    current.Clear();
                }
            }
            else
            {
                if (current.Count >= 2) yield return string.Join(' ', current);
                current.Clear();
            }
        }

        if (current.Count >= 2) yield return string.Join(' ', current);
    }

    private static double LexicalScore(StorytellingFactState fact, string normalizedQuery, IReadOnlySet<string> queryTokens)
    {
        if (queryTokens.Count == 0) return 0;
        var score = 0.0;
        var titleNorm = StorytellingIntentResolver.NormalizeText(fact.Title);
        if (titleNorm.Length > 0 && StorytellingIntentResolver.ContainsPhrase(normalizedQuery, titleNorm))
            score += 3.0;

        foreach (var kw in fact.Keywords ?? [])
        {
            var kwNorm = StorytellingIntentResolver.NormalizeText(kw);
            if (kwNorm.Length > 0 && StorytellingIntentResolver.ContainsPhrase(normalizedQuery, kwNorm))
                score += 2.0;
        }

        var factTokens = StorytellingResponseBankMatcher.ContentTokens(
            StorytellingIntentResolver.NormalizeText($"{fact.Title} {fact.Statement} {string.Join(' ', fact.Keywords ?? [])}"));
        var shared = factTokens.Count(queryTokens.Contains);
        score += shared * 1.0;
        return score;
    }

    private static double TotalScore(
        StorytellingFactState fact,
        string normalizedQuery,
        IReadOnlySet<string> queryTokens,
        bool asksLesson,
        bool asksCause,
        bool asksEffect,
        bool asksCharacter,
        IReadOnlySet<string>? recentTokens)
    {
        var score = LexicalScore(fact, normalizedQuery, queryTokens);
        if (asksLesson && fact.Category == StorytellingFactCategories.Lesson) score += 4.0;
        if (asksCause && fact.Category == StorytellingFactCategories.Cause) score += 1.5;
        if (asksEffect && fact.Category == StorytellingFactCategories.Effect) score += 1.5;
        if (asksCharacter && fact.Category == StorytellingFactCategories.Character) score += 1.5;
        if (recentTokens is { Count: > 0 })
        {
            var factTokens = StorytellingResponseBankMatcher.ContentTokens(
                StorytellingIntentResolver.NormalizeText($"{fact.Title} {fact.Statement} {string.Join(' ', fact.Keywords ?? [])}"));
            var topicMatches = factTokens.Count(recentTokens.Contains);
            score += Math.Min(1.5, topicMatches * 0.5);
        }
        return score;
    }
}
