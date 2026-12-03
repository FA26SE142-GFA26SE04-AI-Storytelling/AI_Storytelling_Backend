namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

/// <summary>Tiến độ đọc của bé theo từng truyện (kệ "Đọc dở" và % hoàn thành trên thẻ truyện).</summary>
public interface IChildStoryProgressReader
{
    /// <summary>Chỉ trả truyện bé đã có phiên đọc; truyện chưa đọc lần nào không có trong kết quả.</summary>
    Task<IReadOnlyDictionary<int, ChildStoryProgressDto>> ReadAsync(
        int childProfileId, IReadOnlyCollection<int> storyIds, CancellationToken ct);
}
