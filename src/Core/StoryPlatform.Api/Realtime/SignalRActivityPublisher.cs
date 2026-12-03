using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using StoryPlatform.Api.Hubs;
using StoryPlatform.Application.Abstractions.Realtime;

namespace StoryPlatform.Api.Realtime;

/// <summary>Phát tín hiệu cập nhật hoạt động qua SignalR hub (/hubs/notifications) với cơ chế best-effort.</summary>
public sealed class SignalRActivityPublisher : IRealtimeActivityPublisher
{
    public const string ActivityEventMethod = "ReceiveActivityUpdate";

    private readonly IHubContext<NotificationHub> _hubContext;
    private readonly ILogger<SignalRActivityPublisher> _logger;

    public SignalRActivityPublisher(
        IHubContext<NotificationHub> hubContext,
        ILogger<SignalRActivityPublisher> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task PublishToRolesAsync(
        IEnumerable<string> roles,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default)
    {
        var groups = roles
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(NotificationHub.RoleGroup)
            .ToArray();

        if (groups.Length == 0)
            return;

        await SendBestEffortAsync(
            _hubContext.Clients.Groups(groups),
            Normalize(activity),
            cancellationToken);
    }

    public Task PublishToAuthenticatedAsync(
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default)
    {
        return SendBestEffortAsync(
            _hubContext.Clients.Group(NotificationHub.AdultsGroup),
            Normalize(activity),
            cancellationToken);
    }

    public Task PublishToUserAsync(
        int userId,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return Task.CompletedTask;

        return SendBestEffortAsync(
            _hubContext.Clients.User(userId.ToString()),
            Normalize(activity),
            cancellationToken);
    }

    public Task PublishToChildAsync(
        int childProfileId,
        RealtimeActivityEvent activity,
        CancellationToken cancellationToken = default)
    {
        if (childProfileId <= 0)
            return Task.CompletedTask;

        return SendBestEffortAsync(
            _hubContext.Clients.Group(NotificationHub.ChildGroup(childProfileId)),
            Normalize(activity),
            cancellationToken);
    }

    private static RealtimeActivityEvent Normalize(RealtimeActivityEvent activity) =>
        activity.OccurredAt.HasValue ? activity : activity with { OccurredAt = DateTime.UtcNow };

    private async Task SendBestEffortAsync(
        IClientProxy proxy,
        RealtimeActivityEvent payload,
        CancellationToken cancellationToken)
    {
        try
        {
            await proxy.SendAsync(ActivityEventMethod, payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Không thể phát sự kiện realtime {Topic}/{Action}.", payload.Topic, payload.Action);
        }
    }
}
