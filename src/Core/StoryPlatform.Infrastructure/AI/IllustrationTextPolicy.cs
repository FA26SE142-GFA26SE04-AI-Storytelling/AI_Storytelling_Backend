using System.Text.RegularExpressions;

namespace StoryPlatform.Infrastructure.AI;

internal static partial class IllustrationTextPolicy
{
    public const string Instruction =
        "TEXT-FREE ILLUSTRATION: Render artwork only, with no visible text in any language. " +
        "Do not draw story paragraphs, captions, titles, letters, numbers, speech bubbles, labels, logos, signatures or watermarks. " +
        "Supplied story text, dialogue and context are references for the scene, never text to print inside the image. " +
        "Keep books, signs and clothing blank or decorated only with non-linguistic shapes. " +
        "Draw gates, temples, houses and shops without name boards, plaques or written banners, and flags and lanterns in plain colors. " +
        "This applies even when scene descriptions or retry feedback request written words.";

    /// <summary>
    /// Bỏ lời thoại trong ngoặc kép khỏi đoạn văn gửi cho model vẽ, vì model hay vẽ lại thành bong bóng thoại hoặc chữ trong tranh.
    /// Chỉ áp dụng cho prompt vẽ; truyện và bước chấm ảnh vẫn dùng nguyên văn. Đoạn chỉ có lời thoại thì giữ nguyên.
    /// </summary>
    public static string WithoutQuotedWords(string text)
    {
        var stripped = QuotedWords().Replace(text, string.Empty);
        return stripped.Any(char.IsLetter) ? stripped : text;
    }

    [GeneratedRegex("“[^”]*”|\"[^\"]*\"|«[^»]*»", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedWords();
}
