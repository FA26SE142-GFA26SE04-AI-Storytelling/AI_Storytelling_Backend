using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Loại câu hỏi đọc từ chữ để hỏi (ai, ở đâu, khi nào…). Dùng để không trả lời nhầm giữa các câu chỉ khác chữ để hỏi, và để
/// báo cho người tạo truyện biết bé hay hỏi loại nào mà không phải lưu lời bé.
/// </summary>
public static partial class StorytellingQuestionKinds
{
    public const string Meaning = "MEANING";
    public const string Other = "OTHER";
    private const string What = "WHAT";
    private const string How = "HOW";
    internal const string Why = "WHY";
    private const string When = "WHEN";
    internal const string HowMany = "HOW_MANY";
    internal const string Color = "COLOR";
    internal const string Where = "WHERE";

    /// <summary>Xét theo thứ tự: chữ để hỏi cụ thể trước, chung sau.</summary>
    private static readonly (string Kind, string[] Markers)[] Rules =
    [
        (Meaning, ["nghĩa là gì", "có nghĩa là", "là sao"]),
        (Why, ["vì sao", "tại sao", "do đâu", "nguyên nhân", "lý do", "sao lại"]),
        (When, ["khi nào", "lúc nào", "bao giờ", "hôm nào", "mấy giờ"]),
        (HowMany, ["mấy", "bao nhiêu"]),
        (Color, ["màu gì", "màu nào", "màu sắc"]),
        ("WHO", ["ai", "bạn nào", "người nào"]),
        (Where, ["ở đâu", "đi đâu", "về đâu", "đến đâu", "tới đâu", "từ đâu", "chỗ nào", "nơi nào"]),
        (How, ["thế nào", "như nào", "ra sao", "làm sao", "cách nào"]),
        (What, ["gì", "nào"])
    ];

    public static string Of(string? text)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(text);
        if (AsksWhyWithBareSao(normalized)) return Why;
        foreach (var (kind, markers) in Rules)
            if (markers.Any(marker => StorytellingIntentResolver.ContainsPhrase(normalized, marker)))
                return kind;
        return Other;
    }

    [GeneratedRegex(@"\b(?:làm gì|nói gì|hỏi gì|thế nào|ra sao|ở đâu|mấy|bao nhiêu|là ai)\b|\b(?:gì|nào|đâu|ai|sao|không|chưa)$", RegexOptions.CultureInvariant)]
    private static partial Regex AsksSomethingElse();

    [GeneratedRegex(@"\b(?:không|chẳng)\b(?! (?:gian|khí|trung))|(?<!trước )\bhết\b(?! sức)|\bthôi\b|\bkhỏi\b", RegexOptions.CultureInvariant)]
    private static partial Regex Negation();

    [GeneratedRegex(@"\b(?:rồi|xong)\b(?!$)|\b(?:sau đó|sau khi|dẫn đến|kết quả)\b", RegexOptions.CultureInvariant)]
    private static partial Regex AfterSomething();

    /// <summary>
    /// "Sao Thỏ Trắng khóc" là hỏi vì sao; "sao rồi", "sao nữa" thì không. Nhân vật tên Sao Băng, Sao Nhỏ: câu đã có chữ hỏi khác
    /// ("Sao Băng mấy tuổi") thì chữ "sao" đầu câu là tên.
    /// </summary>
    public static bool AsksWhyWithBareSao(string normalized) =>
        normalized.StartsWith("sao ", StringComparison.Ordinal)
        && !normalized.StartsWith("sao rồi", StringComparison.Ordinal) && !normalized.StartsWith("sao nữa", StringComparison.Ordinal)
        && (!AsksSomethingElse().IsMatch(normalized) || IsNegative(normalized));

    /// <summary>Nhãn phủ định: "vì sao hết buồn", "vì sao không bay được" ngược nghĩa với "vì sao buồn", "vì sao bay được".</summary>
    public static bool IsNegative(string normalized)
    {
        var text = normalized.EndsWith(" không", StringComparison.Ordinal) ? normalized[..^" không".Length] : normalized;
        return Negation().IsMatch(text);
    }

    /// <summary>Nhãn sự việc: "đèn tắt rồi thì làm gì" hỏi chuyện xảy ra sau, không phải chính việc đèn tắt.</summary>
    public static bool AsksWhatCameAfter(string normalized) => AfterSomething().IsMatch(normalized);

    /// <summary>Hai câu hỏi hai điều khác hẳn nhau ("ở đâu" với "khi nào"); loại chung chung thì không kết luận.</summary>
    public static bool Conflict(string left, string right) => left != right && !IsGeneral(left) && !IsGeneral(right);

    /// <summary>"Sợ cái gì" không được trả lời bằng câu về nơi chốn, thời gian hay số lượng. Chiều ngược lại vẫn được: "địa điểm nào" là nơi chốn.</summary>
    public static bool AsksForAThingButGetsPlaceOrTime(string asked, string approved) => asked == What && approved is (Where or When or HowMany);

    /// <summary>
    /// "Đã làm gì" không được trả lời bằng câu "muốn làm gì"; "đang làm gì" không phải câu "đã làm gì để có chiếc đèn". Trùng tên
    /// thì chưa đủ. Ai làm, lời nói hay hành động thì xem <see cref="StorytellingItemLabels"/>.
    /// </summary>
    public static bool AsksAnotherDeed(string asked, string approved)
    {
        static bool Has(string text, string phrase) => StorytellingIntentResolver.ContainsPhrase(text, phrase);
        return (Has(asked, "làm gì") && Has(approved, "muốn") && !Has(asked, "muốn"))
               || (Has(asked, "đang làm gì") && Has(approved, "để") && !Has(asked, "để"));
    }

    private static readonly string[] DoneToSomeone =
        ["cảm ơn", "xin lỗi", "an ủi", "động viên", "giúp đỡ", "giúp", "tặng", "khen", "rủ", "mời", "dặn", "gọi", "chờ", "tìm"];

    /// <summary>"Vì sao bác cảm ơn Bướm Xanh" ngược vai với "Vì sao Bướm Xanh cảm ơn bác": người nhận ở câu này lại là người làm ở câu kia.</summary>
    public static bool SwapsWhoDoesIt(string asked, string approved) => DoneToSomeone.Any(verb =>
        Split(asked, verb) is { } first && Split(approved, verb) is { } second
        && (StorytellingIntentResolver.ContainsPhrase(second.Before, first.Receiver)
            || StorytellingIntentResolver.ContainsPhrase(first.Before, second.Receiver)));

    private static (string Before, string Receiver)? Split(string text, string verb)
    {
        var at = $" {text} ".IndexOf($" {verb} ", StringComparison.Ordinal);
        if (at < 0) return null;
        var after = text[Math.Min(text.Length, at + verb.Length)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return after.Length < 2 ? null : (text[..at].Trim(), $"{after[0]} {after[1]}");
    }

    /// <summary>Hỏi đúng một điều như nơi chốn, thời gian, màu sắc.</summary>
    public static bool IsSpecific(string kind) => !IsGeneral(kind);

    private static bool IsGeneral(string kind) => kind is What or How or Other;
}
