namespace StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;

public interface IStoryTrashExpirationService
{
    Task<int> PurgeExpiredAsync(DateTime utcNow, int batchSize = 50, CancellationToken ct = default);

    /// <summary>
    /// Xóa ngay một truyện Creator đang trong thùng rác (không đợi hết thời hạn lưu). Dùng chung quy tắc dọn dẹp
    /// với PurgeExpiredAsync: hard-delete bản nháp chưa gửi, hoặc ẩn khỏi workspace khi còn tham chiếu lịch sử.
    /// Trả false khi chưa dọn được (có thể thử lại).
    /// </summary>
    Task<bool> PurgeNowAsync(int storyId, DateTime utcNow, int? actorUserId = null, CancellationToken ct = default);
}
