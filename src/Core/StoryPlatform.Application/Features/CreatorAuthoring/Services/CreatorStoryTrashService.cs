using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Application.Features.ManualAuthoring.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorAuthoring.Services;

public sealed class CreatorStoryTrashService(
    IUnitOfWork uow,
    IAuditLogWriter? audit = null,
    ITokenQuotaService? tokenQuota = null,
    IStoryCoverResolver? covers = null,
    IAccessPolicy? accessPolicy = null,
    TimeProvider? clock = null,
    IStoryTrashExpirationService? expiration = null,
    IRealtimeActivityPublisher? realtime = null,
    ISystemSettingsProvider? settings = null) : ICreatorStoryTrashService
{
    private readonly IAccessPolicy _accessPolicy = accessPolicy ?? AccessPolicy.Default(uow);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);

    public async Task<PagedResult<CreatorTrashedStoryDto>> ListTrashAsync(
        int userId, int pageIndex = 1, int pageSize = 20, CancellationToken ct = default)
    {
        await EnsureCreatorAccessAsync(userId, AccessMode.Read, ct);
        if (pageIndex < 1 || pageSize is < 1 or > 100)
        {
            throw new BadRequestException("PAGINATION_INVALID");
        }

        var rows = await uow.Repository<Story>().GetPagedAsync(
            pageIndex,
            pageSize,
            s => s.Scope == StoryScope.Creator && s.AuthorUserId == userId
                 && !s.IsDeleted && s.TrashedAt != null && s.WorkspaceRemovedAt == null,
            q => q.OrderBy(s => s.RestoreDeadlineAt).ThenByDescending(s => s.Id),
            cancellationToken: ct);

        if (rows.Items.Count == 0)
        {
            return new PagedResult<CreatorTrashedStoryDto>([], rows.TotalCount, pageIndex, pageSize);
        }

        var storyIds = rows.Items.Select(s => s.Id).ToList();
        var versionRepo = uow.Repository<StoryVersion>();
        var versionsByStory = versionRepo is null
            ? new Dictionary<int, List<StoryVersion>>()
            : (await versionRepo.FindAsync(v => storyIds.Contains(v.StoryId) && !v.IsDeleted, cancellationToken: ct))
                .GroupBy(v => v.StoryId)
                .ToDictionary(g => g.Key, g => g.ToList());

        var numbers = versionRepo is null
            ? new Dictionary<int, int>()
            : await PublicVersionNumbers.LoadAsync(uow, storyIds, ct);

        var sceneCovers = rows.Items.Select(s => s.CoverImageUrl).Where(StoryCover.IsSceneRef).ToList();
        var resolveCover = covers is not null && sceneCovers.Count > 0
            ? await covers.ResolveAsync(sceneCovers, ct)
            : null;
        var utcNow = _clock.GetUtcNow().UtcDateTime;

        var items = rows.Items.Select(s =>
        {
            versionsByStory.TryGetValue(s.Id, out var storyVersions);
            var latest = storyVersions?.OrderByDescending(v => v.VersionNo).FirstOrDefault();
            var lastVersionNo = latest is null ? 0 : numbers.GetValueOrDefault(latest.Id, latest.VersionNo);
            var cover = resolveCover is not null && StoryCover.IsSceneRef(s.CoverImageUrl)
                ? resolveCover(s.CoverImageUrl)
                : s.CoverImageUrl;
            var isLocked = StoryModerationPolicy.IsRemovedAndLocked(s);
            var outcome = s.ModerationOutcome != StoryModerationOutcome.None
                ? s.ModerationOutcome.ToString()
                : (isLocked ? StoryModerationOutcome.RemoveAndLock.ToString() : "None");
            var trashKind = (s.TrashKind ?? (isLocked ? StoryTrashKind.RemovedAndLocked : StoryTrashKind.UnsentDraft)).ToString();
            var trashedAt = s.TrashedAt ?? utcNow;
            // Dòng cũ thiếu hạn: dùng mặc định, không theo cấu hình đang đặt.
            var deadline = s.RestoreDeadlineAt
                ?? trashedAt.AddDays(SystemSettingCatalog.Get(SystemSettingKeys.StoryTrashRetentionDays).Default);
            var canRestore = s.WorkspaceRemovedAt == null && s.TrashPurgeStartedAt == null && deadline > utcNow;
            return new CreatorTrashedStoryDto(
                s.Id,
                string.IsNullOrWhiteSpace(s.Title) ? $"Truyện #{s.Id}" : s.Title!,
                s.Source.ToString(),
                s.Status.ToString(),
                outcome,
                trashKind,
                trashedAt,
                deadline,
                cover,
                lastVersionNo,
                s.ArchivedReason?.ToString(),
                StoryModerationParts.Parse(s.ViolatedPartsJson),
                canRestore);
        }).ToList();

        return new PagedResult<CreatorTrashedStoryDto>(items, rows.TotalCount, pageIndex, pageSize);
    }

    public async Task<CreatorTrashActionResultDto> MoveToTrashAsync(
        int userId, int storyId, CancellationToken ct = default)
    {
        await EnsureCreatorAccessAsync(userId, AccessMode.Write, ct);
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireAccountAiActivityLockAsync(userId, ct);
            await uow.AcquireTransactionLockAsync(-userId, ct);
            await uow.AcquireTransactionLockAsync(storyId, ct);

            var story = await LoadOwnedCreatorStoryAsync(userId, storyId, ct);
            var eval = await CreatorStoryTrashPolicy.EvaluateAsync(uow, story, ct);
            if (!eval.Eligible)
            {
                var code = eval.RejectionCode ?? "TRASH_NOT_ELIGIBLE";
                throw new ConflictException(code, code);
            }

            var utcNow = _clock.GetUtcNow().UtcDateTime;
            var deadline = utcNow.AddDays(await _settings.GetIntAsync(SystemSettingKeys.StoryTrashRetentionDays, ct));
            var trashKind = eval.TrashKind!.Value;

            story.TrashedAt = utcNow;
            story.RestoreDeadlineAt = deadline;
            story.TrashKind = trashKind;
            story.TrashPurgeStartedAt = null;
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            story.AiActivityMode = AiActivityMode.None;
            story.AiActivityStartedAt = null;
            uow.Repository<Story>().Update(story);

            if (trashKind == StoryTrashKind.UnsentDraft)
            {
                // Chỉ trả lượt khi AI chưa tạo gì hoặc bước gần nhất lỗi do hệ thống (truyện tự viết: khi AI chưa tạo học liệu); lượt cũ vẫn được trả như trước.
                if (tokenQuota is not null)
                {
                    await tokenQuota.SettleStoryCreditAsync(storyId, ct);
                }
                else if (uow.Repository<CreditUsage>() is not null && uow.Repository<CreditLot>() is not null)
                {
                    await TokenQuotaService.SettleStoryCreditAsync(uow, storyId, ct);
                }
            }

            if (audit is not null)
            {
                await audit.LogAsync(userId, "CreatorStoryMovedToTrash", nameof(Story), storyId, null,
                    new { storyId, trashKind = trashKind.ToString(), trashedAt = utcNow, restoreDeadlineAt = deadline }, ct);
            }

            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            await NotifyOwnerAsync(userId, storyId, "story_trashed", ct);

            return new CreatorTrashActionResultDto(story.Id, trashKind.ToString(), utcNow, deadline);
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<CreatorDraftDto> RestoreFromTrashAsync(
        int userId, int storyId, CancellationToken ct = default)
    {
        await EnsureCreatorAccessAsync(userId, AccessMode.Write, ct);
        Story restoredStory;
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var story = await LoadOwnedCreatorStoryAsync(userId, storyId, ct);
            if (!story.TrashedAt.HasValue)
            {
                throw new ConflictException("TRASH_ALREADY_ACTIVE", "TRASH_ALREADY_ACTIVE");
            }

            var utcNow = _clock.GetUtcNow().UtcDateTime;
            if (story.TrashPurgeStartedAt.HasValue || !story.RestoreDeadlineAt.HasValue || story.RestoreDeadlineAt.Value <= utcNow)
            {
                throw new ConflictException("TRASH_RESTORE_EXPIRED", "TRASH_RESTORE_EXPIRED");
            }

            var previousKind = story.TrashKind?.ToString();
            story.TrashedAt = null;
            story.RestoreDeadlineAt = null;
            story.TrashKind = null;
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            uow.Repository<Story>().Update(story);

            if (audit is not null)
            {
                await audit.LogAsync(userId, "CreatorStoryRestoredFromTrash", nameof(Story), storyId, null,
                    new { storyId, previousKind, restoredAt = utcNow }, ct);
            }

            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            restoredStory = story;
            await NotifyOwnerAsync(userId, storyId, "story_restored", ct);
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        var mapped = await ManualAuthoringService.MapDraftsAsync(uow, covers, [restoredStory], ct);
        return mapped[0];
    }

    public async Task DeleteFromTrashAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await EnsureCreatorAccessAsync(userId, AccessMode.Write, ct);
        var story = await LoadOwnedCreatorStoryAsync(userId, storyId, ct);
        if (!story.TrashedAt.HasValue)
        {
            throw new ConflictException("STORY_NOT_IN_TRASH", "STORY_NOT_IN_TRASH");
        }

        if (expiration is null || !await expiration.PurgeNowAsync(storyId, _clock.GetUtcNow().UtcDateTime, userId, ct))
        {
            throw new ConflictException("TRASH_PURGE_FAILED", "TRASH_PURGE_FAILED");
        }

        await NotifyOwnerAsync(userId, storyId, "story_deleted", ct);
    }

    // Báo cho các tab/thiết bị khác của chính Creator để thư viện và thùng rác tự cập nhật; best-effort.
    private async Task NotifyOwnerAsync(int userId, int storyId, string action, CancellationToken ct)
    {
        if (realtime is null) return;
        try
        {
            await realtime.PublishToUserAsync(userId, new RealtimeActivityEvent(RealtimeTopics.CreatorStories, action, StoryId: storyId), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Lỗi realtime không được làm hỏng thao tác đã lưu.
        }
    }

    private async Task EnsureCreatorAccessAsync(int userId, AccessMode mode, CancellationToken ct)
    {
        var user = await uow.Repository<UserAccount>().GetByIdAsync(userId, ct);
        var roleRepo = uow.Repository<Role>();
        if (roleRepo is not null && await roleRepo.ExistsAsync(_ => true, ct))
        {
            await _accessPolicy.EnsureAsync(
                userId,
                user?.Role == UserRole.User ? Permissions.Parent.CommunityPublish : Permissions.Creator.Studio,
                mode: mode,
                deniedMessage: "Chỉ Creator đang hoạt động mới quản lý được thùng rác truyện.",
                cancellationToken: ct);
            return;
        }

        if (!StoryPlatform.Application.Common.CommunityAuthorAccess.IsActiveAuthor(user, DateTime.UtcNow))
        {
            throw new ForbiddenException("Chỉ Creator đang hoạt động mới quản lý được thùng rác truyện.");
        }
    }

    private async Task<Story> LoadOwnedCreatorStoryAsync(int userId, int storyId, CancellationToken ct)
    {
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story is null || story.IsDeleted || story.WorkspaceRemovedAt != null
            || story.Scope != StoryScope.Creator || story.AuthorUserId != userId)
        {
            throw new NotFoundException("Story", storyId);
        }

        return story;
    }
}
