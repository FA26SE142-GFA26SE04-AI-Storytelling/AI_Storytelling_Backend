using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Kiểm tra và làm sạch dữ kiện căn cứ do Gemini đề xuất hoặc Creator nhập trước khi lưu vào gói hội thoại.
/// </summary>
public static partial class StorytellingFactValidator
{
    public const int MaxTitleLength = 100;
    public const int MaxStatementLength = 300;
    public const int MaxKeywordLength = 60;
    public const int MaxKeywords = 6;
    public const int MaxFactsPerPackage = 40;
    public const int MaxSuggestedFacts = 24;

    private static readonly RuleBasedInputGuardrail Guardrail = new();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    public static IReadOnlyList<AuthoredStorytellingFact> SanitizeSuggestions(
        IReadOnlyList<AuthoredStorytellingFact>? raw,
        IReadOnlyDictionary<int, StorySegment> segmentsById)
    {
        if (raw is null || raw.Count == 0 || segmentsById.Count == 0)
            return [];

        var accepted = new List<AuthoredStorytellingFact>();
        var dedupe = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            if (accepted.Count >= MaxSuggestedFacts) break;
            if (item is null || !StorytellingFactCategories.TryNormalize(item.Category, out var category))
                continue;

            var title = CleanText(item.Title, MaxTitleLength);
            var statement = CleanText(item.Statement, MaxStatementLength);
            if (title is null || statement is null)
                continue;

            var evidenceIds = (item.EvidenceSegmentIds ?? [])
                .Where(segmentsById.ContainsKey)
                .Distinct()
                .OrderBy(id => id)
                .ToArray();
            if (evidenceIds.Length == 0)
                continue;

            var supportingText = string.Join('\n', evidenceIds.Select(id => segmentsById[id].TextContent));
            var normalizedSupport = StorytellingIntentResolver.NormalizeText(supportingText);
            if (!IsGroundedInEvidence(title, statement, normalizedSupport))
                continue;

            var keywords = CleanKeywords(item.Keywords);
            var key = $"{category}|{StorytellingIntentResolver.NormalizeText(title)}|{StorytellingIntentResolver.NormalizeText(statement)}";
            if (!dedupe.Add(key))
                continue;

            accepted.Add(new AuthoredStorytellingFact(category, title, statement, keywords, evidenceIds));
        }

        return accepted;
    }

    public static IReadOnlyList<string> CleanKeywords(IEnumerable<string>? keywords)
    {
        if (keywords is null) return [];
        return keywords
            .Select(value => CleanText(value, MaxKeywordLength))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxKeywords)
            .ToArray();
    }

    public static string? CleanText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(ch)) builder.Append(' ');
            else if ("[]{}<>*#`".IndexOf(ch) < 0) builder.Append(ch);
        }

        var cleaned = WhitespaceRegex().Replace(builder.ToString(), " ").Trim();
        if (cleaned.Length == 0 || cleaned.Length > maxLength || StorytellingUnsafeWords.Find(cleaned) is not null) return null;

        var verdict = Guardrail.CheckAsync(new InputGuardrailRequest(cleaned, [], null, string.Empty, [], []))
            .GetAwaiter().GetResult();
        return verdict.Decision == InputGuardrailDecision.Block ? null : cleaned;
    }

    private static bool IsGroundedInEvidence(string title, string statement, string normalizedSupport)
    {
        if (string.IsNullOrWhiteSpace(normalizedSupport)) return false;
        var tokens = StorytellingResponseBankMatcher.ContentTokens(
            StorytellingIntentResolver.NormalizeText($"{title} {statement}"));
        return tokens.Any(token => StorytellingIntentResolver.ContainsPhrase(normalizedSupport, token));
    }
}
