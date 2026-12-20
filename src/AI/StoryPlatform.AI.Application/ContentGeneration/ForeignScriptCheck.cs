using System.Text;
using System.Text.Json;
using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.AI.Application.ContentGeneration;

/// <summary>Chặn chữ ngoài hệ Latin (Trung, Nga, Hàn…) mà AI tự chèn vào truyện tiếng Việt.</summary>
public static class ForeignScriptCheck
{
    /// <summary>Ném <see cref="JsonException"/> để bộ chạy gọi lại AI như khi kết quả hỏng; không kèm nội dung truyện.</summary>
    public static void EnsureVietnamese(string? language, string source, params string?[] output)
    {
        if (language is null || !language.StartsWith("vi", StringComparison.OrdinalIgnoreCase)) return;
        // Chữ người dùng đã nhập (ví dụ tên nhân vật) thì được dùng lại.
        var allowed = source.EnumerateRunes().Where(IsForeignLetter).ToHashSet();
        if (output.Any(text => text is not null && text.EnumerateRunes().Any(rune => IsForeignLetter(rune) && !allowed.Contains(rune))))
            throw new JsonException("AI_OUTPUT_FOREIGN_SCRIPT");
    }

    internal static string Source(StoryParametersDto? parameters, IEnumerable<string?> others) =>
        string.Join('\n', others.Concat(parameters is null ? [] :
            [parameters.Genre, parameters.Setting, parameters.Topic, parameters.Lesson, .. parameters.Characters]));

    // Dấu tổ hợp, số, dấu câu và emoji không phải chữ nên tự qua.
    private static bool IsForeignLetter(Rune rune) =>
        Rune.IsLetter(rune) && rune.Value is not (<= 0x024F or >= 0x1E00 and <= 0x1EFF);
}
