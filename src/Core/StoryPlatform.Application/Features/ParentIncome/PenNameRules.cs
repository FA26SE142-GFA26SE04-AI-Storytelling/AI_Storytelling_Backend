using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;

namespace StoryPlatform.Application.Features.ParentIncome;

/// <summary>Luật bút danh hiện công khai trong thư viện: không lộ thông tin gia đình, không dễ nhầm với TaleTale.</summary>
public static partial class PenNameRules
{
    public const int MinLength = 2;
    public const int MaxLength = 40;
    public const string NotAllowedCode = "PEN_NAME_NOT_ALLOWED";
    public const string TakenCode = "PEN_NAME_TAKEN";
    public const string TakenMessage = "Bút danh này đã có người dùng.";

    private static readonly string[] ReservedWords = ["taletale", "admin", "quản trị", "kiểm duyệt"];
    private static readonly string[] PetPrefixes = ["bé", "cu", "con", "cháu", "em"];
    private const string DefaultAuthorName = "Phụ huynh";

    /// <summary>Gộp khoảng trắng và đưa về Unicode dạng C để hai chuỗi trông giống nhau thì bằng nhau.</summary>
    public static string Normalize(string? raw) =>
        string.Join(' ', (raw ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Normalize(NormalizationForm.FormC);

    /// <param name="penName">Bút danh đã qua <see cref="Normalize"/>.</param>
    public static void EnsureAllowed(string penName, IEnumerable<string> childNicknames)
    {
        // Câu báo không nhắc lại nội dung bị chặn để không làm lộ tên bé.
        if (PersonalInfoScanner.ContainsContactInfo(penName)
            || PersonalInfoScanner.FindNames(childNicknames.SelectMany(WithoutPetPrefix), new Dictionary<string, string?> { ["penName"] = penName }).Count > 0
            || ReservedWords.Any(word => penName.Contains(word, StringComparison.OrdinalIgnoreCase))
            || SameName(penName, DefaultAuthorName))
            throw new BadRequestException(
                "Bút danh này không dùng được. Hãy chọn tên khác, không có thông tin liên hệ, tên của bé hoặc tên dễ nhầm với TaleTale.",
                NotAllowedCode);
        if (penName.Length is < MinLength or > MaxLength || !AllowedCharacters().IsMatch(penName) || !penName.Any(char.IsLetterOrDigit))
            throw new BadRequestException(
                "Bút danh từ 2 đến 40 ký tự, chỉ gồm chữ, số, khoảng trắng, dấu chấm, gạch nối và nháy đơn.");
    }

    /// <summary>Biệt danh thường ghi "Bé An"; bút danh "Mẹ của An" vẫn lộ tên bé nên phải kiểm cả phần tên phía sau.</summary>
    private static IEnumerable<string> WithoutPetPrefix(string nickname)
    {
        var name = Normalize(nickname);
        yield return name;
        var space = name.IndexOf(' ');
        if (space > 0 && PetPrefixes.Contains(name[..space], StringComparer.OrdinalIgnoreCase)) yield return name[(space + 1)..];
    }

    public static bool SameName(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[\p{L}\p{M}\p{N} .'-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedCharacters();
}
