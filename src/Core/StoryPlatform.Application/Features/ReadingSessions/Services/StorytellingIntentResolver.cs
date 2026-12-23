using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>
/// Phân giải ý định hội thoại tiếng Việt theo quy tắc xác định từ kết quả ASR,
/// chỉ chấp nhận các ý định trong allowlist và kiểm tra ngưỡng tin cậy.
/// </summary>
public static partial class StorytellingIntentResolver
{
    public const double MinAverageConfidence = 0.65;
    public const double MinWordConfidence = 0.50;

    private static readonly string[] FutureSpoilerPatterns =
    [
        "chuyện gì sẽ xảy ra", "tiếp theo là gì", "sau đó chuyện gì",
        "kết thúc", "cuối truyện", "đoạn sau", "cảnh sau", "về sau", "sắp xảy ra",
        "rồi sao nữa", "sau đó thì sao", "tiếp theo thế nào", "tiếp theo thì sao", "tiếp theo sẽ"
    ];

    private static readonly string[] AfterSomethingEndings = [" rồi sao nữa", " sau đó thì sao"];

    private static readonly string[] RepeatPatterns =
    [
        "kể lại", "đọc lại", "nghe lại", "lặp lại", "nhắc lại đoạn"
    ];

    private static readonly string[] SlowDownPatterns =
    [
        "kể chậm", "đọc chậm", "chậm lại", "chậm thôi", "chậm hơn"
    ];

    private static readonly string[] SpeedUpPatterns =
    [
        "kể nhanh", "đọc nhanh", "nhanh lên", "nhanh hơn"
    ];

    private static readonly string[] PausePatterns =
    [
        "tạm dừng", "chờ con", "chờ em", "đợi con", "đợi em", "khoan đã", "dừng một chút"
    ];

    private static readonly string[] ResumePatterns =
    [
        "kể tiếp", "đọc tiếp", "nghe tiếp", "tiếp tục đi", "tiếp tục"
    ];

    private static readonly string[] StopPatterns =
    [
        "không muốn nghe nữa", "không muốn nghe tiếp", "không nghe tiếp nữa", "đừng kể nữa", "đừng kể tiếp",
        "dừng nghe", "tắt giọng", "thôi không nghe"
    ];

    /// <summary>Từ phủ định đứng ngay trước một lệnh (tối đa hai từ) làm lệnh đó không còn là yêu cầu.</summary>
    private static readonly IReadOnlySet<string> NegationWords =
        new HashSet<string>(StringComparer.Ordinal) { "không", "đừng", "chẳng", "chả", "chưa" };

    private const int NegationLookbackWords = 2;

    private static readonly string[] AfraidPatterns =
    [
        "hơi sợ", "con sợ", "em sợ", "sợ quá", "sợ lắm", "đáng sợ"
    ];

    private static readonly string[] DeclinePatterns =
    [
        "không muốn", "không đâu", "đừng mở", "không mở", "không đồng ý", "thôi ạ", "thôi nhé"
    ];

    private static readonly string[] SkipPatterns =
    [
        "bỏ qua", "không trả lời"
    ];

    private static readonly string[] AgreePatterns =
    [
        "mở đi", "đồng ý", "có ạ", "đi thôi", "con muốn", "em muốn", "vâng", "được ạ", "nghe đi"
    ];

    private static readonly string[] ParticipatePatterns =
    [
        "con đoán", "em đoán", "theo con", "theo em"
    ];

    private static readonly string[] WordMeaningMarkers =
    [
        "có nghĩa là gì", "nghĩa là gì", "có nghĩa là", "là gì", "nghĩa là", "là cái gì", "là con gì", "là sao"
    ];

    private static readonly string[] RecapPatterns =
    [
        "vừa xảy ra", "tóm tắt", "vừa rồi có gì", "vừa nãy có gì", "chuyện gì vừa",
        "đoạn này kể những gì", "đoạn này kể gì", "đoạn này kể về gì",
        "đoạn vừa rồi kể những gì", "đoạn vừa rồi kể gì", "nãy giờ kể gì", "nãy giờ kể những gì", "nãy giờ có gì"
    ];

    private static readonly string[] CharacterInfoMarkers =
    [
        "là ai", "nhân vật nào"
    ];

    private static readonly string[] ExplainMarkers =
    [
        "vì sao", "tại sao", "chưa hiểu", "không hiểu", "giải thích", "sao lại"
    ];

    /// <summary>Dấu hiệu bé đang hỏi về truyện: khi có, các từ giống lệnh trong câu chỉ là nội dung câu hỏi.</summary>
    private static readonly string[] QuestionMarkers =
    [
        "vì sao", "tại sao", "sao lại", "sao mà", "là gì", "là ai", "ai là", "ai đã", "làm gì", "cái gì", "điều gì",
        "chuyện gì", "như thế nào", "ở đâu", "đi đâu", "bạn nào", "có phải", "phải không", "muốn hỏi", "muốn biết",
        "con hỏi", "em hỏi"
    ];

    /// <summary>Lời gọi, lời xin trước một lệnh: "cô ơi kể chậm lại", "con muốn nghe lại".</summary>
    private static readonly IReadOnlySet<string> CommandLeadWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "cô", "chú", "bạn", "người", "ơi", "ạ", "à", "ừ", "dạ", "vâng", "con", "em", "mình", "muốn", "cho", "hãy", "làm", "ơn", "giúp"
    };

    private static readonly string[] LeadingSubjectPrefixes =
    [
        "bạn", "chú", "cô", "bác", "ông", "bà", "cái", "chiếc", "con", "từ", "chữ", "hỏi", "về"
    ];

    [GeneratedRegex(@"[^\p{L}\p{N}\p{M}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonWordRegex();

    /// <summary>
    /// "Dừng lại", "dừng kể nhé": chỉ là lệnh khi cả câu không còn nội dung khác, vì nhân vật trong truyện cũng hay "dừng lại".
    /// </summary>
    [GeneratedRegex(@"^(?:(?:kể chuyện|người kể|tale|bạn|cô|chú|ơi|con|em|mình|muốn|cho|hãy|thôi) )*(?:dừng|ngừng)(?: (?:lại|kể|đọc|nghe|chuyện|truyện|chút|một|đi|nhé|nha|ạ|thôi|đã))*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainStopRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    public static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var collapsed = NonWordRegex().Replace(value.Normalize(NormalizationForm.FormC).ToLowerInvariant(), " ");
        return MultiSpaceRegex().Replace(collapsed, " ").Trim();
    }

    public static bool ContainsFutureSpoilerCue(string? text)
    {
        var normalized = NormalizeText(text);
        return normalized.Length > 0 && AsksAboutTheFuture(normalized);
    }

    public static (string Intent, string? TargetText) ResolveFromSpeech(
        IReadOnlyList<RecognizedWord> words, IReadOnlyList<string> heardVocabTerms) =>
        ResolveFromSpeech(words, heardVocabTerms, out _);

    internal static (string Intent, string? TargetText) ResolveFromSpeech(
        IReadOnlyList<RecognizedWord> words, IReadOnlyList<string> heardVocabTerms, out string? transcript)
    {
        transcript = null;
        if (words.Count == 0 || words.Any(word => word.Confidence is not (>= 0 and <= 1)))
        {
            return (StorytellingIntents.Unknown, null);
        }

        var minConfidence = words.Min(word => word.Confidence!.Value);
        var avgConfidence = words.Average(word => word.Confidence!.Value);
        if (avgConfidence < MinAverageConfidence || minConfidence < MinWordConfidence)
        {
            return (StorytellingIntents.Unknown, null);
        }

        var text = string.Join(' ', words.Select(word => word.Text));
        if (NormalizeText(text).Length == 0)
        {
            return (StorytellingIntents.Unknown, null);
        }
        transcript = text;
        return ResolveText(text, heardVocabTerms);
    }

    /// <summary>Như trên khi đã có chữ, không xét độ tin cậy từng chữ.</summary>
    internal static (string Intent, string? TargetText) ResolveText(string text, IReadOnlyList<string> heardVocabTerms)
    {
        var normalized = NormalizeText(text);
        if (normalized.Length == 0) return (StorytellingIntents.Unknown, null);

        if (StorytellingTopicMatcher.MatchSafety(normalized) is { } safety)
            return (StorytellingIntents.FixedReply, safety.Key);

        if (AsksAboutTheFuture(normalized))
            return (StorytellingIntents.FutureSpoiler, normalized);

        var command = IsStoryQuestion(normalized) ? null : ResolveCommand(normalized);
        if (command is { } playback && PlaybackIntents.Contains(playback.Intent))
            return playback;
        if (ResolveTopic(normalized) is { } topic)
            return topic;
        if (command is { } answer)
            return answer;

        return ResolveContentQuestion(normalized, heardVocabTerms);
    }

    /// <summary>
    /// Câu hỏi về truyện ("vì sao rùa chạy nhanh hơn thỏ") chứ không phải lệnh cho người kể. Câu mở đầu bằng lệnh phát
    /// ("kể tiếp xem chuyện gì") và lời xin "… được không" vẫn là lệnh; bé nói mình sợ thì được trấn an trước.
    /// </summary>
    private static bool IsStoryQuestion(string normalized)
    {
        var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lead = 0;
        while (lead < words.Length && CommandLeadWords.Contains(words[lead])) lead++;
        var body = string.Join(' ', words[lead..]);
        if (PlaybackCommands.Any(phrase => $"{body} ".StartsWith($"{phrase} ", StringComparison.Ordinal)))
            return false;
        if (new[] { "con sợ", "em sợ", "con hơi sợ", "em hơi sợ", "con đoán", "em đoán" }
            .Any(phrase => $"{normalized} ".StartsWith($"{phrase} ", StringComparison.Ordinal)))
            return false;
        if (StorytellingQuestionKinds.AsksWhyWithBareSao(normalized) || normalized.StartsWith("ai ", StringComparison.Ordinal)
            || ContainsAnyPhrase(normalized, QuestionMarkers))
            return true;

        var end = words.Length;
        while (end > 0 && words[end - 1] is "ạ" or "vậy" or "thế" or "nhỉ" or "hả") end--;
        // "Bút chì có … không": hỏi có/không về truyện.
        var asksYesNo = end > 2 && words[end - 1] == "không" && words[end - 2] != "được"
                        && Array.IndexOf(words, "có", 1, end - 2) > 0;
        return asksYesNo && !(words[0] is "con" or "em" or "có");
    }

    private static readonly string[] PlaybackCommands =
        [.. RepeatPatterns, .. SlowDownPatterns, .. SpeedUpPatterns, .. PausePatterns, .. ResumePatterns, .. StopPatterns];

    /// <summary>Động từ đứng ngay trước "đoạn/trang…" khi bé xin nghe một đoạn cụ thể.</summary>
    private static readonly string[] PageCommandPhrases =
        [.. new[] { "nghe", "kể", "đọc", "mở", "về", "lại", "sang", "tiếp", "từ" }
            .SelectMany(verb => StorytellingPageRequest.Nouns.Select(noun => $"{verb} {noun}"))];

    private static readonly IReadOnlySet<string> PlaybackIntents = new HashSet<string>(StringComparer.Ordinal)
    {
        StorytellingIntents.Repeat, StorytellingIntents.SlowDown, StorytellingIntents.SpeedUp,
        StorytellingIntents.Pause, StorytellingIntents.Resume, StorytellingIntents.Stop
    };

    private static readonly IReadOnlySet<string> GoingWords = new HashSet<string>(StringComparer.Ordinal) { "quay", "trở", "lùi", "tua" };

    /// <summary>
    /// Vế câu mở đầu bằng lệnh phát ("kể chậm lại nhé", "quay về đoạn 1"). "Cáo dừng nghe" có chữ của lệnh nhưng kể về nhân vật.
    /// </summary>
    internal static bool IsLeadingPlaybackCommand(string normalized)
    {
        var body = string.Join(' ', normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SkipWhile(word => CommandLeadWords.Contains(word) || GoingWords.Contains(word)));
        return (PlaybackCommands.Concat(PageCommandPhrases).Any(phrase => $"{body} ".StartsWith($"{phrase} ", StringComparison.Ordinal))
                || StorytellingPageRequest.IsMove(normalized, needsVerb: true))
               && ResolveCommand(normalized) is { } command && PlaybackIntents.Contains(command.Intent);
    }

    /// <summary>
    /// Chỉ nhận lệnh phát (nghe lại, chậm, nhanh, dừng, kể tiếp) và câu có lời đáp định sẵn từ chữ không có độ tin cậy: nghe nhầm
    /// thì vô hại. Câu hỏi về truyện phải được nghe chắc, nên trả null.
    /// </summary>
    internal static (string Intent, string? TargetText)? ResolvePlaybackCommand(string? text)
    {
        var normalized = NormalizeText(text);
        if (normalized.Length == 0) return null;
        if (StorytellingTopicMatcher.MatchSafety(normalized) is { } safety)
            return (StorytellingIntents.FixedReply, safety.Key);
        if (AsksAboutTheFuture(normalized)) return null;
        if (!IsStoryQuestion(normalized) && ResolveCommand(normalized) is { } command && PlaybackIntents.Contains(command.Intent))
            return command;
        return StorytellingTopicMatcher.Match(normalized) is { } reply ? (StorytellingIntents.FixedReply, reply.Key) : null;
    }

    /// <summary>
    /// "Rồi sao nữa" trống không là hỏi phần sau. "Chạm vào giọt sương rồi sao nữa" là hỏi kết quả của một việc cụ thể: để bước
    /// trả lời tìm trong phần đã nghe, chưa nghe thì cũng không có gì để lộ.
    /// </summary>
    private static bool AsksAboutTheFuture(string normalized)
    {
        foreach (var ending in AfterSomethingEndings)
            if (normalized.EndsWith(ending, StringComparison.Ordinal)
                && StorytellingResponseBankMatcher.ContentTokens(normalized[..^ending.Length]).Distinct().Count() >= 2)
                normalized = normalized[..^ending.Length].Trim();
        return ContainsAnyPhrase(normalized, FutureSpoilerPatterns);
    }

    /// <summary>Câu chỉ có nghĩa khi nói với người kể: lệnh phát, hỏi đoạn, tên truyện, số trang, nhân vật.</summary>
    internal static bool IsStorytellerRequest(string said)
    {
        // Ở đây chỉ cần biết bé đang hỏi về một đoạn đã qua, chưa cần biết là đoạn mấy.
        var normalized = StorytellingPageRequest.NamePages(said, new StorytellingPagePosition(2, 1, Last: 3, Next: 3, LeftOff: 3, Asked: 1));
        return normalized.Length > 0
            && (ResolveCommand(normalized) is { } command && PlaybackIntents.Contains(command.Intent)
                || StorytellingTopicMatcher.AsksSectionContent(normalized) || StorytellingTopicMatcher.AsksTitle(normalized)
                || StorytellingTopicMatcher.AsksStoryContent(normalized)
                || StorytellingTopicMatcher.AsksProgress(normalized) || StorytellingTopicMatcher.AsksCharacters(normalized));
    }

    /// <summary>"Em muốn nghe", "con muốn hỏi": bé ngừng giữa câu, chưa nói muốn gì.</summary>
    [GeneratedRegex(@"^(?:(?:dạ|vâng|ơi|à|ờ|tale) )*(?:con|em|mình|tớ) (?:muốn|xin|cần)(?: (?:hỏi|nghe|biết|xem|nói|tale|là|ạ))*$", RegexOptions.CultureInvariant)]
    private static partial Regex UnfinishedWantRegex();

    internal static bool IsUnfinishedRequest(string? text) => UnfinishedWantRegex().IsMatch(NormalizeText(text));

    private static (string Intent, string? TargetText)? ResolveTopic(string normalized)
    {
        if (StorytellingTopicMatcher.AsksSectionContent(normalized)) return (StorytellingIntents.SectionContent, normalized);
        if (StorytellingTopicMatcher.AsksTitle(normalized)) return (StorytellingIntents.StoryTitle, null);
        if (StorytellingTopicMatcher.AsksStoryContent(normalized)) return (StorytellingIntents.StoryContent, null);
        if (StorytellingTopicMatcher.AsksProgress(normalized)) return (StorytellingIntents.StoryProgress, null);
        if (StorytellingTopicMatcher.Match(normalized) is { } reply) return (StorytellingIntents.FixedReply, reply.Key);
        return StorytellingTopicMatcher.AsksCharacters(normalized) ? (StorytellingIntents.StoryCharacters, null) : null;
    }

    /// <summary>"Con muốn" một mình hoặc muốn nghe/mở là đồng ý với lời mời; "con muốn đi chơi" thì không.</summary>
    private static bool IsAgreement(string normalized)
    {
        if (!ContainsAffirmedPhrase(normalized, AgreePatterns)) return false;
        if (ContainsAffirmedPhrase(normalized, [.. AgreePatterns.Except(WantPhrases)])) return true;
        var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var after = Array.LastIndexOf(words, "muốn") + 1;
        return after >= words.Length || words[after] is "ạ" or "nghe" or "mở" or "xem" or "thử" or "có" or "chứ" or "lắm" or "nữa" or "biết";
    }

    private static readonly string[] WantPhrases = ["con muốn", "em muốn"];

    /// <summary>Hỏi nghĩa một từ ("san hô là cái gì"), không phải hỏi nội dung ("món quà của rùa là gì").</summary>
    internal static bool AsksForAWord(string? text)
    {
        var normalized = NormalizeText(text);
        if (ContainsPhrase(normalized, "nghĩa là")) return true;
        var target = ExtractBeforeMarker(normalized, WordMeaningMarkers);
        return !string.IsNullOrWhiteSpace(target) && target.Split(' ').Length <= 3 && !ContainsPhrase(target, "của");
    }

    /// <summary>Chữ nghe được rõ ràng là câu hỏi về truyện.</summary>
    internal static bool IsStoryQuestionText(string? text) =>
        NormalizeText(text) is { Length: > 0 } normalized && IsStoryQuestion(normalized);

    private static (string Intent, string? TargetText)? ResolveCommand(string normalized)
    {
        // Lệnh dừng chứa sẵn phủ định ("không muốn nghe tiếp") nên xét trước các lệnh phát.
        if (ContainsAnyPhrase(normalized, StopPatterns))
            return (StorytellingIntents.Stop, null);

        // Các lệnh dưới chỉ tính khi không bị phủ định: "con không muốn nghe tiếp" không phải RESUME.
        var pageTarget = StorytellingPageRequest.Parse(normalized).Count > 0 ? normalized : null;
        if (ContainsAffirmedPhrase(normalized, RepeatPatterns))
            return (StorytellingIntents.Repeat, pageTarget);

        if (ContainsAffirmedPhrase(normalized, SlowDownPatterns))
            return (StorytellingIntents.SlowDown, null);

        if (ContainsAffirmedPhrase(normalized, SpeedUpPatterns))
            return (StorytellingIntents.SpeedUp, null);

        // "Cho con nghe đoạn 2", "chuyển tới trang 1": xin nghe đúng đoạn đó dù không có chữ "lại".
        if (pageTarget is not null && (ContainsAffirmedPhrase(normalized, PageCommandPhrases) || StorytellingPageRequest.IsMove(normalized)))
            return (StorytellingIntents.Repeat, pageTarget);

        if (ContainsAffirmedPhrase(normalized, PausePatterns) || PlainStopRegex().IsMatch(normalized))
            return (StorytellingIntents.Pause, null);

        if (ContainsAffirmedPhrase(normalized, ResumePatterns))
            return (StorytellingIntents.Resume, null);

        if (ContainsAffirmedPhrase(normalized, AfraidPatterns))
            return (StorytellingIntents.Afraid, null);

        if (ContainsAnyPhrase(normalized, DeclinePatterns))
            return (StorytellingIntents.Decline, null);

        if (ContainsAnyPhrase(normalized, SkipPatterns))
            return (StorytellingIntents.Skip, null);

        if (IsAgreement(normalized))
            return (StorytellingIntents.Agree, null);

        if (ContainsAffirmedPhrase(normalized, ParticipatePatterns))
            return (StorytellingIntents.Participate, normalized);

        return null;
    }

    internal static (string Intent, string? TargetText) ResolveContentQuestion(
        string normalized, IReadOnlyList<string> heardVocabTerms)
    {
        if (ContainsAnyPhrase(normalized, WordMeaningMarkers))
        {
            var beforeMarker = ExtractBeforeMarker(normalized, WordMeaningMarkers);
            var explicitMeaningCue = ContainsPhrase(normalized, "có nghĩa là")
                                     || ContainsPhrase(normalized, "nghĩa là")
                                     || ContainsPhrase(normalized, "từ")
                                     || ContainsPhrase(normalized, "chữ");
            var vocabMatch = heardVocabTerms
                .Select(term => (Raw: term, Normalized: NormalizeText(term)))
                .Where(pair => pair.Normalized.Length > 0
                               && ContainsPhrase(normalized, pair.Normalized)
                               && (explicitMeaningCue
                                   || string.IsNullOrWhiteSpace(beforeMarker)
                                   || ChildStorytellingService.IsDirectVocabularyQuery(beforeMarker, pair.Raw)))
                .OrderByDescending(pair => pair.Normalized.Length)
                .Select(pair => pair.Raw)
                .FirstOrDefault();

            var target = vocabMatch ?? beforeMarker;
            return (StorytellingIntents.WordMeaning, string.IsNullOrWhiteSpace(target) ? null : target);
        }

        if (ContainsAnyPhrase(normalized, RecapPatterns))
            return (StorytellingIntents.Recap, null);

        if (ContainsAnyPhrase(normalized, CharacterInfoMarkers))
        {
            var target = ExtractBeforeMarker(normalized, CharacterInfoMarkers);
            return (StorytellingIntents.CharacterInfo, string.IsNullOrWhiteSpace(target) ? null : target);
        }

        if (ContainsAnyPhrase(normalized, ExplainMarkers) || StorytellingQuestionKinds.AsksWhyWithBareSao(normalized))
        {
            var target = StripLeadingAskPrefixes(normalized);
            return (StorytellingIntents.Explain, string.IsNullOrWhiteSpace(target) ? normalized : target);
        }

        // Nghe rõ nhưng không khớp từ khóa: giữ câu đã chuẩn hoá để tìm trong kho câu trả lời đã duyệt.
        return (StorytellingIntents.Unknown, normalized);
    }

    private static bool ContainsAnyPhrase(string normalizedText, IReadOnlyList<string> phrases) =>
        phrases.Any(phrase => ContainsPhrase(normalizedText, phrase));

    /// <summary>
    /// Có ít nhất một lần cụm từ xuất hiện mà không có từ phủ định trong hai từ đứng ngay trước nó.
    /// </summary>
    private static bool ContainsAffirmedPhrase(string normalizedText, IReadOnlyList<string> phrases)
    {
        var words = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var phrase in phrases)
        {
            var phraseWords = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (phraseWords.Length == 0 || phraseWords.Length > words.Length) continue;

            for (var start = 0; start + phraseWords.Length <= words.Length; start++)
            {
                if (!words.AsSpan(start, phraseWords.Length).SequenceEqual(phraseWords)) continue;

                var lookbackFrom = Math.Max(0, start - NegationLookbackWords);
                var negated = false;
                for (var i = lookbackFrom; i < start; i++)
                {
                    if (NegationWords.Contains(words[i])) { negated = true; break; }
                }

                if (!negated) return true;
            }
        }

        return false;
    }

    public static bool ContainsPhrase(string normalizedText, string normalizedPhrase)
    {
        if (string.IsNullOrEmpty(normalizedText) || string.IsNullOrEmpty(normalizedPhrase))
            return false;

        return $" {normalizedText} ".Contains($" {normalizedPhrase} ", StringComparison.Ordinal);
    }

    private static string? ExtractBeforeMarker(string normalized, IReadOnlyList<string> markers)
    {
        foreach (var marker in markers)
        {
            var index = normalized.IndexOf(marker, StringComparison.Ordinal);
            if (index <= 0) continue;
            var candidate = normalized[..index].Trim();
            candidate = StripLeadingAskPrefixes(candidate);
            if (candidate.Length > 0) return candidate;
        }

        return null;
    }

    private static string StripLeadingAskPrefixes(string normalized)
    {
        var current = normalized.Trim();
        foreach (var prefix in new[] { "cho con hỏi ", "cho em hỏi ", "con hỏi ", "em hỏi " })
        {
            if (current.StartsWith(prefix, StringComparison.Ordinal))
            {
                current = current[prefix.Length..].Trim();
            }
        }

        foreach (var prefix in LeadingSubjectPrefixes)
        {
            var candidate = $"{prefix} ";
            if (current.StartsWith(candidate, StringComparison.Ordinal) && current.Length > candidate.Length + 1)
            {
                // Giữ nguyên cụm như "bạn thỏ" khi người dùng hỏi nhân vật nếu chỉ có 2 từ; chỉ bỏ "từ"/"chữ"/"về".
                if (prefix is "từ" or "chữ" or "về" or "hỏi")
                {
                    current = current[candidate.Length..].Trim();
                }
            }
        }

        return current;
    }
}
