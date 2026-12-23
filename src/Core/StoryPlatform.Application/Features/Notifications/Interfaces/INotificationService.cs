using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Notifications.Interfaces;

public interface INotificationService
{
    Task<NotificationDto> CreateAsync(
        int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default);

    /// <summary>Persist only; an enclosing workflow publishes realtime after its transaction commits.</summary>
    Task<NotificationDto> CreateStoredAsync(
        int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default);

    Task<List<NotificationDto>> ListAsync(int currentUserId, CancellationToken cancellationToken = default);
    Task<List<NotificationDto>> ListAsync(
        int currentUserId, string? group, CancellationToken cancellationToken);
    /// <summary>Một trang thông báo, mới nhất trước; <c>pageSize</c> được kẹp trong 1..100.</summary>
    Task<PagedResult<NotificationDto>> ListPagedAsync(
        int currentUserId, string? group, bool unreadOnly, int pageIndex, int pageSize,
        CancellationToken cancellationToken = default);
    Task<int> GetUnreadCountAsync(
        int currentUserId, CancellationToken cancellationToken = default);
    Task MarkAsReadAsync(int notificationId, int currentUserId, CancellationToken cancellationToken = default);
    Task MarkAllAsReadAsync(int currentUserId, CancellationToken cancellationToken = default);
    Task DeleteAsync(int notificationId, int currentUserId, CancellationToken cancellationToken = default);
}
