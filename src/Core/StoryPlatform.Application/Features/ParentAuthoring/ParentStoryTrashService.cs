using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed class ParentStoryTrashService(
    IUnitOfWork uow, IAccessPolicy access, IAuditLogWriter audit, TimeProvider? clock = null,
    IReadingSessionInterruptService? interrupt = null, IRealtimeActivityPublisher? realtime = null,
    IStoryCoverResolver? covers = null, ITokenQuotaService? tokenQuota = null,
    ISystemSettingsProvider? settings = null)
{
    private const string TrashKind = "ParentStory";
    /// <summary>Chủ đề/hành động SignalR gửi tới bé khi truyện của bé bị phụ huynh chuyển vào thùng rác.</summary>
    public const string ChildStoryTopic = "child_story";
    /// <summary>Chủ đề SignalR gửi tới chính phụ huynh khi truyện của họ đổi trạng thái thùng rác (action = tên hành động audit).</summary>
    public const string OwnerStoriesTopic = "parent_stories";
    public const string ChildStoryTrashedAction = "story_trashed";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);

    public async Task<PagedResult<CreatorTrashedStoryDto>> ListAsync(int userId, int pageIndex, int pageSize, CancellationToken ct)
    {
        await EnsureParentAsync(userId, AccessMode.Read, ct);
        if (pageIndex < 1 || pageSize is < 1 or > 100)
            throw new BadRequestException("PAGINATION_INVALID");

        var now = _clock.GetUtcNow().UtcDateTime;
        var (stories, total) = await uow.Repository<Story>().GetPagedIncludingDeletedAsync(pageIndex, pageSize,
            s => s.Scope == StoryScope.Parent && s.AuthorUserId == userId && s.IsDeleted &&
                s.TrashedAt != null && s.RestoreDeadlineAt > now && s.WorkspaceRemovedAt == null,
            q => q.OrderBy(s => s.RestoreDeadlineAt).ThenByDescending(s => s.Id), ct);

        // Ảnh bìa lưu dạng tham chiếu cảnh (scene:...): đổi sang link đã ký như danh sách truyện thường, nếu không bé/phụ huynh thấy bìa mặc định.
        var sceneCovers = stories.Select(s => s.CoverImageUrl).Where(StoryCover.IsSceneRef).ToList();
        var resolveCover = covers is not null && sceneCovers.Count > 0 ? await covers.ResolveAsync(sceneCovers, ct) : null;

        var items = stories.Select(s => new CreatorTrashedStoryDto(s.Id, s.Title ?? string.Empty, s.Source.ToString(),
            s.Status.ToString(), "None", TrashKind, s.TrashedAt!.Value, s.RestoreDeadlineAt!.Value,
            resolveCover is not null && StoryCover.IsSceneRef(s.CoverImageUrl) ? resolveCover(s.CoverImageUrl) : s.CoverImageUrl,
            s.AuthoringLastVersionNo, null, [], true)).ToList();
        return new PagedResult<CreatorTrashedStoryDto>(items, total, pageIndex, pageSize);
    }

    public async Task<CreatorTrashActionResultDto> MoveAsync(int userId, int storyId, CancellationToken ct, bool confirm = false)
    {
        // Các bé cần báo: bé có phiên đọc bị ngắt và bé được giao truyện này.
        var affectedChildren = new HashSet<int>();
        var result = await UpdateAsync(userId, storyId, async story =>
        {
            if (story.IsDeleted)
                throw new ConflictException("STORY_IN_TRASH", "STORY_IN_TRASH");
            // Mỗi lý do chặn có mã riêng để phụ huynh biết vì sao chưa bỏ được truyện.
            if (story.IsPublished)
                throw new ConflictException("PARENT_TRASH_PUBLISHED", "PARENT_TRASH_PUBLISHED");
            if (await uow.Repository<ParentStoryPackage>().ExistsAsync(p => p.StoryId == storyId &&
                    (p.Status == "PendingCheck" || p.Status == "Checking" || p.Status == "Generating"), ct))
                throw new ConflictException("PARENT_TRASH_PACKAGE_RUNNING", "PARENT_TRASH_PACKAGE_RUNNING");
            // Trạng thái MediaProcessing có thể còn sót lại dù không còn việc nào chạy (job đã xong/lỗi): chỉ chặn khi thật sự còn việc đang chạy.
            var hasActiveWork = await CreatorStoryTrashPolicy.HasActiveWorkOrOpenRecordsAsync(uow, storyId, ct);
            if (hasActiveWork && story.Status == StoryStatus.MediaProcessing)
                throw new ConflictException("PARENT_TRASH_MEDIA_PROCESSING", "PARENT_TRASH_MEDIA_PROCESSING");
            if (hasActiveWork)
                throw new ConflictException("PARENT_TRASH_NOT_ELIGIBLE", "PARENT_TRASH_NOT_ELIGIBLE");
            if (!confirm && await IsUsedByChildAsync(storyId, ct))
                throw new ConflictException("STORY_USED_BY_CHILD", "STORY_USED_BY_CHILD");

            var now = _clock.GetUtcNow().UtcDateTime;
            var deadline = now.AddDays(await _settings.GetIntAsync(SystemSettingKeys.StoryTrashRetentionDays, ct));
            // Use the existing soft-delete visibility boundary for authoring, library and child reading.
            story.IsDeleted = true;
            story.TrashedAt = now;
            story.RestoreDeadlineAt = deadline;
            story.AiActivityMode = AiActivityMode.None;
            story.AiActivityStartedAt = null;
            // Chốt lượt đang giữ ngay thay vì chờ job dọn lượt quá hạn. Lượt đã trừ chính thức không đổi.
            if (tokenQuota is not null)
                await tokenQuota.SettleStoryCreditAsync(storyId, ct);
            // Ngắt phiên đọc đang mở cùng giao dịch với việc chuyển vào thùng rác: cả hai cùng lưu hoặc cùng hủy.
            if (interrupt is not null)
                affectedChildren.UnionWith(await interrupt.InterruptStoryForChildrenAsync(storyId, ct));
            if (story.ChildProfileId is int assignedChild)
                affectedChildren.Add(assignedChild);
            var grantedChildren = await uow.Repository<ParentStoryOperation>().FindAsync(
                op => op.StoryId == storyId && op.Kind == "FamilyConfirmation" && !op.IsDeleted && op.RevokedAt == null && op.ChildProfileId != null,
                cancellationToken: ct);
            foreach (var grant in grantedChildren)
                affectedChildren.Add(grant.ChildProfileId!.Value);
            return new CreatorTrashActionResultDto(storyId, TrashKind, now, deadline);
        }, "ParentStoryMovedToTrash", ct);

        await NotifyChildrenAsync(storyId, affectedChildren, ct);
        return result;
    }

    // Báo tức thì qua SignalR để bé đang đọc thoát êm; best-effort vì trạng thái đã lưu xong, bé vẫn bị ngắt khi app hỏi lại phiên đọc.
    private async Task NotifyChildrenAsync(int storyId, IEnumerable<int> childIds, CancellationToken ct)
    {
        if (realtime is null) return;
        foreach (var childId in childIds)
        {
            try
            {
                await realtime.PublishToChildAsync(childId,
                    new RealtimeActivityEvent(ChildStoryTopic, ChildStoryTrashedAction, StoryId: storyId), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Không để lỗi mạng realtime làm hỏng thao tác của phụ huynh.
            }
        }
    }

    // Báo cho các tab/thiết bị khác của chính phụ huynh để danh sách truyện tự cập nhật; best-effort.
    private async Task NotifyOwnerAsync(int userId, int storyId, string action, CancellationToken ct)
    {
        if (realtime is null) return;
        try
        {
            await realtime.PublishToUserAsync(userId, new RealtimeActivityEvent(OwnerStoriesTopic, action, StoryId: storyId), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Lỗi realtime không được làm hỏng thao tác đã lưu.
        }
    }

    public Task<bool> RestoreAsync(int userId, int storyId, CancellationToken ct) =>
        UpdateAsync(userId, storyId, story =>
        {
            if (!story.IsDeleted || !story.TrashedAt.HasValue)
                throw new ConflictException("TRASH_ALREADY_ACTIVE", "TRASH_ALREADY_ACTIVE");
            if (story.RestoreDeadlineAt is not DateTime deadline || deadline <= _clock.GetUtcNow().UtcDateTime)
                throw new ConflictException("TRASH_RESTORE_EXPIRED", "TRASH_RESTORE_EXPIRED");

            story.IsDeleted = false;
            story.TrashedAt = null;
            story.RestoreDeadlineAt = null;
            return Task.FromResult(true);
        }, "ParentStoryRestoredFromTrash", ct);

    /// <summary>Xóa ngay truyện đang trong thùng rác: khóa vĩnh viễn (không khôi phục được), giữ lịch sử đọc của bé.</summary>
    public Task<bool> DeleteNowAsync(int userId, int storyId, CancellationToken ct, bool confirm = false) =>
        UpdateAsync(userId, storyId, async story =>
        {
            if (!story.IsDeleted || !story.TrashedAt.HasValue)
                throw new ConflictException("STORY_NOT_IN_TRASH", "STORY_NOT_IN_TRASH");
            if (!confirm && await IsUsedByChildAsync(story.Id, ct))
                throw new ConflictException("STORY_USED_BY_CHILD", "STORY_USED_BY_CHILD");

            var now = _clock.GetUtcNow().UtcDateTime;
            story.WorkspaceRemovedAt = now;
            story.TrashPurgeStartedAt ??= now;
            return true;
        }, "ParentStoryDeletedFromTrash", ct);

    // Truyện đã được bé đọc hoặc đã xác nhận gói đọc cho bé: cần phụ huynh xác nhận rõ trước khi bỏ đi.
    private async Task<bool> IsUsedByChildAsync(int storyId, CancellationToken ct) =>
        await uow.Repository<ReadingSession>().ExistsAsync(r => r.StoryId == storyId, ct) ||
        await uow.Repository<ReadingProgress>().ExistsAsync(r => r.StoryId == storyId, ct) ||
        await uow.Repository<ParentStoryPackage>().ExistsAsync(p => p.StoryId == storyId && p.ConfirmedAt != null, ct);

    private async Task<T> UpdateAsync<T>(int userId, int storyId, Func<Story, Task<T>> update, string action, CancellationToken ct)
    {
        await EnsureParentAsync(userId, AccessMode.Write, ct);
        var stories = uow.Repository<Story>();
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireAccountAiActivityLockAsync(userId, ct);
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var (matches, _) = await stories.GetPagedIncludingDeletedAsync(1, 1,
                s => s.Id == storyId && s.Scope == StoryScope.Parent && s.AuthorUserId == userId &&
                    s.WorkspaceRemovedAt == null && (!s.IsDeleted || s.TrashedAt != null),
                q => q.OrderBy(s => s.Id), ct);
            var story = matches.SingleOrDefault() ?? throw new NotFoundException("Story", storyId);
            var result = await update(story);
            // Truyện được tải không theo dõi (AsNoTracking): phải Update trước rồi mới đổi token đồng thời,
            // nếu không EF coi token mới là giá trị gốc và UPDATE ... WHERE token = mới sẽ không khớp dòng nào.
            stories.Update(story);
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            await audit.LogAsync(userId, action, nameof(Story), storyId, null,
                new { story.TrashedAt, story.RestoreDeadlineAt }, ct);
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            await NotifyOwnerAsync(userId, storyId, action, ct);
            return result;
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            uow.DiscardTrackedChanges();
            throw;
        }
    }

    private async Task EnsureParentAsync(int userId, AccessMode mode, CancellationToken ct)
    {
        var actor = await access.EnsureAsync(userId, Permissions.Parent.StoryAuthor, mode: mode, cancellationToken: ct);
        if (actor.Role != UserRole.User)
            throw new ForbiddenException();
    }
}
