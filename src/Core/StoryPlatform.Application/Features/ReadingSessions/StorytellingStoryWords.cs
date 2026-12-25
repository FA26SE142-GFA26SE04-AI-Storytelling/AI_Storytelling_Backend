using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Tên và chữ của chính câu chuyện đang nghe, đọc thẳng từ lời kể nên truyện nào cũng dùng được mà không cần soạn trước.</summary>
public static partial class StorytellingStoryWords
{
    [GeneratedRegex(@"[\p{L}\p{M}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    /// <summary>
    /// Tên trong lời kể: tên từ hai chữ ("Thỏ Trắng") và tên một chữ ("Nam", "Piko"). Một chữ viết hoa có thể chỉ là chữ đầu câu, nên
    /// phải từng đứng giữa câu và được viết hoa nhiều hơn viết thường ("Bảo" là tên dù truyện cũng có "bảo rằng").
    /// </summary>
    public static IReadOnlyList<string> NamesIn(IEnumerable<string> told)
    {
        var texts = told.ToArray();
        var runs = texts.SelectMany(StorytellingGroundedAnswerVerifier.ExtractNames).ToArray();
        var written = texts.SelectMany(text => Word().Matches(text).Select(match => match.Value))
            .GroupBy(word => word, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var midSentence = texts.SelectMany(text => Word().Matches(text)
                .Where(match => char.IsUpper(match.Value[0]) && text[..match.Index].TrimEnd() is { Length: > 0 } before
                    && (char.IsLetterOrDigit(before[^1]) || before[^1] == ','))
                .Select(match => match.Value)).ToHashSet(StringComparer.Ordinal);
        return [.. runs.Where(name => name.Contains(' ') || midSentence.Contains(name)
                && written.GetValueOrDefault(name) > written.GetValueOrDefault(name.ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Viết hoa lại tên nhân vật trong câu hỏi như truyện viết: máy nghe luôn cho chữ thường nên "mưa xuân" dễ bị hiểu là thời tiết thay vì
    /// Bạn Mưa Xuân. Chỉ đổi chữ hoa, chữ thường của phần tên từ hai chữ trở lên, không đổi lời bé.
    /// </summary>
    public static string WithNamesAsTold(string question, IReadOnlyList<GroundedSentenceInput>? heard)
    {
        var pieces = CallsFor(heard).Select(name => name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .SelectMany(name => Enumerable.Range(2, Math.Max(0, name.Length - 1)).SelectMany(length =>
                Enumerable.Range(0, name.Length - length + 1).Select(at => string.Join(' ', name.Skip(at).Take(length)))))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(piece => piece.Length).ToArray();
        if (pieces.Length == 0) return question;
        var told = pieces.ToDictionary(piece => piece, StringComparer.OrdinalIgnoreCase);
        return Regex.Replace(question, $@"(?<![\p{{L}}\p{{M}}])(?:{string.Join('|', pieces.Select(Regex.Escape))})(?![\p{{L}}\p{{M}}])",
            match => told.GetValueOrDefault(match.Value, match.Value), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private const int MinSharedWords = 2;
    private const int MaxSharingSentences = 5;

    /// <summary>
    /// Các câu đã nghe có ít nhất hai chữ mang nghĩa của câu hỏi ("hít thở sâu"): chỉ chỗ cho AI đọc lại khi nó nói truyện chưa kể.
    /// Không có câu nào thì null.
    /// </summary>
    public static IReadOnlyList<string>? SentencesSharingWordsWith(string question, IReadOnlyList<GroundedSentenceInput>? heard)
    {
        var asked = StorytellingGroundedAnswerVerifier.SubstantiveTokens(StorytellingIntentResolver.NormalizeText(question));
        var found = (heard ?? [])
            .Select((sentence, at) => (sentence.SentenceId, At: at, Shared: StorytellingGroundedAnswerVerifier
                .SubstantiveTokens(StorytellingIntentResolver.NormalizeText(sentence.Text)).Count(asked.Contains)))
            .Where(sentence => sentence.Shared >= MinSharedWords)
            .OrderByDescending(sentence => sentence.Shared).Take(MaxSharingSentences)
            .OrderBy(sentence => sentence.At).Select(sentence => sentence.SentenceId).ToArray();
        return found.Length == 0 ? null : found;
    }

    /// <summary>
    /// Các câu đã nghe có nhắc tên nhân vật bé hỏi. Bé hay gọi tắt ("mưa xuân", "bác nhím") nên chỉ cần trùng hai chữ liền nhau của tên;
    /// tên một chữ thì phải trùng cả tên.
    /// </summary>
    public static IReadOnlyList<string>? SentencesNaming(string question, IReadOnlyList<GroundedSentenceInput>? heard)
    {
        var called = CalledIn(question, heard);
        var about = (heard ?? []).Where(sentence => StorytellingIntentResolver.NormalizeText(sentence.Text) is var text
            && called.Any(part => StorytellingIntentResolver.ContainsPhrase(text, part))).Select(sentence => sentence.SentenceId).ToArray();
        return about.Length == 0 ? null : about;
    }

    /// <summary>
    /// Bé hỏi một nhân vật làm gì mà AI bảo truyện chưa kể, dù truyện có câu mở đầu bằng chính tên nhân vật đó: đọc câu gần nhất như vậy.
    /// Lời này lấy nguyên từ truyện nên không thể bịa, và đỡ một lần gọi AI. Câu giới thiệu ("Mưa Xuân là…") không phải việc làm.
    /// </summary>
    public static GroundedAnswerDraft? DeedTold(string question, IReadOnlyList<GroundedSentenceInput>? heard)
    {
        // Hỏi về hai nhân vật thì một câu không đủ trả lời.
        var names = CallsFor(heard).Select(StorytellingIntentResolver.NormalizeText).ToArray();
        if (CalledIn(question, heard) is not { Length: > 0 } called
            || !names.Any(name => called.All(part => StorytellingIntentResolver.ContainsPhrase(name, part)))) return null;
        var told = (heard ?? []).LastOrDefault(sentence => sentence.Text.Length <= MaxDeedLength
            && StartsWithName(StorytellingIntentResolver.NormalizeText(sentence.Text)) && Word().Count(sentence.Text) > 4);
        return told is null ? null : new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
            [new GroundedAnswerClaim(told.Text.Trim().TrimEnd(':', ',', ';', '.', '…', '!') + ".", [told.SentenceId])]);

        bool StartsWithName(string text) => names
            .Where(name => called.Any(part => StorytellingIntentResolver.ContainsPhrase(name, part)))
            .Any(name => (text.StartsWith(name + " ", StringComparison.Ordinal) ? text : WithoutTitle(text)) is var rest
                && rest.StartsWith(name + " ", StringComparison.Ordinal) && !Introduces.Contains(rest[(name.Length + 1)..].Split(' ')[0]));
    }

    /// <summary>Tên và cả cách truyện gọi tên đó ("Nhím Vườn", "Bác Nhím Vườn"), vì bé thường chỉ nói "bác nhím".</summary>
    private static string[] CallsFor(IReadOnlyList<GroundedSentenceInput>? heard)
    {
        var texts = (heard ?? []).Select(sentence => sentence.Text).ToArray();
        var names = NamesIn(texts);
        if (names.Count == 0) return [];
        var titled = new Regex($@"(?<![\p{{L}}\p{{M}}])(?i:{string.Join('|', Titles)}) (?:{string.Join('|', names.OrderByDescending(name => name.Length).Select(Regex.Escape))})(?![\p{{L}}\p{{M}}])",
            RegexOptions.CultureInvariant);
        return [.. names, .. texts.SelectMany(text => titled.Matches(text).Select(match => match.Value)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Tên đọc từ truyện không gồm chữ xưng hô: "Bác Nhím Vườn" có tên là "Nhím Vườn".</summary>
    private static string WithoutTitle(string text) => text.IndexOf(' ') is > 0 and var end && Titles.Contains(text[..end]) ? text[(end + 1)..] : text;

    private static readonly HashSet<string> Titles = new(StringComparer.Ordinal) { "bạn", "chú", "cô", "bác", "anh", "chị", "cậu", "bé", "ông", "bà", "thầy", "mẹ", "bố" };
    private const int MaxDeedLength = 160;
    private static readonly HashSet<string> Introduces = new(StringComparer.Ordinal) { "là", "vốn", "có", "tên", "rất", "không", "cũng", "và", "thật" };

    /// <summary>Phần tên bé đã gọi: hai chữ liền nhau của tên, hay cả tên nếu tên có một chữ.</summary>
    private static string[] CalledIn(string question, IReadOnlyList<GroundedSentenceInput>? heard)
    {
        var asked = StorytellingIntentResolver.NormalizeText(question);
        return CallsFor(heard)
            .Select(name => StorytellingIntentResolver.NormalizeText(name).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .SelectMany(name => name.Length < 2 ? [string.Join(' ', name)] : name.Zip(name.Skip(1), (first, second) => $"{first} {second}"))
            .Where(part => part.Length > 0 && StorytellingIntentResolver.ContainsPhrase(asked, part)).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// AI đôi khi viết sai dấu một chữ của truyện ("gốm sụ" thay cho "gốm sứ"), đọc lên nghe rất lạ. Chữ không hề có trong truyện mà
    /// chỉ khác dấu với đúng một chữ truyện đặt cạnh cùng hai chữ (trước và sau, hay hai chữ trước ở cuối câu) thì viết lại như truyện.
    /// Một chữ cạnh giống nhau thì chưa đủ: "quý Miu lắm" không phải là "Miu làm".
    /// </summary>
    public static GroundedAnswerDraft? SpelledAsTold(GroundedAnswerDraft? draft, GroundedAnswerRequest request)
    {
        if (draft?.Claims is not { Count: > 0 } || draft.Status == GroundedAnswerStatuses.Chat || request.HeardSentences is not { Count: > 0 } heard) return draft;
        var told = heard.Select(sentence => WordsOf(sentence.Text)).ToArray();
        var known = told.SelectMany(words => words).Concat(WordsOf($"{request.Utterance} {request.OtherHearing}")).ToHashSet(StringComparer.Ordinal);
        return draft with { Claims = [.. draft.Claims.Select(claim => claim is null ? claim! : claim with { Text = Respell(claim.Text) })] };

        string Respell(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = text.Normalize(NormalizationForm.FormC);
            var words = Word().Matches(text).ToArray();
            var fixedText = new StringBuilder(text);
            for (var at = words.Length - 1; at > 0; at--)
            {
                var word = words[at].Value;
                if (char.IsUpper(word[0]) || known.Contains(word)) continue;
                var bare = WithoutTones(word);
                var previous = words[at - 1].Value.ToLowerInvariant();
                var next = at + 1 < words.Length && text[words[at].Index + words[at].Length] == ' ' ? words[at + 1].Value.ToLowerInvariant() : null;
                var beforeThat = next is null && at > 1 ? words[at - 2].Value.ToLowerInvariant() : null;
                if (next is null && beforeThat is null) continue;
                var written = told.SelectMany(line => Enumerable.Range(1, Math.Max(0, line.Length - 1))
                        .Where(i => line[i - 1] == previous && WithoutTones(line[i]) == bare && (next is null ? i > 1 && line[i - 2] == beforeThat : i + 1 < line.Length && line[i + 1] == next))
                        .Select(i => line[i])).Distinct(StringComparer.Ordinal).ToArray();
                if (written is [var right]) fixedText.Remove(words[at].Index, word.Length).Insert(words[at].Index, right);
            }
            return fixedText.ToString();
        }
    }

    private static string[] WordsOf(string text) =>
        Word().Matches(text.Normalize(NormalizationForm.FormC)).Select(match => match.Value.ToLowerInvariant()).ToArray();

    private static string WithoutTones(string word) => string.Concat(word.Normalize(NormalizationForm.FormD)
        .Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)).Replace('đ', 'd');
}
