using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Events.Services;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>
/// Job cho yêu cầu sửa chỉ có lỗi Nhẹ (truyện vẫn công khai): nhắc trước hạn đúng một lần và gỡ truyện khi quá hạn
/// mà Creator chưa gửi lại. Mỗi mục chạy trong transaction riêng, một mục lỗi không chặn các mục khác.
/// </summary>
public sealed class MinorRevisionSweepService(
    IUnitOfWork uow,
    INotificationService notifications,
    IAuditLogWriter audit,
    IRealtimeActivityPublisher? activityPublisher = null,
    ILogger<MinorRevisionSweepService>? logger = null,
    INotificationRealtimePublisher? notificationPublisher = null,
    ISystemSettingsProvider? settings = null) : IMinorRevisionSweepService
{
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);

    /// <summary>Kết quả xử lý một mục: Cleared = đã chốt dọn hạn (commit) nhưng không tính là đã nhắc/gỡ.</summary>
    private enum SweepOutcome { Skipped, Done, Cleared }

    public async Task<int> SendRemindersAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var days = await ReminderDaysAsync(ct);
        if (days <= 0) return 0;
        var windowEnd = utcNow.AddDays(days);
        var candidates = (await uow.Repository<ModerationItem>().FindAsync(
                x => x.StoryId.HasValue && x.Story != null && x.Story.IsPublished && !x.Story.IsDeleted
                     && x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.ChangesRequested
                     && x.RevisionDueAt != null && x.RevisionReminderSentAt == null && !x.IsDeleted
                     && x.RevisionDueAt > utcNow && x.RevisionDueAt <= windowEnd,
                cancellationToken: ct))
            .OrderBy(x => x.RevisionDueAt).ThenBy(x => x.Id)
            .Select(x => (x.Id, x.StoryId!.Value)).ToList();
        return await ProcessEachAsync(candidates, (id, storyId, notices) => RemindOneAsync(id, storyId, days, utcNow, notices, ct), ct);
    }

    /// <summary>Luôn nhỏ hơn hạn sửa, kể cả khi hai cấu hình bị sửa cùng lúc thành cặp không hợp lệ.</summary>
    private async Task<int> ReminderDaysAsync(CancellationToken ct) => Math.Min(
        await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionReminderDaysBefore, ct),
        await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionDeadlineDays, ct) - 1);

    public async Task<int> UnpublishExpiredAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var candidates = (await uow.Repository<ModerationItem>().FindAsync(
                x => x.StoryId.HasValue && x.Story != null && x.Story.IsPublished && !x.Story.IsDeleted
                     && x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.ChangesRequested
                     && x.RevisionDueAt != null && x.RevisionDueAt <= utcNow && !x.IsDeleted,
                cancellationToken: ct))
            .OrderBy(x => x.RevisionDueAt).ThenBy(x => x.Id)
            .Select(x => (x.Id, x.StoryId!.Value)).ToList();
        return await ProcessEachAsync(candidates, (id, storyId, notices) => ExpireOneAsync(id, storyId, utcNow, notices, ct), ct, publishRemoval: true);
    }

    private async Task<int> ProcessEachAsync(
        List<(int Id, int StoryId)> candidates, Func<int, int, List<(int UserId, NotificationDto Notice)>, Task<SweepOutcome>> process,
        CancellationToken ct, bool publishRemoval = false)
    {
        var done = 0;
        foreach (var (id, storyId) in candidates)
        {
            if (ct.IsCancellationRequested) break;
            uow.DiscardTrackedChanges();
            var notices = new List<(int UserId, NotificationDto Notice)>();
            await uow.BeginTransactionAsync(ct);
            try
            {
                await uow.AcquireTransactionLockAsync(storyId, ct);
                var outcome = await process(id, storyId, notices);
                if (outcome == SweepOutcome.Skipped)
                {
                    await uow.RollbackTransactionAsync(CancellationToken.None);
                    continue;
                }
                await uow.SaveChangesAsync(ct);
                await uow.CommitTransactionAsync(ct);
                if (outcome == SweepOutcome.Done) done++;
                else continue;
            }
            catch (Exception ex)
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                uow.DiscardTrackedChanges();
                if (ex is OperationCanceledException) throw;
                logger?.LogWarning(ex, "Minor revision sweep failed for moderation item {ItemId}", id);
                continue;
            }
            // Thông báo đã lưu trong transaction; chỉ đẩy realtime sau khi commit thành công.
            await EventNotificationDelivery.PublishAsync(notificationPublisher, notices, logger);
            if (publishRemoval && activityPublisher != null)
            {
                try
                {
                    await activityPublisher.PublishToAuthenticatedAsync(
                        new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", storyId, storyId, null, null), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger?.LogWarning(ex, "Failed to publish removal for story {StoryId}", storyId);
                }
            }
        }
        return done;
    }

    private async Task<SweepOutcome> RemindOneAsync(
        int itemId, int storyId, int reminderDays, DateTime utcNow, List<(int UserId, NotificationDto Notice)> notices, CancellationToken ct)
    {
        var (item, story) = await LoadStillOpenAsync(itemId, storyId, ct);
        if (item is null || story is null
            || item.RevisionReminderSentAt != null
            || item.RevisionDueAt is not { } due || due <= utcNow
            || due > utcNow.AddDays(reminderDays))
            return SweepOutcome.Skipped;
        if (await HasApprovedResubmissionAsync(item, ct)) return ClearFinishedDueDate(item);
        if (await HasPendingResubmissionAsync(item.Id, ct)) return SweepOutcome.Skipped;

        notices.Add((story.AuthorUserId, await notifications.CreateStoredAsync(
            story.AuthorUserId, NotificationType.ContentRevisionDueSoon, Payload(story, item), ct)));
        item.RevisionReminderSentAt = utcNow;
        item.RowVersion += 1;
        uow.Repository<ModerationItem>().Update(item);
        return SweepOutcome.Done;
    }

    private async Task<SweepOutcome> ExpireOneAsync(
        int itemId, int storyId, DateTime utcNow, List<(int UserId, NotificationDto Notice)> notices, CancellationToken ct)
    {
        var (item, story) = await LoadStillOpenAsync(itemId, storyId, ct);
        if (item is null || story is null
            || item.RevisionDueAt is not { } due || due > utcNow)
            return SweepOutcome.Skipped;
        if (await HasApprovedResubmissionAsync(item, ct)) return ClearFinishedDueDate(item);
        if (await HasPendingResubmissionAsync(item.Id, ct)) return SweepOutcome.Skipped;

        story.IsPublished = false;
        story.UnpublishedAt = utcNow;
        story.ChildVisibleAt = null;
        story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
        uow.Repository<Story>().Update(story);
        // RevisionDueAt được giữ nguyên để Creator thấy lý do truyện bị gỡ.
        await audit.LogAsync(null, "ContentRevisionExpiredUnpublished", nameof(Story), story.Id,
            new { isPublished = true }, new { isPublished = false, moderationItemId = item.Id, revisionDueAt = due }, ct);
        notices.Add((story.AuthorUserId, await notifications.CreateStoredAsync(
            story.AuthorUserId, NotificationType.ContentRevisionExpiredUnpublished, Payload(story, item), ct)));
        return SweepOutcome.Done;
    }

    /// <summary>
    /// Yêu cầu sửa đã được duyệt gửi lại: xóa hạn để mục rời tập ứng viên của job (không bị quét lại mãi).
    /// Không tính là đã nhắc/gỡ.
    /// </summary>
    private SweepOutcome ClearFinishedDueDate(ModerationItem item)
    {
        item.RevisionDueAt = null;
        item.RowVersion += 1;
        uow.Repository<ModerationItem>().Update(item);
        return SweepOutcome.Cleared;
    }

    /// <summary>Tải lại sau khi giữ khóa truyện; trả (null, null) nếu mục không còn hợp lệ.</summary>
    private async Task<(ModerationItem?, Story?)> LoadStillOpenAsync(int itemId, int storyId, CancellationToken ct)
    {
        var item = await uow.Repository<ModerationItem>().GetByIdAsync(itemId, ct);
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (item is null || item.StoryId != storyId || item.IsDeleted || story is null || story.IsDeleted || !story.IsPublished
            || item.ItemType != ModerationItemType.ContentReport || item.Status != ModerationItemStatus.ChangesRequested
            || item.RevisionDueAt is null)
            return (null, null);
        // Có yêu cầu sửa mới hơn của cùng truyện → hạn của mục này đã bị thay thế.
        if (await uow.Repository<ModerationItem>().ExistsAsync(
                x => x.StoryId == storyId && x.ItemType == ModerationItemType.ContentReport
                     && x.Status == ModerationItemStatus.ChangesRequested && !x.IsDeleted
                     && (x.DecidedAt > item.DecidedAt || (x.DecidedAt == item.DecidedAt && x.Id > itemId)), ct))
            return (null, null);
        return (item, story);
    }

    private Task<bool> HasPendingResubmissionAsync(int itemId, CancellationToken ct) =>
        uow.Repository<ModerationItem>().ExistsAsync(
            x => x.PreviousItemId == itemId && x.ItemType == ModerationItemType.PublicStoryReview && !x.IsDeleted
                 && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct);

    /// <summary>Đi theo chuỗi gửi lại (PreviousItemId) từ mục này, tìm lần duyệt công khai Approved sau quyết định.</summary>
    private async Task<bool> HasApprovedResubmissionAsync(ModerationItem item, CancellationToken ct)
    {
        var seen = new HashSet<int> { item.Id };
        var frontier = new List<int> { item.Id };
        while (frontier.Count > 0)
        {
            var ids = frontier;
            var next = (await uow.Repository<ModerationItem>().FindAsync(
                    x => x.StoryId == item.StoryId && x.PreviousItemId != null && ids.Contains(x.PreviousItemId.Value)
                         && x.ItemType == ModerationItemType.PublicStoryReview && !x.IsDeleted,
                    cancellationToken: ct)).ToList();
            if (next.Any(x => x.Status == ModerationItemStatus.Approved && x.DecidedAt > item.DecidedAt)) return true;
            frontier = next.Where(x => seen.Add(x.Id)).Select(x => x.Id).ToList();
        }
        return false;
    }

    private static string Payload(Story story, ModerationItem item) => JsonSerializer.Serialize(new
    {
        storyId = story.Id, storyTitle = story.Title, moderationItemId = item.Id, revisionDueAt = item.RevisionDueAt
    });
}
