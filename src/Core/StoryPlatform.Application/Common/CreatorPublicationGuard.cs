using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Common;

/// <summary>Submitted versions are immutable, including after withdrawal or a moderation decision.</summary>
public static class CreatorPublicationGuard
{
    public static void EnsureInWorkspace(Story story)
    {
        if (story.IsDeleted || story.WorkspaceRemovedAt != null)
        {
            throw new NotFoundException("Story", story.Id);
        }
    }

    public static void EnsureNotInTrash(Story story)
    {
        EnsureInWorkspace(story);
        if (story.Scope == StoryScope.Creator && story.TrashedAt != null)
        {
            throw new ConflictException("STORY_IN_TRASH", "STORY_IN_TRASH");
        }
    }

    public static void EnsureNotRemovedAndLocked(Story story)
    {
        if (story.Scope == StoryScope.Creator && StoryModerationPolicy.IsRemovedAndLocked(story))
        {
            throw new ConflictException("STORY_REMOVED_AND_LOCKED", "STORY_REMOVED_AND_LOCKED");
        }
    }

    public static void EnsureActiveAndUnlocked(Story story)
    {
        EnsureNotInTrash(story);
        EnsureNotRemovedAndLocked(story);
    }

    // FirstOrDefaultAsync is intentionally a no-tracking database read in GenericRepository.
    // Call under the story transaction lock when used before a write.
    // allowSubmittedVersion: bỏ qua riêng điều kiện "phiên bản đã nộp duyệt là bất biến" cho thay đổi chỉ trên Story (như ảnh bìa),
    // vẫn chặn khi truyện đang công khai, đang có mục duyệt/gỡ mở, bị từ chối, đã lưu trữ hoặc đã xóa.
    // allowPublished: cho thay đổi không đụng nội dung đã công khai (gói hội thoại của truyện); mọi khóa kiểm duyệt khác vẫn giữ.
    public static async Task EnsureWritableAsync(IUnitOfWork uow, int storyId, int? versionId, CancellationToken ct, bool contentMutation = false,
        bool allowSubmittedVersion = false, bool allowPublished = false)
    {
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId, cancellationToken: ct)
            ?? throw new NotFoundException("Story", storyId);
        if (story.Scope != StoryScope.Creator)
        {
            if (contentMutation) await EnsurePackageMutableAsync(uow, storyId, versionId, ct);
            return;
        }
        if (story.WorkspaceRemovedAt != null)
            throw new NotFoundException("Story", storyId);
        if (story.TrashedAt != null)
            throw new ConflictException("STORY_IN_TRASH", "STORY_IN_TRASH");
        EnsureNotRemovedAndLocked(story);
        if (story.IsDeleted || story.IsPublished && !allowPublished || story.Status == StoryStatus.Rejected)
            throw new ConflictException("CREATOR_PUBLICATION_LOCKED");
        if (await uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == storyId && !x.IsDeleted &&
            (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval) &&
            (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct))
            throw new ConflictException("CREATOR_PUBLICATION_LOCKED");
        var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId &&
            (versionId.HasValue ? x.Id == versionId.Value : x.IsCurrent), cancellationToken: ct);
        if (versionId.HasValue && version == null) throw new ConflictException("STALE_STORY_VERSION");
        if (!allowSubmittedVersion && version != null && (!version.IsCurrent || version.Moderation.ReviewStatus != VersionReviewStatus.None ||
            version.Moderation.ReviewSubmittedAt != null || await uow.Repository<ModerationItem>().ExistsAsync(x =>
                x.ItemType == ModerationItemType.PublicStoryReview && x.StoryVersionId == version.Id, ct)))
            throw new ConflictException("SUBMITTED_VERSION_IMMUTABLE_CREATE_REVISION");
        if (contentMutation) await EnsurePackageMutableAsync(uow, storyId, versionId, ct);
    }

    private static async Task EnsurePackageMutableAsync(IUnitOfWork uow, int storyId, int? versionId, CancellationToken ct)
    {
        var target = versionId ?? (await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent, cancellationToken: ct))?.Id;
        if (target.HasValue && await uow.Repository<StoryAuthoringOperation>().ExistsAsync(
            x => x.StoryId == storyId && x.StoryVersionId == target && x.Kind == "package-confirm", ct))
            throw new ConflictException("CONFIRMED_CONTENT_PACKAGE_IMMUTABLE");
    }

    public static async Task<T> WriteAsync<T>(IUnitOfWork uow, int storyId, int? versionId,
        Func<Task<T>> action, CancellationToken ct)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            await EnsureWritableAsync(uow, storyId, versionId, ct, contentMutation: true);
            var result = await action();
            await uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }
}
