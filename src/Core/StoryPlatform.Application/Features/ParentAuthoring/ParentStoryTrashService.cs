using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed class ParentStoryTrashService(IUnitOfWork uow, IAccessPolicy access, IAuditLogWriter audit, TimeProvider? clock = null)
{
    private const string TrashKind = "ParentStory";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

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

        var items = stories.Select(s => new CreatorTrashedStoryDto(s.Id, s.Title ?? string.Empty, s.Source.ToString(),
            s.Status.ToString(), "None", TrashKind, s.TrashedAt!.Value, s.RestoreDeadlineAt!.Value,
            s.CoverImageUrl, s.AuthoringLastVersionNo, null, [], true)).ToList();
        return new PagedResult<CreatorTrashedStoryDto>(items, total, pageIndex, pageSize);
    }

    public Task<CreatorTrashActionResultDto> MoveAsync(int userId, int storyId, CancellationToken ct) =>
        UpdateAsync(userId, storyId, async story =>
        {
            if (story.IsDeleted)
                throw new ConflictException("STORY_IN_TRASH", "STORY_IN_TRASH");
            if (story.IsPublished || story.Status == StoryStatus.MediaProcessing ||
                await CreatorStoryTrashPolicy.HasActiveWorkOrOpenRecordsAsync(uow, storyId, ct) ||
                await uow.Repository<ParentStoryPackage>().ExistsAsync(p => p.StoryId == storyId &&
                    (p.Status == "PendingCheck" || p.Status == "Checking" || p.Status == "Generating"), ct))
                throw new ConflictException("PARENT_TRASH_NOT_ELIGIBLE", "PARENT_TRASH_NOT_ELIGIBLE");

            var now = _clock.GetUtcNow().UtcDateTime;
            var deadline = now.AddDays(15);
            // Use the existing soft-delete visibility boundary for authoring, library and child reading.
            story.IsDeleted = true;
            story.TrashedAt = now;
            story.RestoreDeadlineAt = deadline;
            story.AiActivityMode = AiActivityMode.None;
            story.AiActivityStartedAt = null;
            return new CreatorTrashActionResultDto(storyId, TrashKind, now, deadline);
        }, "ParentStoryMovedToTrash", ct);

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
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            stories.Update(story);
            await audit.LogAsync(userId, action, nameof(Story), storyId, null,
                new { story.TrashedAt, story.RestoreDeadlineAt }, ct);
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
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
