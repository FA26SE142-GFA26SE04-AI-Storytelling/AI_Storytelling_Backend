namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

/// <summary>Trợ lý kể chuyện (Tale) có đang mở trên hệ thống không: cấu hình deploy mở và Admin chưa tắt.</summary>
public interface ITaleAvailability
{
    /// <summary>Chưa tính quyền phụ huynh đặt cho từng bé.</summary>
    Task<bool> IsOpenAsync(CancellationToken cancellationToken = default);
}
