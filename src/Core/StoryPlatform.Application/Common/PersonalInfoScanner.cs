using System.Text.RegularExpressions;

namespace StoryPlatform.Application.Common;

/// <summary>Tìm thông tin riêng (email, số điện thoại) trong nội dung.</summary>
public static partial class PersonalInfoScanner
{
    public static bool ContainsContactInfo(params string?[] texts) =>
        texts.Any(text => text is not null && (EmailPattern().IsMatch(text) || PhonePattern().IsMatch(text)));

    [GeneratedRegex(@"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<!\d)(?:\+?84|0)(?:[ .-]?\d){9,10}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}
