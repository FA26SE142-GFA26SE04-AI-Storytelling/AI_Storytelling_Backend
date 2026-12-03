namespace StoryPlatform.Application.Abstractions.Realtime;

/// <summary>Phát tín hiệu realtime tới các nhóm vai trò hoặc tài khoản đang kết nối SignalR.</summary>
public interface IRealtimeActivityPublisher
{
    Task PublishToRolesAsync(
        IEnumerable<string> roles,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default);

    Task PublishToAuthenticatedAsync(
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default);

    Task PublishToUserAsync(
        int userId,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default);

    /// <summary>Gửi tới các kết nối đang mở bằng phiên của một bé (không gửi tới người lớn trùng mã số).</summary>
    Task PublishToChildAsync(
        int childProfileId,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
