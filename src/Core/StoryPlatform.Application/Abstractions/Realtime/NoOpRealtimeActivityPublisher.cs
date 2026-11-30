namespace StoryPlatform.Application.Abstractions.Realtime;

/// <summary>Cài đặt mặc định không gửi SignalR khi host là worker nền hoặc unit test không gắn hub.</summary>
public sealed class NoOpRealtimeActivityPublisher : IRealtimeActivityPublisher
{
    public Task PublishToRolesAsync(
        IEnumerable<string> roles,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task PublishToAuthenticatedAsync(
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task PublishToUserAsync(
        int userId,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
