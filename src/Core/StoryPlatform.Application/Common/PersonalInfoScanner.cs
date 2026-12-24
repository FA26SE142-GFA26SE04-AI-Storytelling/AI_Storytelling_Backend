using System.Text;
using System.Text.RegularExpressions;

namespace StoryPlatform.Application.Common;

public sealed record PersonalInfoMatch(string Field, int Start, int Length, string Text);

/// <summary>Tìm thông tin riêng (email, số điện thoại, tên người) trong nội dung sắp công khai.</summary>
public static partial class PersonalInfoScanner
{
    public static bool ContainsContactInfo(params string?[] texts) =>
        texts.Any(text => text is not null && (EmailPattern().IsMatch(text) || PhonePattern().IsMatch(text)));

    /// <summary>So nguyên từ, không phân biệt hoa thường, giữ dấu. Vị trí trả về tính trên chuỗi gốc.</summary>
    public static IReadOnlyList<PersonalInfoMatch> FindNames(
        IEnumerable<string> names, IReadOnlyDictionary<string, string?> fields)
    {
        // Tên dài đứng trước để "Bảo An" không bị báo thành "An". Hai dạng Unicode vì chữ dán vào có thể tách dấu rời.
        var patterns = names.Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .SelectMany(name => new[] { name.Normalize(NormalizationForm.FormC), name.Normalize(NormalizationForm.FormD) })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(name => name.Length)
            .Select(name => string.Join(@"\s+", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)))
            .ToArray();
        if (patterns.Length == 0) return [];

        var regex = new Regex($@"(?<![\p{{L}}\p{{M}}\p{{N}}])(?:{string.Join('|', patterns)})(?![\p{{L}}\p{{M}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return fields.Where(field => !string.IsNullOrEmpty(field.Value))
            .SelectMany(field => regex.Matches(field.Value!)
                .Select(match => new PersonalInfoMatch(field.Key, match.Index, match.Length, match.Value)))
            .ToList();
    }

    [GeneratedRegex(@"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<!\d)(?:\+?84|0)(?:[ .-]?\d){9,10}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}
