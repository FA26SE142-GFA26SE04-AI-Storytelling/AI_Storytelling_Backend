using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Lời đáp đếm hoặc kể tên ("Truyện có ba nhân vật là…"). AI tự nhận ra câu hỏi loại này và liệt kê từng thứ trước khi viết câu đáp; Core
/// đối chiếu danh sách đó với phần đã nghe và sửa con số cho khớp, thay vì so từng chữ với truyện (truyện không có chữ "nhân vật").
/// </summary>
public static partial class StorytellingListedAnswer
{
    private const string Numbers = "một|hai|ba|bốn|năm|sáu|bảy|tám|chín|mười|\\d+";
    private static readonly string[] Spelled = ["một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín", "mười"];

    /// <summary>"Có ba nhân vật", "gặp 2 con vật". Đòi danh từ được đếm để không nhầm "có ba mẹ", "có năm học mới".</summary>
    [GeneratedRegex(@"(?<=\b(?:có|gặp|gồm|là|kể)(?: (?:tất cả|tổng cộng|cả thảy|đúng|chỉ|thêm|được))* )(?:" + Numbers
        + @")(?= (?:nhân vật|con vật|loài|bạn|người|đồ vật|món|thứ|nơi|chỗ|vật)\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Counted();

    /// <summary>"Có các nhân vật là…": đúng nhưng chưa nói bao nhiêu.</summary>
    [GeneratedRegex(@"(?<=\b(?:có|gặp|gồm)(?: (?:tất cả|được))* )(?:các|những)(?= (?:nhân vật|con vật|loài|bạn|người|đồ vật|món|thứ|nơi|chỗ|vật)\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Uncounted();

    [GeneratedRegex(@"\b(?:mấy|bao nhiêu|số lượng)\b", RegexOptions.CultureInvariant)]
    private static partial Regex AsksHowMany();

    /// <summary>"Các em", "bố mẹ", "đàn bướm" là nhiều hơn một nên không đếm được bằng số tên.</summary>
    [GeneratedRegex(@"^(?:các|những|đàn|bầy|nhóm|bọn|lũ|bố mẹ|ba mẹ|cha mẹ|ông bà|anh em|chị em|" + Numbers + @")\b", RegexOptions.CultureInvariant)]
    private static partial Regex Group();

    /// <summary>
    /// Câu hỏi có thể cần đếm hay kể tên. Chỉ để quyết định có kèm hướng dẫn liệt kê cho AI hay không, nên bắt rộng; có đúng là hỏi như
    /// vậy không vẫn do AI hiểu. Kèm cho mọi câu thì AI hay bỏ cuộc ở câu "vì sao".
    /// </summary>
    [GeneratedRegex(@"\b(?:mấy|bao nhiêu|số lượng|đếm|ai|liệt kê|(?:kể|nêu|nói|đọc) (?:\S+ ){0,2}tên|(?:những|các) (?:\S+ ){0,4}(?:nào|gì)|(?:nhân vật|con vật|đồ vật|bạn) (?:nào|gì|chính|phụ|khác))\b", RegexOptions.CultureInvariant)]
    private static partial Regex NamesOrNumber();

    public static bool MayBeAskedFor(string? question) => NamesOrNumber().IsMatch(StorytellingIntentResolver.NormalizeText(question));

    /// <summary>
    /// Danh sách dùng được khi mọi tên trong đó đã được kể ở phần đã nghe và đều có mặt trong câu đáp. Không thì bỏ danh sách, lời đáp
    /// được xét như câu trả lời bình thường.
    /// </summary>
    public static GroundedAnswerDraft? Settle(GroundedAnswerDraft? draft, GroundedAnswerRequest request)
    {
        if (request.WholeCast) return CastOnly(draft, request);
        if (draft?.Claims is null || (draft.Listed ?? NamedIn(draft.Claims)) is not { } noted) return draft;
        var listed = noted.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var leftOut = (draft.LeftOut ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Except(listed, StringComparer.OrdinalIgnoreCase).ToArray();
        if (leftOut.Length > 0) draft = draft with { Claims = [.. draft.Claims.Select(claim => claim with { Text = WithoutOthers(claim.Text, listed, leftOut, request.Utterance) })] };
        var told = Words(string.Join(' ', (request.HeardSentences ?? []).Select(sentence => sentence.Text)));
        var said = Words(string.Join(' ', draft.Claims.Select(claim => claim?.Text)));
        if (listed.Length == 0 || draft.Claims.Count == 0
            || draft.Status is not (GroundedAnswerStatuses.Answered or GroundedAnswerStatuses.Interpreted)
            || !listed.All(name => Words(name) is { Count: > 0 } words && words.IsSubsetOf(told) && words.IsSubsetOf(said))
            || !draft.Claims[0].Text.StartsWith("Ngoài", StringComparison.OrdinalIgnoreCase)
                && leftOut.Any(name => draft.Claims.Any(claim => claim.Text.Contains(name, StringComparison.OrdinalIgnoreCase))))
            return draft with { Listed = null };

        var claims = draft.Claims;
        // Chỉ sửa khi câu đáp nói đúng một con số: "một nhân vật chính và hai nhân vật phụ" thì để bộ kiểm tra độc lập xét.
        var countable = listed.Length <= Spelled.Length && !listed.Any(name => Group().IsMatch(StorytellingIntentResolver.NormalizeText(name)));
        var number = countable ? Spelled[listed.Length - 1] : "các";
        var numbers = claims.Sum(claim => Counted().Count(claim.Text));
        if (numbers == 1) claims = Rewrite(Counted());
        else if (numbers == 0 && countable && AsksHowMany().IsMatch(StorytellingIntentResolver.NormalizeText(request.Utterance))
                 && claims.Sum(claim => Uncounted().Count(claim.Text)) == 1) claims = Rewrite(Uncounted());
        return draft with { Status = GroundedAnswerStatuses.Answered, Claims = claims, Listed = listed };

        GroundedAnswerClaim[] Rewrite(Regex amount) => [.. claims.Select(claim => claim with { Text = amount.Replace(claim.Text, number) })];
    }

    /// <summary>
    /// Hỏi nhân vật của cả truyện khi truyện chưa kể xong: bỏ câu AI viết, tự ghép lại từ các tên để không lộ trước việc sắp xảy ra. Có
    /// tên không nằm trong truyện thì coi như chưa trả lời được.
    /// </summary>
    private static GroundedAnswerDraft? CastOnly(GroundedAnswerDraft? draft, GroundedAnswerRequest request)
    {
        if (draft is null) return null;
        var told = (request.HeardSentences ?? []).Select(sentence => (sentence.SentenceId, Text: StorytellingIntentResolver.NormalizeText(sentence.Text))).ToArray();
        var names = (draft.Listed ?? NamedIn(draft.Claims ?? []) ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var cited = names.Select(name => told.FirstOrDefault(sentence =>
            StorytellingIntentResolver.ContainsPhrase(sentence.Text, StorytellingIntentResolver.NormalizeText(name))).SentenceId).ToArray();
        if (names.Length == 0 || cited.Any(id => id is null) || names.Any(name => name.Count(char.IsWhiteSpace) >= MaxWordsInName))
            return new GroundedAnswerDraft(GroundedAnswerStatuses.InsufficientEvidence, []);

        var kind = StorytellingIntentResolver.NormalizeText(request.Utterance).Contains("nhân vật phụ", StringComparison.Ordinal) ? "nhân vật phụ" : "nhân vật";
        return new GroundedAnswerDraft(GroundedAnswerStatuses.Answered,
            [new GroundedAnswerClaim($"Truyện có {NumberOf(names)} {kind} là {Joined(names)}.", [.. cited.Distinct()])], Listed: names);
    }

    /// <summary>Có cả nhóm ("các em") hay quá nhiều thì không đếm bừa.</summary>
    private static string NumberOf(string[] names) =>
        names.Length <= Spelled.Length && !names.Any(name => Group().IsMatch(StorytellingIntentResolver.NormalizeText(name))) ? Spelled[names.Length - 1] : "các";

    /// <summary>AI quên kê danh sách nhưng câu đáp đúng là một dãy tên ("… ba nhân vật là A, B và C"): đọc tên ngay trong câu đáp.</summary>
    private static string[]? NamedIn(IReadOnlyList<GroundedAnswerClaim> claims)
    {
        if (claims.Count != 1 || Row().Match(claims[0]?.Text ?? string.Empty) is not { Success: true } match) return null;
        var names = match.Groups["row"].Value.Split([", và ", ", ", " và "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return names.All(name => name.Count(char.IsWhiteSpace) < MaxWordsInName) ? names : null;
    }

    private const int MaxWordsInName = 6;

    [GeneratedRegex(@"\b(?:nhân vật|con vật|đồ vật)(?: (?:chính|phụ|khác))? là (?<row>[^.!?:;]+)[.!?]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Row();

    /// <summary>Lời gửi cho bộ kiểm tra độc lập: con số đã được đối chiếu với số tên ở trên nên không để nó đếm lại.</summary>
    public static IReadOnlyList<GroundedAnswerClaim> WithoutNumber(IReadOnlyList<GroundedAnswerClaim> claims) =>
        [.. claims.Select(claim => claim with { Text = Counted().Replace(claim.Text, "các") })];

    /// <summary>
    /// Gỡ thứ không đúng loại khỏi chuỗi tên "A, B và C". Bé hỏi "ngoài A ra còn ai" thì nói lại theo kiểu đó, vì "truyện có hai nhân vật
    /// là B và C" là sai.
    /// </summary>
    private static string WithoutOthers(string text, string[] listed, string[] leftOut, string utterance)
    {
        var name = "(?:" + string.Join('|', listed.Concat(leftOut).OrderByDescending(item => item.Length).Select(Regex.Escape)) + ")";
        var row = Regex.Match(text, $@"{name}(?:(?:, và |, | và ){name})+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!row.Success || !leftOut.Any(item => row.Value.Contains(item, StringComparison.OrdinalIgnoreCase))) return text;
        return StorytellingIntentResolver.NormalizeText(utterance).Contains("ngoài", StringComparison.Ordinal)
            ? $"Ngoài {Joined(leftOut)} ra, truyện còn có {Joined(listed)}."
            : string.Concat(text.AsSpan(0, row.Index), Joined(listed), text.AsSpan(row.Index + row.Length));
    }

    private static string Joined(string[] names) =>
        names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} và {names[^1]}";

    private static HashSet<string> Words(string? text) =>
        StorytellingIntentResolver.NormalizeText(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
}
