using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.GenerationFailures;

/// <summary>Kết quả phân loại một lần lỗi. <see cref="Categories"/> chỉ chứa mã loại vi phạm, không chứa nội dung.</summary>
public sealed record GenerationFailure(string ErrorCode, GenerationFailureSource Source, IReadOnlyList<string> Categories)
{
    private const string CategoriesKey = "BlockedCategories";
    private const int MaxCategoriesLength = 200;

    /// <summary>Phân loại chỉ theo mã lỗi, khi không quét được phần người dùng nhập.</summary>
    public static GenerationFailure FromCode(string errorCode) =>
        new(errorCode, GenerationFailureClassifier.SourceOf(errorCode), []);

    /// <summary>Gắn loại vi phạm của lần chặn vào exception để nơi xử lý lỗi đọc lại.</summary>
    public static TException WithCategories<TException>(TException exception, IEnumerable<string> categories)
        where TException : Exception
    {
        exception.Data[CategoriesKey] = categories.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return exception;
    }

    public static IReadOnlyList<string> CategoriesOf(Exception exception) =>
        exception.Data[CategoriesKey] as string[] ?? [];

    /// <summary>
    /// Nguồn lỗi trả ra API (<c>system</c>, <c>user</c>, <c>unknown</c>), chỉ có khi đang trả mã lỗi. Job cũ chưa có nguồn là
    /// <c>unknown</c>.
    /// </summary>
    public static string? ApiSource(string? lastErrorCode, GenerationFailureSource? source) =>
        lastErrorCode is null ? null : (source ?? GenerationFailureSource.Unknown).ToString().ToLowerInvariant();

    /// <summary>Các loại vi phạm để lưu vào job: bỏ giá trị không có dạng mã, quá dài thì cắt ở ranh giới loại.</summary>
    public string? StoredCategories()
    {
        var stored = string.Empty;
        foreach (var category in Categories.Where(IsCode).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var next = stored.Length == 0 ? category : $"{stored},{category}";
            if (next.Length > MaxCategoriesLength) break;
            stored = next;
        }

        return stored.Length == 0 ? null : stored;
    }

    // Model có thể trả câu văn thay cho mã: không lưu để tránh giữ lại nội dung.
    private static bool IsCode(string value) =>
        value.Length is > 0 and <= 50 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
}
