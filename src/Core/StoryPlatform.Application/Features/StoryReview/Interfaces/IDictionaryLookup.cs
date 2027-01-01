namespace StoryPlatform.Application.Features.StoryReview.Interfaces;

/// <summary>Nghĩa của một từ trong từ điển bên ngoài. <c>Available</c> là false khi từ điển đang không trả lời được.</summary>
public sealed record DictionaryEntry(bool Available, IReadOnlyList<string> Definitions, string? Url)
{
    public static readonly DictionaryEntry Unavailable = new(false, [], null);
    public static readonly DictionaryEntry NotFound = new(true, [], null);
}

/// <summary>Tra nghĩa để người soạn tham khảo. Không bao giờ ném lỗi vì từ điển hỏng: thiếu gợi ý thì người dùng vẫn tự viết nghĩa.</summary>
public interface IDictionaryLookup
{
    Task<DictionaryEntry> LookupAsync(string term, CancellationToken cancellationToken = default);
}
