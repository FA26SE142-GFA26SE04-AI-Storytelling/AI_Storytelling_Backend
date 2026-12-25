using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record GroundedVerificationResult(
    bool IsValid,
    string? VerifiedText,
    IReadOnlyList<string> CitedFactIds,
    string FailureReason,
    IReadOnlyList<GroundedAnswerClaim>? VerifiedClaims = null);

/// <summary>
/// Kiểm tra đầu ra Gemini trước khi đưa sang TTS:
/// - Kiểm tra trạng thái, độ dài, an toàn cho trẻ.
/// - Kiểm tra mọi mã dữ kiện đều thuộc tập dữ kiện đã duyệt trong phạm vi đã nghe.
/// - Kiểm tra từng ý có thực sự được dữ kiện hỗ trợ: chặn trường hợp mã dữ kiện hợp lệ nhưng tự thêm
///   nhân vật, nguyên nhân, bài học hoặc chi tiết ngoài/chưa nghe của truyện.
/// </summary>
public static partial class StorytellingGroundedAnswerVerifier
{
    /// <summary>Đủ cho ba câu ngắn: câu hỏi nhiều ý được đáp mỗi ý một câu.</summary>
    public const int MaxAnswerLength = 360;
    public const int MaxClaims = 3;
    private const int MaxUnsupportedTokensPerClaim = 3;
    private const double MinClaimSupportRatio = 0.65;

    private static readonly RuleBasedInputGuardrail Guardrail = new();

    private static readonly string[] LessonMarkers =
    [
        "bài học", "ý nghĩa", "dạy chúng ta", "dạy em", "dạy bé",
        "nhắc chúng ta", "nhắc em", "nhắc nhở", "giúp chúng ta hiểu",
        "chúng ta nên", "chúng ta phải", "chúng mình nên", "các bạn nên", "em nên", "bé nên",
        "qua câu chuyện", "khuyên chúng ta", "rút ra"
    ];

    private static readonly string[] NegationTokens =
    [
        "không", "chưa", "chẳng", "chả", "đừng"
    ];

    private static readonly string[] CausalMarkers =
    [
        "bởi vì", "tại vì", "cho nên", "vì vậy", "vì thế", "nhờ vậy", "nhờ thế", "vì", "do", "nên",
        "khiến", "làm cho", "tại"
    ];

    /// <summary>Từ chức năng / sắc thái kể chuyện tự nhiên không mang nội dung sự kiện, nhân vật hay bài học mới.
    /// Cố ý KHÔNG đưa từ phủ định ("không", "chưa") và "bị" vào đây để tránh lọt đảo nghĩa hoặc thêm sự việc bịa.</summary>
    private static readonly IReadOnlySet<string> DiscourseFillers = new HashSet<string>(StringComparer.Ordinal)
    {
        "em", "con", "mình", "nhé", "nha", "ơi", "ạ", "đấy", "đó", "này", "rất", "thật", "lắm", "quá",
        "nhiều", "hơn", "nhất", "cùng", "nhau", "luôn", "vẫn", "còn", "chỉ", "đều", "cũng", "đã", "đang",
        "sẽ", "là", "có", "được", "bởi", "cho", "với", "về", "từ", "tại", "ở", "của", "đoạn",
        "trong", "ngoài", "trên", "dưới", "lúc", "khi", "sau", "trước", "rồi", "thì", "mà", "và", "hay",
        "hoặc", "nhưng", "nên", "vì", "để", "nhờ", "cách", "điều", "việc", "chuyện", "câu", "truyện",
        "bạn", "chú", "cô", "bác", "anh", "chị", "bé", "người", "mọi", "những", "các", "một", "hai",
        "nhân", "vật", "cả", "lại", "ra", "vào", "lên", "xuống", "đi", "đến", "tới", "thấy", "biết", "hiểu", "rằng",
        "chính", "đây", "kia", "ấy", "nào", "đâu", "sao", "gì", "ai", "vừa", "mới", "hãy", "thế", "như", "vậy",
        "chúng", "ta", "cậu", "nó", "họ", "tớ", "mỗi", "tất", "nhỉ", "thôi", "sự", "trở", "thành", "làm"
    };

    private static readonly IReadOnlySet<string> IgnoredCapitalizedWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Em", "Con", "Mình", "Bạn", "Truyện", "Câu", "Chuyện", "Bài", "Vì", "Khi", "Sau", "Nhờ", "Ở", "Trong",
        "Thật", "Rất", "Đúng", "Vâng", "Lúc", "Nhưng", "Cả", "Hai", "Một", "Từ", "Theo", "Qua", "Hãy",
        "Chính", "Điều", "Việc", "Đó", "Đây", "Nên", "Do", "Bởi", "Người", "Các", "Những",
        "Cậu", "Cô", "Chú", "Bác", "Anh", "Chị", "Bé", "Ngôi", "Bức", "Trang", "Chiếc", "Hành", "Sự",
        "Tài", "Mỗi", "Tại", "Để", "Không", "Chưa", "Nếu", "Tuy", "Họ", "Chúng", "Tất", "Mọi", "Ngoài",
        "Nhân", "Trên", "Dưới", "Trước", "Về", "Với", "Cùng", "Rồi", "Thế", "Nhớ", "Biết"
    };

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordTokenRegex();

    [GeneratedRegex(@"[\[\(]\s*[fs]\d+(?:\s*,\s*[fs]\d+)*\s*[\]\)]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex InlineFactCitationRegex();

    /// <param name="summarizesStory">
    /// Lời tóm tắt truyện, còn bộ kiểm tra độc lập đọc lại với mọi điều đã nghe: căn cứ là cả phần đã nghe chứ không chỉ vài câu được dẫn, và
    /// một chữ thường ("giúp", "tìm") tình cờ có ở phần sau không phải lộ truyện. Tên chưa gặp, phủ định, bài học tự thêm vẫn bị chặn.
    /// </param>
    public static GroundedVerificationResult VerifyDeterministic(
        GroundedAnswerDraft? draft,
        IReadOnlyList<StorytellingFactState> selectedFacts,
        IReadOnlyList<StorytellingFactState> unheardFacts,
        string normalizedUnheardStoryText,
        string sanitizedUtterance,
        string normalizedHeardStoryText = "",
        IReadOnlyList<GroundedSentenceInput>? heardSentences = null,
        bool allowAntecedentContext = false,
        bool causeIsCheckedLater = false,
        bool summarizesStory = false)
    {
        if (draft is null)
            return Fail("EMPTY_DRAFT");
        if (!string.Equals(draft.Status, GroundedAnswerStatuses.Answered, StringComparison.Ordinal))
            return Fail($"STATUS_{draft.Status}");
        if (draft.Claims is null || draft.Claims.Count == 0 || draft.Claims.Count > MaxClaims)
            return Fail("INVALID_CLAIM_COUNT");

        var factsById = selectedFacts.ToDictionary(f => f.FactId, StringComparer.OrdinalIgnoreCase);
        var sentencesById = (heardSentences ?? []).ToDictionary(s => s.SentenceId, StringComparer.OrdinalIgnoreCase);
        var heardKnownTokens = BuildFactTokenSet(selectedFacts);
        if (heardSentences is { Count: > 0 })
            heardKnownTokens.UnionWith(SubstantiveTokens(string.Join(' ', heardSentences.Select(s => s.Text))));
        if (!string.IsNullOrWhiteSpace(normalizedHeardStoryText))
            heardKnownTokens.UnionWith(SubstantiveTokens(normalizedHeardStoryText));
        var unheardTokens = BuildUnheardTokenSet(unheardFacts, normalizedUnheardStoryText, heardKnownTokens);

        // Chữ chính bé vừa nói ("khóc") mà truyện kể bằng chữ khác ở phần đã nghe thì không phải lộ truyện. Chỉ bỏ qua khi còn bộ
        // kiểm tra độc lập, vốn chỉ đọc phần đã nghe.
        if (allowAntecedentContext)
            unheardTokens = unheardTokens.Except(SubstantiveTokens(StorytellingIntentResolver.NormalizeText(sanitizedUtterance)))
                .Except(ConnectingWords)
                .ToHashSet(StringComparer.Ordinal);

        summarizesStory &= allowAntecedentContext && heardSentences is { Count: > 0 };
        if (summarizesStory) unheardTokens = new HashSet<string>(StringComparer.Ordinal);
        // Chữ mà truyện cũng viết thường thì khi đứng đầu câu không phải tên: "Cuối cùng", "Bóng tối".
        IReadOnlySet<string> ordinaryWords = allowAntecedentContext
            ? (heardSentences ?? []).SelectMany(s => WordTokenRegex().Matches(s.Text).Select(match => match.Value))
                .Where(word => char.IsLower(word[0])).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        var cleanedClaims = new List<string>(draft.Claims.Count);
        var verifiedClaims = new List<GroundedAnswerClaim>(draft.Claims.Count);
        var allCitedIds = new List<string>();
        var allCitedSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var claim in draft.Claims)
        {
            if (claim is null || claim.FactIds is null || claim.FactIds.Count == 0)
                return Fail("CLAIM_MISSING_FACT_IDS");

            var cleanText = CleanAndCheckSafety(claim.Text);
            if (cleanText is null)
                return Fail("CLAIM_UNSAFE_OR_EMPTY");

            var citedFacts = new List<StorytellingFactState>(claim.FactIds.Count);
            var citedSentences = new List<GroundedSentenceInput>(claim.FactIds.Count);
            var trimmedIds = new List<string>(claim.FactIds.Count);
            foreach (var rawId in claim.FactIds)
            {
                var id = rawId?.Trim();
                if (string.IsNullOrEmpty(id))
                    return Fail("INVALID_OR_UNHEARD_FACT_ID");

                if (factsById.TryGetValue(id, out var fact))
                {
                    if (!fact.IsApproved)
                        return Fail("UNAPPROVED_FACT_ID");
                    citedFacts.Add(fact);
                    trimmedIds.Add(fact.FactId);
                    if (allCitedSet.Add(fact.FactId)) allCitedIds.Add(fact.FactId);
                }
                else if (sentencesById.TryGetValue(id, out var sent))
                {
                    citedSentences.Add(sent);
                    trimmedIds.Add(sent.SentenceId);
                    if (allCitedSet.Add(sent.SentenceId)) allCitedIds.Add(sent.SentenceId);
                }
                else
                {
                    return Fail("INVALID_OR_UNHEARD_FACT_ID");
                }
            }

            var namedBefore = new List<string>();
            if (allowAntecedentContext && heardSentences is { Count: > 1 } && citedSentences.Count > 0)
            {
                var citedText = StorytellingIntentResolver.NormalizeText(string.Join(' ',
                    citedFacts.Select(f => $"{f.Title} {f.Statement}").Concat(citedSentences.Select(s => s.Text))));
                var missingNames = ExtractCapitalizedEntities(cleanText)
                    .Select(StorytellingIntentResolver.NormalizeText).Distinct(StringComparer.Ordinal)
                    .Where(name => !StorytellingIntentResolver.ContainsPhrase(citedText, name))
                    .ToArray();

                // Truyện gọi "cậu", "bác" suốt nhiều câu sau khi nêu tên. Tên gần nhất phía trước (cùng cảnh hoặc cảnh liền trước)
                // được chấp nhận, và mọi câu từ đó tới câu dẫn được đưa cho bộ kiểm tra độc lập để xác định ai làm việc đó.
                var directlyCited = citedSentences.Select(s => s.SentenceId).ToHashSet(StringComparer.Ordinal);
                var context = new SortedSet<int>();
                foreach (var name in missingNames)
                {
                    var nearest = Enumerable.Range(0, heardSentences.Count)
                        .Where(at => directlyCited.Contains(heardSentences[at].SentenceId))
                        .Select(at => (At: at, From: LastMention(heardSentences, name, at)))
                        .Where(found => found.From >= 0).OrderBy(found => found.At - found.From).FirstOrDefault((At: -1, From: -1));
                    if (nearest.From < 0) continue;
                    namedBefore.Add(name);
                    context.UnionWith(Enumerable.Range(nearest.From, nearest.At - nearest.From));
                }

                foreach (var id in context.Select(at => heardSentences[at].SentenceId).Where(id => !trimmedIds.Contains(id, StringComparer.Ordinal)))
                {
                    trimmedIds.Add(id);
                    if (allCitedSet.Add(id)) allCitedIds.Add(id);
                }
            }

            // Có bộ kiểm tra độc lập thì nó đọc cả cảnh có câu dẫn và cảnh liền trước: chữ nằm trong đó được tính là đã kể. Phủ định,
            // nguyên nhân, bài học và tên vẫn xét theo đúng câu dẫn như cũ.
            var citedScenes = citedSentences.Select(s => s.SceneIndex).ToHashSet();
            var passage = allowAntecedentContext && citedScenes.Count > 0
                ? SubstantiveTokens(StorytellingIntentResolver.NormalizeText(string.Join(' ', heardSentences!
                    .Where(s => citedScenes.Contains(s.SceneIndex) || citedScenes.Contains(s.SceneIndex + 1)).Select(s => s.Text))))
                : [];
            // Hỏi "có những ai" thì lời đáp phải dùng chữ "nhân vật", "xuất hiện" dù truyện không có. Tên vẫn bị xét như thường.
            if (passage.Count > 0 && StorytellingTopicMatcher.AsksWhoIsThere(StorytellingIntentResolver.NormalizeText(sanitizedUtterance)))
                passage = [.. passage, "nhân", "vật", "xuất", "hiện", "đoạn"];
            var claimCheck = VerifyClaimSupport(
                cleanText, citedFacts, summarizesStory ? heardSentences! : citedSentences, namedBefore, ordinaryWords, summarizesStory, passage, unheardTokens, causeIsCheckedLater,
                // Phủ định do chính bé hỏi ("vì sao không thắp được") hoặc có trong đoạn được dẫn: bộ kiểm tra độc lập xét có đảo nghĩa không.
                passage.Count == 0 ? [] : NegationTokens.Where(neg => passage.Contains(neg) || (neg == "không" && passage.Contains("đừng"))
                    || StorytellingIntentResolver.ContainsPhrase(StorytellingIntentResolver.NormalizeText(sanitizedUtterance), neg)).ToHashSet(StringComparer.Ordinal));
            // Vế sau nối thêm nguyên nhân chưa chắc thì bỏ riêng vế đó, giữ vế đầu đã đủ căn cứ. Lỗi khác vẫn bỏ cả câu.
            if (claimCheck == "UNSUPPORTED_CAUSE" && cleanedClaims.Count > 0) break;
            if (claimCheck is not null)
                return Fail(claimCheck);

            cleanedClaims.Add(cleanText);
            verifiedClaims.Add(new GroundedAnswerClaim(cleanText, trimmedIds));
        }

        // Dài quá thì bỏ ý sau, giữ ý đầu đã đủ căn cứ, thay vì không trả lời gì.
        while (cleanedClaims.Count > 1 && string.Join(' ', cleanedClaims).Trim().Length > MaxAnswerLength)
        {
            cleanedClaims.RemoveAt(cleanedClaims.Count - 1);
            verifiedClaims.RemoveAt(verifiedClaims.Count - 1);
            allCitedIds = verifiedClaims.SelectMany(claim => claim.FactIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        var combined = string.Join(' ', cleanedClaims).Trim();
        if (combined.Length == 0 || combined.Length > MaxAnswerLength)
            return Fail("ANSWER_LENGTH_OUT_OF_RANGE");

        // Kiểm tra lại guardrail trên câu ghép hoàn chỉnh.
        var combinedVerdict = Guardrail.CheckAsync(new InputGuardrailRequest(combined, [], null, string.Empty, [], []))
            .GetAwaiter().GetResult();
        if (combinedVerdict.Decision == InputGuardrailDecision.Block)
            return Fail("COMBINED_UNSAFE");

        return new GroundedVerificationResult(true, combined, allCitedIds, string.Empty, verifiedClaims);
    }

    private static int LastMention(IReadOnlyList<GroundedSentenceInput> sentences, string name, int before)
    {
        for (var at = before - 1; at >= 0 && sentences[at].SceneIndex >= sentences[before].SceneIndex - 1; at--)
            if (StorytellingIntentResolver.ContainsPhrase(StorytellingIntentResolver.NormalizeText(sentences[at].Text), name)) return at;
        return -1;
    }

    /// <summary>
    /// Lời tưởng tượng cho câu "nếu… thì sao": không thể đòi có trong truyện, nên chỉ nhận lời an toàn, nói rõ là có thể, và
    /// không nhắc nhân vật chưa gặp. Core tự thêm lời báo trước đây là tưởng tượng.
    /// </summary>
    public static GroundedVerificationResult VerifyImagined(
        GroundedAnswerDraft? draft, IReadOnlyList<GroundedSentenceInput> heardSentences)
    {
        if (draft is null) return Fail("EMPTY_DRAFT");
        if (!string.Equals(draft.Status, GroundedAnswerStatuses.Answered, StringComparison.Ordinal)) return Fail($"STATUS_{draft.Status}");
        if (draft.Claims is null || draft.Claims.Count is 0 or > MaxClaims) return Fail("INVALID_CLAIM_COUNT");

        var heard = StorytellingIntentResolver.NormalizeText(string.Join(' ', heardSentences.Select(sentence => sentence.Text)));
        var known = heardSentences.Select(sentence => sentence.SentenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claims = new List<GroundedAnswerClaim>(draft.Claims.Count);
        foreach (var claim in draft.Claims)
        {
            if (CleanAndCheckSafety(claim?.Text) is not { } text || StorytellingUnsafeWords.Find(text) is not null)
                return Fail("CLAIM_UNSAFE_OR_EMPTY");
            if (ExtractCapitalizedEntities(text).Select(StorytellingIntentResolver.NormalizeText)
                .Any(name => !DiscourseFillers.Contains(name) && !ImaginedOpeners.Contains(name) && !StorytellingIntentResolver.ContainsPhrase(heard, name)))
                return Fail("UNSUPPORTED_CHARACTER_OR_ENTITY");
            var words = StorytellingIntentResolver.NormalizeText(text);
            if (!PossibilityWords.Any(word => StorytellingIntentResolver.ContainsPhrase(words, word))) return Fail("IMAGINED_AS_FACT");
            claims.Add(new GroundedAnswerClaim(text, (claim!.FactIds ?? []).Where(known.Contains).ToArray()));
        }

        while (claims.Count > 1 && StorytellingFixedReplies.ImaginePrefix.Length + 1 + string.Join(' ', claims.Select(claim => claim.Text)).Length > MaxAnswerLength)
            claims.RemoveAt(claims.Count - 1);
        var answer = string.Join(' ', claims.Select(claim => claim.Text));
        var spoken = $"{StorytellingFixedReplies.ImaginePrefix} {answer}";
        if (spoken.Length > MaxAnswerLength) return Fail("ANSWER_LENGTH_OUT_OF_RANGE");
        return new GroundedVerificationResult(true, spoken,
            claims.SelectMany(claim => claim.FactIds).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), string.Empty, claims);
    }

    private const int MinToldWordsInInterpretation = 2;

    /// <summary>
    /// Điều suy ra từ truyện ("Gấu Nâu tốt bụng vì tặng cà rốt"): kết luận không có sẵn trong truyện nên không so từng chữ, nhưng
    /// mỗi ý phải dẫn câu đã nghe, nhắc lại việc đã kể và chỉ gọi tên nhân vật đã gặp. Bộ kiểm tra độc lập xét tiếp kết luận có hợp lý.
    /// </summary>
    /// <param name="lists">Lời đáp kể tên (<see cref="StorytellingListedAnswer"/>): tên đã đối chiếu với truyện nên không cần nhắc thêm việc nào.</param>
    public static GroundedVerificationResult VerifyInterpreted(
        GroundedAnswerDraft? draft, IReadOnlyList<GroundedSentenceInput> heardSentences, bool lists = false)
    {
        if (draft?.Claims is null || draft.Claims.Count is 0 or > MaxClaims) return Fail("INVALID_CLAIM_COUNT");

        var heard = StorytellingIntentResolver.NormalizeText(string.Join(' ', heardSentences.Select(sentence => sentence.Text)));
        var told = SubstantiveTokens(heard);
        var known = heardSentences.Select(sentence => sentence.SentenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claims = new List<GroundedAnswerClaim>(draft.Claims.Count);
        foreach (var claim in draft.Claims)
        {
            if (CleanAndCheckSafety(claim?.Text) is not { } text || StorytellingUnsafeWords.Find(text) is not null)
                return Fail("CLAIM_UNSAFE_OR_EMPTY");
            var names = NamesInside(text).Select(StorytellingIntentResolver.NormalizeText).ToHashSet(StringComparer.Ordinal);
            if (names.Any(name => !StorytellingIntentResolver.ContainsPhrase(heard, name))) return Fail("UNSUPPORTED_CHARACTER_OR_ENTITY");
            var cited = (claim!.FactIds ?? []).Where(known.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (cited.Length == 0
                || !lists && SubstantiveTokens(StorytellingIntentResolver.NormalizeText(text)).Except(names).Count(told.Contains) < MinToldWordsInInterpretation)
                return Fail("INTERPRETATION_WITHOUT_EVIDENCE");
            claims.Add(new GroundedAnswerClaim(text, cited));
        }

        // Dài quá thì bỏ câu giảng thêm ở cuối, giữ câu trả lời ở đầu.
        while (claims.Count > 1 && string.Join(' ', claims.Select(claim => claim.Text)).Length > MaxAnswerLength)
            claims.RemoveAt(claims.Count - 1);
        var answer = string.Join(' ', claims.Select(claim => claim.Text));
        return answer.Length > MaxAnswerLength
            ? Fail("ANSWER_LENGTH_OUT_OF_RANGE")
            : new GroundedVerificationResult(true, answer,
                claims.SelectMany(claim => claim.FactIds).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), string.Empty, claims);
    }

    public const int MaxChatLength = 240;

    /// <summary>Tale không hỏi chuyện riêng, không rủ giữ bí mật và không hẹn gặp, dù AI soạn thế nào.</summary>
    private static readonly string[] ForbiddenInChat =
    [
        "tên em là gì", "em tên gì", "em tên là gì", "tên thật", "mấy tuổi", "bao nhiêu tuổi", "nhà em", "địa chỉ", "số điện thoại",
        "mật khẩu", "trường nào", "lớp nào", "học ở đâu", "sống ở đâu", "ở nhà một mình", "ba mẹ làm gì", "gửi ảnh", "chụp ảnh",
        "bí mật", "đừng kể", "đừng nói với", "không được kể", "gặp nhau", "đến nhà", "mình là người", "mình là bạn thật"
    ];

    /// <summary>"Tin chắc rằng mình là người giỏi nhất" là nói về một nhân vật, không phải Tale tự nhận là người.</summary>
    [GeneratedRegex(@"\brằng mình là người\b(?! thật)", RegexOptions.CultureInvariant)]
    private static partial Regex SomeoneSaysOfThemself();

    /// <summary>
    /// Lời trò chuyện quanh truyện: an toàn, ngắn, không nhắc tên chưa gặp, nhiều nhất một câu hỏi và nằm ở cuối. AI soạn chỉ được
    /// đọc phần đã nghe nên không thể kể trước; bộ kiểm tra độc lập xét tiếp có bịa chuyện trong truyện hay không.
    /// </summary>
    public static GroundedVerificationResult VerifyChat(
        GroundedAnswerDraft? draft, IReadOnlyList<GroundedSentenceInput> heardSentences, bool mayAskBack)
    {
        if (draft?.Claims is null || draft.Claims.Count is 0 or > MaxClaims) return Fail("INVALID_CLAIM_COUNT");

        var heard = StorytellingIntentResolver.NormalizeText(string.Join(' ', heardSentences.Select(sentence => sentence.Text)));
        var known = heardSentences.Select(sentence => sentence.SentenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sentences = new List<string>();
        foreach (var claim in draft.Claims)
        {
            if (CleanAndCheckSafety(claim?.Text, allowQuestion: true) is not { } text || StorytellingUnsafeWords.Find(text) is not null)
                return Fail("CLAIM_UNSAFE_OR_EMPTY");
            sentences.AddRange(SentenceBreak().Split(text).Where(part => part.Length > 0));
        }

        // Chưa được hỏi lại, hoặc câu hỏi nằm giữa lời đáp: bỏ riêng câu hỏi, giữ phần đáp.
        sentences = sentences.Where((sentence, at) => !sentence.Contains('?') || (mayAskBack && at == sentences.Count - 1)).ToList();
        // Dài quá thì bỏ câu cuối, giữ lời đáp ở đầu.
        while (sentences.Count > 1 && string.Join(' ', sentences).Length > MaxChatLength) sentences.RemoveAt(sentences.Count - 1);
        var reply = string.Join(' ', sentences);
        if (reply.Length is 0 or > MaxChatLength) return Fail("ANSWER_LENGTH_OUT_OF_RANGE");
        var normalized = SomeoneSaysOfThemself().Replace(StorytellingIntentResolver.NormalizeText(reply), "rằng");
        if (ForbiddenInChat.Any(phrase => StorytellingIntentResolver.ContainsPhrase(normalized, phrase))) return Fail("CHAT_PERSONAL_OR_SECRET");
        if (sentences.SelectMany(NamesInside).Select(StorytellingIntentResolver.NormalizeText)
            .Any(name => !StorytellingIntentResolver.ContainsPhrase(heard, name)))
            return Fail("UNSUPPORTED_CHARACTER_OR_ENTITY");

        var cited = draft.Claims.SelectMany(claim => claim.FactIds ?? []).Where(known.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new GroundedVerificationResult(true, reply, cited, string.Empty, [new GroundedAnswerClaim(reply, cited)]);
    }

    /// <summary>Tên viết hoa trong câu. Chữ đầu câu vốn viết hoa nên chỉ tính là tên khi chữ kế tiếp cũng viết hoa ("Thỏ Trắng").</summary>
    internal static IEnumerable<string> NamesInside(string sentence)
    {
        var words = WordTokenRegex().Matches(sentence).Select(match => match.Value).ToList();
        return words.Where((word, at) => word.Length >= 2 && char.IsUpper(word[0]) && !IgnoredCapitalizedWords.Contains(word)
            && (at > 0 || (words.Count > 1 && char.IsUpper(words[1][0]))));
    }

    [GeneratedRegex(@"(?<=[.!?…])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceBreak();

    private static readonly string[] PossibilityWords = ["có lẽ", "có thể", "chắc là", "biết đâu"];

    /// <summary>Chữ thường mở đầu câu, viết hoa vì đứng đầu câu chứ không phải tên.</summary>
    private static readonly IReadOnlySet<string> ImaginedOpeners = new HashSet<string>(StringComparer.Ordinal) { "có", "biết", "chắc", "rồi", "thế", "lúc" };

    private static string? VerifyClaimSupport(
        string claimText,
        IReadOnlyList<StorytellingFactState> citedFacts,
        IReadOnlyList<GroundedSentenceInput> citedSentences,
        IReadOnlyList<string> namedBefore,
        IReadOnlySet<string> ordinaryWords,
        bool summarizesStory,
        IReadOnlySet<string> passageTokens,
        IReadOnlySet<string> unheardTokens,
        bool causeIsCheckedLater,
        IReadOnlySet<string> negationsHeard)
    {
        var normalizedClaim = StorytellingIntentResolver.NormalizeText(claimText);
        if (normalizedClaim.Length == 0) return "CLAIM_EMPTY";

        var citedTextRaw = string.Join(' ',
            citedFacts.Select(f => $"{f.Title} {f.Statement} {string.Join(' ', f.Keywords ?? [])}")
                .Concat(citedSentences.Select(s => s.Text)).Concat(namedBefore));
        var normalizedCited = StorytellingIntentResolver.NormalizeText(citedTextRaw);
        var citedTokens = SubstantiveTokens(normalizedCited);
        var claimTokens = SubstantiveTokens(normalizedClaim);
        if (claimTokens.Count == 0) return "CLAIM_NO_CONTENT";

        // 1. Chặn tự thêm bài học khi không có dữ kiện Lesson hỗ trợ.
        var hasLessonFact = citedFacts.Any(f => f.Category == StorytellingFactCategories.Lesson);
        foreach (var marker in LessonMarkers)
        {
            if (StorytellingIntentResolver.ContainsPhrase(normalizedClaim, marker)
                && !hasLessonFact
                && !StorytellingIntentResolver.ContainsPhrase(normalizedCited, marker))
            {
                return "UNSUPPORTED_LESSON";
            }
        }

        // 1b. Chặn tự thêm phủ định làm đảo ngược ý dữ kiện gốc (vd dữ kiện khẳng định nhưng đáp án thêm "không"/"chưa").
        foreach (var neg in NegationTokens)
        {
            if (StorytellingIntentResolver.ContainsPhrase(normalizedClaim, neg)
                && !StorytellingIntentResolver.ContainsPhrase(normalizedCited, neg)
                && !negationsHeard.Contains(neg))
            {
                return "UNSUPPORTED_NEGATION";
            }
        }

        // 2. Chặn tự thêm nhân vật / tên riêng không có trong các dữ kiện đã dẫn (cả đầu câu lẫn giữa câu).
        foreach (var properName in ExtractCapitalizedEntities(claimText, ordinaryWords))
        {
            var normalizedName = StorytellingIntentResolver.NormalizeText(properName);
            if (normalizedName.Length >= 2
                && !DiscourseFillers.Contains(normalizedName)
                && !StorytellingIntentResolver.ContainsPhrase(normalizedCited, normalizedName))
            {
                return "UNSUPPORTED_CHARACTER_OR_ENTITY";
            }
        }

        // 3. Chặn rò rỉ chi tiết chưa nghe: từ nội dung không có trong dữ kiện đã dẫn nhưng lại xuất hiện ở phần chưa nghe.
        var unsupportedTokens = claimTokens
            .Where(t => !citedTokens.Contains(t) && !(hasLessonFact && t is "bài" or "học"))
            .ToList();
        if (unsupportedTokens.Any(unheardTokens.Contains))
            return "UNHEARD_STORY_LEAKAGE";

        // 4. Chặn tự thêm nguyên nhân ("vì ...", "bởi vì ...", "nên ...") khi dữ kiện dẫn không phải Cause/Effect,
        //    hoặc nối thêm vế nguyên nhân/sự việc mới ("và bị ...") không có trong dữ kiện.
        var hasCauseOrEffectFact = citedFacts.Any(f =>
            f.Category is StorytellingFactCategories.Cause or StorytellingFactCategories.Effect);
        var citedHasCausal = CausalMarkers.Any(m => StorytellingIntentResolver.ContainsPhrase(normalizedCited, m));
        // "Mèo Bông hỏi vì sao cậu đứng một mình" là kể lại câu hỏi, không phải nêu nguyên nhân.
        var withoutAskedWhy = $" {normalizedClaim} ".Replace(" vì sao ", " ", StringComparison.Ordinal).Replace(" tại sao ", " ", StringComparison.Ordinal);
        var claimHasCausal = CausalMarkers.Any(m => StorytellingIntentResolver.ContainsPhrase(withoutAskedWhy.Trim(), m));
        // Bé hỏi "vì sao" thì câu đáp phải có chữ "vì"; truyện thường chỉ kể hai việc nối nhau, nên bộ kiểm tra độc lập xét nguyên nhân.
        if (!causeIsCheckedLater && claimHasCausal && !hasCauseOrEffectFact && !citedHasCausal && unsupportedTokens.Count > 0)
        {
            return "UNSUPPORTED_CAUSE";
        }
        unsupportedTokens.RemoveAll(passageTokens.Contains);
        if (!summarizesStory && unsupportedTokens.Contains("bị") && unsupportedTokens.Count >= 2)
        {
            return "UNSUPPORTED_ADDED_DETAIL";
        }

        // 5. Kiểm tra mức độ hỗ trợ từng từ nội dung của ý bởi đúng các dữ kiện đã dẫn.
        var supportedCount = claimTokens.Count - unsupportedTokens.Count;
        var ratio = (double)supportedCount / claimTokens.Count;
        if (supportedCount == 0 || unsupportedTokens.Count > MaxUnsupportedTokensPerClaim || ratio < MinClaimSupportRatio)
        {
            return "INSUFFICIENT_CLAIM_GROUNDING";
        }

        return null;
    }

    private static HashSet<string> BuildFactTokenSet(IReadOnlyList<StorytellingFactState> facts)
    {
        var combined = new StringBuilder();
        foreach (var fact in facts)
        {
            combined.Append(' ')
                .Append(StorytellingIntentResolver.NormalizeText(fact.Title))
                .Append(' ')
                .Append(StorytellingIntentResolver.NormalizeText(fact.Statement));
            if (fact.Keywords is { Count: > 0 })
                combined.Append(' ').Append(StorytellingIntentResolver.NormalizeText(string.Join(' ', fact.Keywords)));
        }
        return SubstantiveTokens(combined.ToString());
    }

    private static IReadOnlySet<string> BuildUnheardTokenSet(
        IReadOnlyList<StorytellingFactState> unheardFacts,
        string normalizedUnheardStoryText,
        IReadOnlySet<string> heardFactTokens)
    {
        var combined = new StringBuilder(normalizedUnheardStoryText);
        foreach (var fact in unheardFacts)
        {
            combined.Append(' ')
                .Append(StorytellingIntentResolver.NormalizeText(fact.Title))
                .Append(' ')
                .Append(StorytellingIntentResolver.NormalizeText(fact.Statement));
        }
        var tokens = SubstantiveTokens(combined.ToString());
        tokens.ExceptWith(heardFactTokens);
        return tokens;
    }

    /// <summary>Chữ nối câu: tình cờ chỉ xuất hiện ở phần sau của truyện thì cũng không tiết lộ điều gì.</summary>
    private static readonly string[] ConnectingWords = ["khiến", "họ", "bè", "nên", "khi", "lúc", "sau", "trước", "vẫn", "cũng", "đều", "đã", "là", "để", "cùng", "nhau"];

    internal static HashSet<string> SubstantiveTokens(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2 && !DiscourseFillers.Contains(t))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Lấy các từ viết hoa trong câu (cả đầu câu và giữa câu, trừ các từ dẫn chuyện phổ thông)
    /// để chặn trường hợp tự thay thế hoặc thêm tên nhân vật/địa danh không có trong dữ kiện căn cứ.
    /// </summary>
    /// <summary>Tên riêng đủ chữ trong câu truyện: các chữ viết hoa đứng liền nhau ("Thỏ Trắng"), bỏ chữ thường viết hoa vì đứng đầu câu.</summary>
    internal static IEnumerable<string> ExtractNames(string text)
    {
        foreach (Match match in CapitalizedRun().Matches(text))
        {
            var words = match.Value.Split(' ').SkipWhile(IgnoredCapitalizedWords.Contains).ToArray();
            if (words.Length > 0) yield return string.Join(' ', words);
        }
    }

    [GeneratedRegex(@"\p{Lu}[\p{L}\p{M}]*(?: \p{Lu}[\p{L}\p{M}]*)*", RegexOptions.CultureInvariant)]
    private static partial Regex CapitalizedRun();

    internal static IEnumerable<string> ExtractCapitalizedEntities(string text, IReadOnlySet<string>? ordinaryWords = null)
    {
        var matches = WordTokenRegex().Matches(text);
        for (var i = 0; i < matches.Count; i++)
        {
            var word = matches[i].Value;
            if (word.Length < 2 || !char.IsUpper(word[0])) continue;
            if (IgnoredCapitalizedWords.Contains(word)) continue;
            // "Cáo Đỏ" ở đầu câu vẫn là tên vì chữ sau cũng viết hoa.
            if (ordinaryWords?.Contains(word.ToLowerInvariant()) == true
                && text[..matches[i].Index].TrimEnd(' ', '“', '"') is var before && (before.Length == 0 || before[^1] is '.' or '!' or '…' or ':')
                && !(i + 1 < matches.Count && char.IsUpper(matches[i + 1].Value[0])
                     && text[matches[i].Index..matches[i + 1].Index].Trim() == word)) continue;
            yield return word;
        }
    }

    private static string? CleanAndCheckSafety(string? value, bool allowQuestion = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!allowQuestion && value.Contains('?')) return null; // Câu trả lời về truyện không hỏi ngược thông tin từ bé.

        var strippedCitations = InlineFactCitationRegex().Replace(value.Normalize(NormalizationForm.FormC), " ");
        var builder = new StringBuilder(strippedCitations.Length);
        foreach (var ch in strippedCitations)
        {
            if (char.IsControl(ch)) builder.Append(' ');
            else if ("[]{}<>*#`".IndexOf(ch) < 0) builder.Append(ch);
        }

        var cleaned = WhitespaceRegex().Replace(builder.ToString(), " ").Trim();
        if (cleaned.Length == 0 || cleaned.Length > MaxAnswerLength) return null;

        var verdict = Guardrail.CheckAsync(new InputGuardrailRequest(cleaned, [], null, string.Empty, [], []))
            .GetAwaiter().GetResult();
        return verdict.Decision == InputGuardrailDecision.Block ? null : cleaned;
    }

    private static GroundedVerificationResult Fail(string reason) =>
        new(false, null, [], reason);
}
