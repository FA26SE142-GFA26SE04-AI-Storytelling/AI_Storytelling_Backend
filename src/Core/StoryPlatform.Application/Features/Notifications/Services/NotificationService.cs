using System.Text.Json;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Notifications.Services;

public class NotificationService : INotificationService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly INotificationRealtimePublisher _publisher;

    public NotificationService(IUnitOfWork unitOfWork, INotificationRealtimePublisher publisher)
    {
        _unitOfWork = unitOfWork;
        _publisher = publisher;
    }

    public async Task<NotificationDto> CreateAsync(
        int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default)
    {
        var dto = await CreateStoredAsync(recipientUserId, type, payload, cancellationToken);
        await _publisher.PublishAsync(recipientUserId, dto, cancellationToken);
        return dto;
    }

    public async Task<NotificationDto> CreateStoredAsync(
        int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default)
    {
        var notification = new Notification
        {
            RecipientUserId = recipientUserId,
            ChildProfileId = ExtractChildProfileId(payload),
            Type = type,
            Payload = payload,
            Status = NotificationReadStatus.Unread
        };

        await _unitOfWork.Repository<Notification>().AddAsync(notification, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapNotification(notification);
    }

    public Task<List<NotificationDto>> ListAsync(
        int currentUserId, CancellationToken cancellationToken = default) =>
        ListAsync(currentUserId, null, cancellationToken);

    public async Task<List<NotificationDto>> ListAsync(
        int currentUserId, string? group, CancellationToken cancellationToken)
    {
        if (group != null && !NotificationGroups.IsValid(group))
        {
            throw new BadRequestException("Nhóm thông báo không hợp lệ.");
        }

        var notifications = group == null
            ? await _unitOfWork.Repository<Notification>().FindAsync(
                notification => notification.RecipientUserId == currentUserId,
                cancellationToken: cancellationToken)
            : await FindByTypesAsync(
                currentUserId, NotificationGroups.TypesIn(group), cancellationToken);

        var ordered = notifications
            .OrderByDescending(notification => notification.CreatedAt)
            .ToList();

        var titlesByStoryId = await LoadMissingStoryTitlesAsync(ordered, cancellationToken);
        return ordered
            .Select(notification => MapNotification(notification, titlesByStoryId))
            .ToList();
    }

    public async Task<PagedResult<NotificationDto>> ListPagedAsync(
        int currentUserId, string? group, bool unreadOnly, int pageIndex, int pageSize,
        CancellationToken cancellationToken = default)
    {
        if (group != null && !NotificationGroups.IsValid(group))
        {
            throw new BadRequestException("Nhóm thông báo không hợp lệ.");
        }

        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var filterByGroup = group != null;
        var types = group == null ? [] : NotificationGroups.TypesIn(group);
        var (items, totalCount) = await _unitOfWork.Repository<Notification>().GetPagedAsync(
            pageIndex,
            pageSize,
            notification => notification.RecipientUserId == currentUserId
                            && (!filterByGroup || types.Contains(notification.Type))
                            && (!unreadOnly || notification.Status != NotificationReadStatus.Read),
            query => query.OrderByDescending(notification => notification.CreatedAt)
                .ThenByDescending(notification => notification.Id),
            cancellationToken: cancellationToken);

        var titlesByStoryId = await LoadMissingStoryTitlesAsync(items, cancellationToken);
        return new PagedResult<NotificationDto>(
            items.Select(notification => MapNotification(notification, titlesByStoryId)).ToList(),
            totalCount, pageIndex, pageSize);
    }

    public Task<int> GetUnreadCountAsync(
        int currentUserId, CancellationToken cancellationToken = default) =>
        _unitOfWork.Repository<Notification>().CountAsync(
            notification => notification.RecipientUserId == currentUserId
                            && notification.Status != NotificationReadStatus.Read,
            cancellationToken);

    public async Task MarkAsReadAsync(
        int notificationId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var repository = _unitOfWork.Repository<Notification>();
        var notification = await repository.GetByIdAsync(notificationId, cancellationToken);
        if (notification == null || notification.RecipientUserId != currentUserId)
        {
            throw new NotFoundException("Thông báo", notificationId);
        }

        if (notification.Status == NotificationReadStatus.Read)
        {
            return;
        }

        var now = DateTime.UtcNow;
        notification.Status = NotificationReadStatus.Read;
        notification.ReadAt = now;
        notification.UpdatedAt = now;
        repository.Update(notification);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkAllAsReadAsync(
        int currentUserId, CancellationToken cancellationToken = default)
    {
        var repository = _unitOfWork.Repository<Notification>();
        var unread = await repository.FindAsync(
            notification => notification.RecipientUserId == currentUserId
                            && notification.Status != NotificationReadStatus.Read,
            cancellationToken: cancellationToken);

        if (unread.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var notification in unread)
        {
            notification.Status = NotificationReadStatus.Read;
            notification.ReadAt = now;
            notification.UpdatedAt = now;
            repository.Update(notification);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(
        int notificationId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var repository = _unitOfWork.Repository<Notification>();
        var notification = await repository.GetByIdAsync(notificationId, cancellationToken);
        if (notification == null || notification.RecipientUserId != currentUserId)
        {
            throw new NotFoundException("Thông báo", notificationId);
        }

        repository.Delete(notification);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private static NotificationDto MapNotification(
        Notification notification,
        IReadOnlyDictionary<int, string>? storyTitles = null) => new()
    {
        Id = notification.Id,
        ChildProfileId = notification.ChildProfileId,
        Type = notification.Type.ToString(),
        Group = NotificationGroups.For(notification.Type),
        Payload = EnrichStoryTitle(notification.Payload, storyTitles),
        Status = notification.Status.ToString(),
        ReadAt = notification.ReadAt,
        CreatedAt = notification.CreatedAt
    };

    private async Task<IReadOnlyDictionary<int, string>> LoadMissingStoryTitlesAsync(
        IReadOnlyList<Notification> notifications,
        CancellationToken cancellationToken)
    {
        var missingIds = new List<int>();
        var seen = new HashSet<int>();
        foreach (var notification in notifications)
        {
            var storyId = ExtractMissingTitleStoryId(notification.Payload);
            if (storyId.HasValue && seen.Add(storyId.Value))
            {
                missingIds.Add(storyId.Value);
            }
        }

        if (missingIds.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var storyRepo = _unitOfWork.Repository<Story>();
        if (storyRepo == null)
        {
            return new Dictionary<int, string>();
        }

        var stories = await storyRepo.FindAsync(
            story => missingIds.Contains(story.Id),
            cancellationToken: cancellationToken);
        return stories
            .Where(story => !string.IsNullOrWhiteSpace(story.Title))
            .ToDictionary(story => story.Id, story => story.Title!.Trim());
    }

    private static int? ExtractMissingTitleStoryId(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("storyTitle", out var titleEl)
                && titleEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(titleEl.GetString()))
            {
                return null;
            }

            if (root.TryGetProperty("storyId", out var idEl)
                && idEl.ValueKind == JsonValueKind.Number
                && idEl.TryGetInt32(out var storyId)
                && storyId > 0)
            {
                return storyId;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed notification payloads.
        }

        return null;
    }

    private static string? EnrichStoryTitle(string? payload, IReadOnlyDictionary<int, string>? storyTitles)
    {
        if (string.IsNullOrWhiteSpace(payload) || storyTitles == null || storyTitles.Count == 0)
        {
            return payload;
        }

        var storyId = ExtractMissingTitleStoryId(payload);
        if (!storyId.HasValue || !storyTitles.TryGetValue(storyId.Value, out var title) || string.IsNullOrWhiteSpace(title))
        {
            return payload;
        }

        try
        {
            if (JsonNode.Parse(payload) is JsonObject obj)
            {
                obj["storyTitle"] = title;
                return obj.ToJsonString();
            }
        }
        catch (JsonException)
        {
            // Keep original payload if node parsing fails.
        }

        return payload;
    }

    private async Task<IReadOnlyList<Notification>> FindByTypesAsync(
        int currentUserId, IReadOnlyList<NotificationType> types,
        CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<Notification>().FindAsync(
            notification => notification.RecipientUserId == currentUserId
                            && types.Contains(notification.Type),
            cancellationToken: cancellationToken);

    private static int? ExtractChildProfileId(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("childProfileId", out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt32(out var childProfileId))
            {
                return childProfileId;
            }
        }
        catch (JsonException)
        {
            // Payload không hợp lệ không ngăn việc tạo thông báo.
        }

        return null;
    }
}
