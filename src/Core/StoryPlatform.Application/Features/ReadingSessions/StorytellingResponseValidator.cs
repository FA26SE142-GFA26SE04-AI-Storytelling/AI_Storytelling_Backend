using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Kiểm tra nội dung kể chuyện do AI soạn trước khi đưa vào gói duyệt: độ dài, số lượng, nhân vật có thật trong cảnh,
/// câu trả lời bám truyện và qua guardrail văn bản. Phần nào không đạt thì bỏ (trường văn bản thành null → câu mẫu).
/// </summary>
public static partial class StorytellingResponseValidator
{
    public const int MaxTextLength = 300;
    public const int MaxQuestions = 8;
    public const int MaxPhrasings = 6;
    public const int MaxCharacters = 3;
    /// <summary>Cách gọi khác cần ít nhất 2 từ nội dung; "Bé", "Mẹ" quá chung nên bị bỏ.</summary>
    public const int MinAliasContentTokens = 2;

    private static readonly RuleBasedInputGuardrail Guardrail = new();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    /// <param name="inviteVisibleText">
    /// Phần truyện trẻ đã nghe lúc lời mời phát. Khi có, lời mời nhắc tới từ chỉ xuất hiện ở phần sau của cảnh bị bỏ.
    /// </param>
    public static AuthoredSceneResponses Sanitize(
        AuthoredSceneResponses raw, string sceneText, string priorAndSceneText, string? inviteVisibleText = null)
    {
        var normalizedScene = StorytellingIntentResolver.NormalizeText(sceneText);
        var normalizedStory = StorytellingIntentResolver.NormalizeText(priorAndSceneText);

        var questions = new List<AuthoredQuestion>();
        foreach (var question in raw.Questions ?? [])
        {
            if (questions.Count == MaxQuestions) break;
            var answer = CleanText(question?.Answer);
            if (answer is null || !IsGrounded(answer, normalizedStory)) continue;
            var phrasings = (question!.Phrasings ?? [])
                .Select(CleanText)
                .OfType<string>()
                .Where(StorytellingResponseBankMatcher.CanMatch)
                .Distinct(StringComparer.Ordinal)
                .Take(MaxPhrasings)
                .ToArray();
            if (phrasings.Length == 0) continue;
            questions.Add(new AuthoredQuestion(phrasings, answer));
        }

        var characters = new List<AuthoredCharacter>();
        foreach (var character in raw.NewCharacters ?? [])
        {
            if (characters.Count == MaxCharacters) break;
            var name = CleanText(character?.Name);
            var intro = CleanText(character?.Intro);
            if (name is null || intro is null) continue;
            var aliases = (character!.Aliases ?? [])
                .Select(CleanText)
                .OfType<string>()
                .Where(alias => !string.Equals(alias, name, StringComparison.Ordinal))
                .Where(alias => StorytellingResponseBankMatcher.ContentTokens(
                    StorytellingIntentResolver.NormalizeText(alias)).Count >= MinAliasContentTokens)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var appearsInScene = new[] { name }.Concat(aliases).Any(label =>
                StorytellingIntentResolver.ContainsPhrase(normalizedScene, StorytellingIntentResolver.NormalizeText(label)));
            if (!appearsInScene) continue;
            characters.Add(new AuthoredCharacter(name, aliases, intro));
        }

        var invite = CleanText(raw.Invite);
        if (invite is not null && inviteVisibleText is not null
            && MentionsUnheardText(invite, normalizedStory, StorytellingIntentResolver.NormalizeText(inviteVisibleText)))
            invite = null;

        return new AuthoredSceneResponses(
            invite,
            CleanText(raw.Recap),
            CleanText(raw.Explain),
            questions,
            characters);
    }

    /// <summary>Chuẩn hoá một câu; null nếu rỗng, quá dài, có chữ không an toàn hoặc bị guardrail chặn.</summary>
    public static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(ch)) builder.Append(' ');
            else if ("[]{}<>*#`".IndexOf(ch) < 0) builder.Append(ch);
        }

        var cleaned = WhitespaceRegex().Replace(builder.ToString(), " ").Trim();
        if (cleaned.Length is 0 or > MaxTextLength || StorytellingUnsafeWords.Find(cleaned) is not null) return null;

        var verdict = Guardrail.CheckAsync(new InputGuardrailRequest(cleaned, [], null, string.Empty, [], []))
            .GetAwaiter().GetResult();
        return verdict.Decision == InputGuardrailDecision.Block ? null : cleaned;
    }

    /// <summary>Lời mời có từ nội dung chỉ xuất hiện trong phần truyện trẻ chưa nghe tới lúc mời.</summary>
    private static bool MentionsUnheardText(string invite, string normalizedStory, string normalizedVisible)
    {
        var unheard = StorytellingResponseBankMatcher.ContentTokens(normalizedStory)
            .Except(StorytellingResponseBankMatcher.ContentTokens(normalizedVisible), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        return StorytellingResponseBankMatcher.ContentTokens(StorytellingIntentResolver.NormalizeText(invite))
            .Any(unheard.Contains);
    }

    private static bool IsGrounded(string answer, string normalizedStory) =>
        StorytellingResponseBankMatcher.ContentTokens(StorytellingIntentResolver.NormalizeText(answer))
            .Any(token => StorytellingIntentResolver.ContainsPhrase(normalizedStory, token));
}
