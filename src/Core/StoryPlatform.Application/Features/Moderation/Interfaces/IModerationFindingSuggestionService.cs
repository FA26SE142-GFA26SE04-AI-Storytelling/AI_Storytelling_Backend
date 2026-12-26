using StoryPlatform.Application.Features.Moderation.DTOs;

namespace StoryPlatform.Application.Features.Moderation.Interfaces;

public interface IModerationFindingSuggestionService
{
    /// <summary>Nhờ AI viết lại phần bị đánh dấu. Không đổi nội dung truyện; chỉ lưu một lượt gợi ý. <paramref name="creatorNote"/>: ý muốn sửa của Creator (tùy chọn).</summary>
    Task<FindingSuggestionDto> CreateAsync(int userId, int storyId, int findingId, string? creatorNote = null, CancellationToken ct = default);

    /// <summary>Các lượt gợi ý của một mục lỗi + số lượt đã dùng / tối đa.</summary>
    Task<FindingSuggestionListDto> ListAsync(int userId, int storyId, int findingId, CancellationToken ct = default);

    /// <summary>Ghi gợi ý (hoặc bản Creator tự chỉnh <c>EditedJson</c>) vào bản nháp sau khi kiểm lại; chỉ Creator bấm mới ghi.</summary>
    Task<FindingSuggestionDto> ApplyAsync(int userId, int storyId, int suggestionId, ApplyFindingSuggestionRequest? request, CancellationToken ct = default);

    /// <summary>Bỏ gợi ý (không đổi nội dung truyện; vẫn tính một lượt).</summary>
    Task<FindingSuggestionDto> DiscardAsync(int userId, int storyId, int suggestionId, CancellationToken ct = default);
}
