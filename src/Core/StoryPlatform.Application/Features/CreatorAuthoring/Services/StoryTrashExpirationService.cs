using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorAuthoring.Services;

public sealed class StoryTrashExpirationService(
    IUnitOfWork uow,
    IMediaStorage? mediaStorage = null,
    IAuditLogWriter? audit = null,
    ILogger<StoryTrashExpirationService>? logger = null) : IStoryTrashExpirationService
{
    public async Task<int> PurgeExpiredAsync(DateTime utcNow, int batchSize = 50, CancellationToken ct = default)
    {
        var clampedBatch = Math.Clamp(batchSize, 1, 500);
        var storyRepo = uow.Repository<Story>();
        if (storyRepo is null) return 0;

        var candidates = (await storyRepo.FindAsync(
                s => s.Scope == StoryScope.Creator
                     && !s.IsDeleted
                     && s.WorkspaceRemovedAt == null
                     && s.TrashedAt != null
                     && s.RestoreDeadlineAt != null
                     && s.RestoreDeadlineAt <= utcNow,
                cancellationToken: ct))
            .OrderBy(s => s.RestoreDeadlineAt)
            .ThenBy(s => s.Id)
            .Take(clampedBatch)
            .Select(s => s.Id)
            .ToList();

        var processed = 0;
        foreach (var storyId in candidates)
        {
            if (ct.IsCancellationRequested) break;
            if (await ProcessCandidateAsync(storyId, utcNow, ct))
            {
                processed++;
            }
        }

        processed += await HideExpiredParentStoriesAsync(utcNow, clampedBatch, ct);
        return processed;
    }

    public Task<bool> PurgeNowAsync(int storyId, DateTime utcNow, int? actorUserId = null, CancellationToken ct = default) =>
        ProcessCandidateAsync(storyId, utcNow, ct, ignoreDeadline: true, actorUserId);

    // Truyện Parent dùng soft-delete (IsDeleted) nên đã vô hình với bé; hết thời hạn lưu chỉ cần khóa vĩnh viễn
    // (không khôi phục được) và giữ nguyên bản ghi lịch sử đọc/gói truyện để phục vụ kiểm toán.
    private async Task<int> HideExpiredParentStoriesAsync(DateTime utcNow, int batchSize, CancellationToken ct)
    {
        var storyRepo = uow.Repository<Story>();
        var (expired, _) = await storyRepo.GetPagedIncludingDeletedAsync(1, batchSize,
            s => s.Scope == StoryScope.Parent && s.IsDeleted && s.WorkspaceRemovedAt == null
                 && s.TrashedAt != null && s.RestoreDeadlineAt != null && s.RestoreDeadlineAt <= utcNow,
            q => q.OrderBy(s => s.RestoreDeadlineAt).ThenBy(s => s.Id), ct);

        var hidden = 0;
        foreach (var storyId in expired.Select(s => s.Id).ToList())
        {
            if (ct.IsCancellationRequested) break;
            await uow.BeginTransactionAsync(ct);
            try
            {
                await uow.AcquireTransactionLockAsync(storyId, ct);
                var (rows, _) = await storyRepo.GetPagedIncludingDeletedAsync(1, 1,
                    s => s.Id == storyId && s.Scope == StoryScope.Parent && s.IsDeleted && s.WorkspaceRemovedAt == null
                         && s.TrashedAt != null && s.RestoreDeadlineAt != null && s.RestoreDeadlineAt <= utcNow,
                    q => q.OrderBy(s => s.Id), ct);
                var story = rows.SingleOrDefault();
                if (story is null)
                {
                    await uow.RollbackTransactionAsync(CancellationToken.None);
                    continue;
                }

                story.WorkspaceRemovedAt = utcNow;
                story.TrashPurgeStartedAt ??= utcNow;
                storyRepo.Update(story);
                if (audit is not null)
                {
                    await audit.LogAsync(null, "ParentTrashExpiredWorkspaceHidden", nameof(Story), storyId, null,
                        new { storyId, trashedAt = story.TrashedAt, restoreDeadlineAt = story.RestoreDeadlineAt, workspaceRemovedAt = utcNow }, ct);
                }

                await uow.SaveChangesAsync(ct);
                await uow.CommitTransactionAsync(ct);
                hidden++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                uow.DiscardTrackedChanges();
                logger?.LogWarning(ex, "Failed to finalize expired parent trash story {StoryId}", storyId);
            }
        }

        return hidden;
    }

    private async Task<bool> ProcessCandidateAsync(
        int storyId, DateTime utcNow, CancellationToken ct, bool ignoreDeadline = false, int? actorUserId = null)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
            if (!IsStillExpiredCandidate(story, utcNow, ignoreDeadline))
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                return false;
            }

            if (!await IsEligibleForPurgeAsync(story!, ct))
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                return false;
            }

            var isRemovedAndLocked = StoryModerationPolicy.IsRemovedAndLocked(story!);
            var hasRetainedReferences = !isRemovedAndLocked && await HasRetainedReferencesAsync(storyId, ct);
            story!.TrashPurgeStartedAt ??= utcNow;

            if (isRemovedAndLocked || hasRetainedReferences)
            {
                story.WorkspaceRemovedAt = utcNow;
                story.AiActivityMode = AiActivityMode.None;
                story.AiActivityStartedAt = null;
                uow.Repository<Story>().Update(story);
                if (audit is not null)
                {
                    await audit.LogAsync(actorUserId, "CreatorTrashRemovedWorkspaceHidden", nameof(Story), storyId, null,
                        new { storyId, trashedAt = story.TrashedAt, restoreDeadlineAt = story.RestoreDeadlineAt,
                            workspaceRemovedAt = utcNow, hasRetainedReferences }, ct);
                }

                await uow.SaveChangesAsync(ct);
                await uow.CommitTransactionAsync(ct);
                return true;
            }

            uow.Repository<Story>().Update(story);
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            uow.DiscardTrackedChanges();
            logger?.LogWarning(ex, "Failed to claim expired trash story {StoryId}", storyId);
            return false;
        }

        var exclusivePaths = await CollectExclusiveStoragePathsAsync(storyId, ct);
        if (mediaStorage is not null && exclusivePaths.Count > 0)
        {
            foreach (var path in exclusivePaths)
            {
                try
                {
                    await mediaStorage.DeleteAsync(path, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger?.LogWarning(ex, "Failed to delete exclusive trash media {StoragePath} for story {StoryId}; will retry.", path, storyId);
                    return false;
                }
            }
        }

        return await HardDeleteUnsentDraftAsync(storyId, utcNow, exclusivePaths.Count, ct, ignoreDeadline, actorUserId);
    }

    private async Task<bool> HasRetainedReferencesAsync(int storyId, CancellationToken ct)
    {
        // These rows belong to event or reading history and may still have restricted foreign keys
        // after a soft delete. Preserve the draft as a hidden record whenever that history refers to it.
        return await HasReference<EventSubmission>(x => x.StoryId == storyId || x.SimilarityReferenceStoryId == storyId)
            || await HasReference<EventStory>(x => x.StoryId == storyId)
            || await HasReference<StorySummary>(x => x.StoryId == storyId)
            || await HasReference<ReadingSession>(x => x.StoryId == storyId)
            || await HasReference<ReadingProgress>(x => x.StoryId == storyId)
            || await HasReference<ReadingRoadmapItem>(x => x.StoryId == storyId)
            || await HasReference<ChildRoadmapItem>(x => x.StoryId == storyId)
            || await HasReference<ModerationItem>(x => x.StoryId == storyId)
            || await HasReference<ModerationReviewView>(x => x.StoryId == storyId)
            || await HasReference<ContentReport>(x => x.StoryId == storyId)
            || await HasReference<StoryRating>(x => x.StoryId == storyId)
            || await HasReference<ParentStoryOperation>(x => x.StoryId == storyId)
            || await HasReference<ParentStoryPackage>(x => x.StoryId == storyId);

        async Task<bool> HasReference<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : class
        {
            var repository = uow.Repository<T>();
            return repository is not null && await repository.ExistsIncludingDeletedAsync(predicate, ct);
        }
    }

    private static bool IsStillExpiredCandidate(Story? story, DateTime utcNow, bool ignoreDeadline = false) =>
        story is not null
        && story.Scope == StoryScope.Creator
        && !story.IsDeleted
        && story.WorkspaceRemovedAt == null
        && story.TrashedAt.HasValue
        && (ignoreDeadline || (story.RestoreDeadlineAt.HasValue && story.RestoreDeadlineAt.Value <= utcNow));

    private async Task<bool> IsEligibleForPurgeAsync(Story story, CancellationToken ct)
    {
        // Tái sử dụng đúng CreatorStoryTrashPolicy bằng cách bỏ tạm TrashedAt trong bản sao đánh giá hoặc dùng Evaluate trực tiếp.
        var snapshot = new Story
        {
            Id = story.Id,
            Scope = story.Scope,
            AuthorUserId = story.AuthorUserId,
            IsDeleted = story.IsDeleted,
            WorkspaceRemovedAt = story.WorkspaceRemovedAt,
            TrashedAt = null,
            IsPublished = story.IsPublished,
            Status = story.Status,
            ArchivedAt = story.ArchivedAt,
            ArchivedReason = story.ArchivedReason,
            ModerationOutcome = story.ModerationOutcome
        };
        var eval = await CreatorStoryTrashPolicy.EvaluateAsync(uow, snapshot, ct);
        return eval.Eligible;
    }

    private async Task<List<string>> CollectExclusiveStoragePathsAsync(int storyId, CancellationToken ct)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        var previewByOriginal = new Dictionary<string, string>(StringComparer.Ordinal);
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story is not null && IsRelativeStorageKey(story.CoverImageUrl))
        {
            candidates.Add(story.CoverImageUrl!.Trim().Replace('\\', '/').Trim('/'));
        }

        var versionRepo = uow.Repository<StoryVersion>();
        var versionIds = versionRepo is null
            ? []
            : (await versionRepo.FindAsync(v => v.StoryId == storyId, cancellationToken: ct)).Select(v => v.Id).ToHashSet();

        var assetRepo = uow.Repository<MediaAsset>();
        if (assetRepo is not null && versionIds.Count > 0)
        {
            var assets = await assetRepo.FindAsync(m => versionIds.Contains(m.StoryVersionId), cancellationToken: ct);
            foreach (var asset in assets)
            {
                if (IsRelativeStorageKey(asset.Url))
                {
                    var key = asset.Url!.Trim().Replace('\\', '/').Trim('/');
                    candidates.Add(key);
                    if (MediaPreview.ValidKey(asset.Url, asset.PreviewUrl) is not null) previewByOriginal[key] = MediaPreview.KeyFor(key);
                }
            }
        }

        if (candidates.Count == 0) return [];

        var shared = new HashSet<string>(StringComparer.Ordinal);
        if (assetRepo is not null)
        {
            var otherAssets = await assetRepo.FindAsync(
                m => !versionIds.Contains(m.StoryVersionId) || m.ParentStoryPackageId != null,
                cancellationToken: ct);
            foreach (var asset in otherAssets)
            {
                if (IsRelativeStorageKey(asset.Url))
                {
                    var key = asset.Url!.Trim().Replace('\\', '/').Trim('/');
                    if (candidates.Contains(key)) shared.Add(key);
                }
            }
        }

        var otherCovers = await uow.Repository<Story>().FindAsync(
            s => s.Id != storyId && s.CoverImageUrl != null,
            cancellationToken: ct);
        foreach (var s in otherCovers)
        {
            if (IsRelativeStorageKey(s.CoverImageUrl))
            {
                var key = s.CoverImageUrl!.Trim().Replace('\\', '/').Trim('/');
                if (candidates.Contains(key)) shared.Add(key);
            }
        }

        var reportRepo = uow.Repository<ContentReport>();
        if (reportRepo is not null)
        {
            var reports = await reportRepo.FindAsync(r => r.AttachmentUrl != null, cancellationToken: ct);
            foreach (var report in reports)
            {
                if (IsRelativeStorageKey(report.AttachmentUrl))
                {
                    var key = report.AttachmentUrl!.Trim().Replace('\\', '/').Trim('/');
                    if (candidates.Contains(key)) shared.Add(key);
                }
            }
        }

        var packageRepo = uow.Repository<ParentStoryPackage>();
        if (packageRepo is not null)
        {
            var packages = await packageRepo.FindAsync(p => !p.IsDeleted && p.StoryId != storyId, cancellationToken: ct);
            foreach (var pkg in packages)
            {
                if (string.IsNullOrEmpty(pkg.ContextSnapshotJson)) continue;
                foreach (var key in candidates)
                {
                    if (pkg.ContextSnapshotJson.Contains(key, StringComparison.Ordinal))
                    {
                        shared.Add(key);
                    }
                }
            }
        }

        // Bản nhẹ đi theo ảnh gốc: ảnh gốc còn nơi khác dùng thì giữ cả hai.
        return candidates.Where(p => !shared.Contains(p))
            .SelectMany(p => previewByOriginal.TryGetValue(p, out var preview) ? new[] { p, preview } : [p])
            .ToList();
    }

    private static bool IsRelativeStorageKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        return !trimmed.Contains(':') && !trimmed.StartsWith("//", StringComparison.Ordinal);
    }

    private async Task<bool> HardDeleteUnsentDraftAsync(
        int storyId, DateTime utcNow, int deletedMediaCount, CancellationToken ct,
        bool ignoreDeadline = false, int? actorUserId = null)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
            if (!IsStillExpiredCandidate(story, utcNow, ignoreDeadline) || StoryModerationPolicy.IsRemovedAndLocked(story!)
                || !await IsEligibleForPurgeAsync(story!, ct))
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                return false;
            }

            var creditRepo = uow.Repository<CreditUsage>();
            if (creditRepo is not null)
            {
                var usages = await creditRepo.FindAsync(c => c.StoryId == storyId, cancellationToken: ct);
                foreach (var usage in usages)
                {
                    usage.StoryId = null;
                    creditRepo.Update(usage);
                }
            }

            var childStories = await uow.Repository<Story>().FindAsync(s => s.SourceStoryId == storyId, cancellationToken: ct);
            foreach (var child in childStories)
            {
                child.SourceStoryId = null;
                uow.Repository<Story>().Update(child);
            }

            var reqRepo = uow.Repository<StoryGenerationRequest>();
            IReadOnlyList<StoryGenerationRequest> requests = [];
            if (reqRepo is not null)
            {
                requests = await reqRepo.FindAsync(r => r.StoryId == storyId, cancellationToken: ct);
                foreach (var req in requests)
                {
                    req.HandoffJobId = null;
                    reqRepo.Update(req);
                }
            }

            story!.ModerationTargetVersionId = null;
            story.LatestIdeaReuseReviewId = null;
            uow.Repository<Story>().Update(story);
            await uow.SaveChangesAsync(ct);

            var versionRepo = uow.Repository<StoryVersion>();
            var versions = versionRepo is null
                ? []
                : (await versionRepo.FindAsync(v => v.StoryId == storyId, cancellationToken: ct)).ToList();
            var versionIds = versions.Select(v => v.Id).ToList();

            await DeleteWhereAsync<StoryIdeaReuseReview>(r => r.StoryId == storyId, ct);
            await DeleteWhereAsync<StoryAuthoringOperation>(o => o.StoryId == storyId, ct);

            var taskRepo = uow.Repository<StoryAssistanceTask>();
            if (taskRepo is not null)
            {
                var tasks = (await taskRepo.FindAsync(t => t.StoryId == storyId, cancellationToken: ct)).ToList();
                var taskIds = tasks.Select(t => t.Id).ToList();
                if (taskIds.Count > 0)
                {
                    await DeleteWhereAsync<StoryAssistanceStep>(s => taskIds.Contains(s.TaskId), ct);
                }
                if (tasks.Count > 0)
                {
                    taskRepo.DeleteRange(tasks);
                }
            }

            await DeleteWhereAsync<MediaAssetGenerationTask>(
                t => t.StoryId == storyId || versionIds.Contains(t.StoryVersionId), ct);
            await DeleteWhereAsync<LearningArtifactGenerationBatch>(
                b => b.StoryId == storyId || versionIds.Contains(b.StoryVersionId), ct);

            if (versionIds.Count > 0)
            {
                await DeleteWhereAsync<MediaAsset>(m => versionIds.Contains(m.StoryVersionId), ct);
                await DeleteWhereAsync<MediaContext>(c => versionIds.Contains(c.StoryVersionId), ct);

                var interactionRepo = uow.Repository<ListeningInteraction>();
                if (interactionRepo is not null)
                {
                    var interactions = (await interactionRepo.FindAsync(
                        i => versionIds.Contains(i.StoryVersionId), cancellationToken: ct)).ToList();
                    var interactionIds = interactions.Select(i => i.Id).ToList();
                    if (interactionIds.Count > 0)
                    {
                        await DeleteWhereAsync<ListeningInteractionOption>(o => interactionIds.Contains(o.ListeningInteractionId), ct);
                    }
                    if (interactions.Count > 0)
                    {
                        interactionRepo.DeleteRange(interactions);
                    }
                }

                await DeleteWhereAsync<QuizItem>(q => versionIds.Contains(q.StoryVersionId), ct);
                await DeleteWhereAsync<StoryVocabulary>(v => versionIds.Contains(v.StoryVersionId), ct);

                var sceneRepo = uow.Repository<StoryScene>();
                if (sceneRepo is not null)
                {
                    var scenes = (await sceneRepo.FindAsync(s => versionIds.Contains(s.StoryVersionId), cancellationToken: ct)).ToList();
                    var sceneIds = scenes.Select(s => s.Id).ToList();
                    if (sceneIds.Count > 0)
                    {
                        await DeleteWhereAsync<IllustrationBeat>(b => sceneIds.Contains(b.StorySceneId), ct);
                        await DeleteWhereAsync<StorySegment>(seg => sceneIds.Contains(seg.StorySceneId), ct);
                    }
                    if (scenes.Count > 0)
                    {
                        sceneRepo.DeleteRange(scenes);
                    }
                }
            }

            await DeleteWhereAsync<StoryGenerationJob>(j => j.StoryId == storyId, ct);
            // Xóa đúng các bản ghi đã gỡ HandoffJobId ở trên: đọc lại sẽ ra bản sao trùng khóa với bản EF đang theo dõi.
            if (requests.Count > 0)
            {
                reqRepo!.DeleteRange(requests);
            }
            await DeleteWhereAsync<StoryCategory>(c => c.StoryId == storyId, ct);

            if (versionRepo is not null && versions.Count > 0)
            {
                foreach (var v in versions)
                {
                    v.BaseVersionId = null;
                    v.RestoredFromVersionId = null;
                    versionRepo.Update(v);
                }
                await uow.SaveChangesAsync(ct);
                versionRepo.DeleteRange(versions);
                await uow.SaveChangesAsync(ct);
            }

            uow.Repository<Story>().Delete(story);

            if (audit is not null)
            {
                await audit.LogAsync(actorUserId, "CreatorTrashDraftHardDeleted", nameof(Story), storyId, null,
                    new { storyId, deletedVersionCount = versions.Count, deletedStoragePaths = deletedMediaCount, purgedAt = utcNow }, ct);
            }

            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            uow.DiscardTrackedChanges();
            logger?.LogWarning(ex, "Failed to hard-delete expired trash draft {StoryId}", storyId);
            return false;
        }
    }

    private async Task DeleteWhereAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate, CancellationToken ct)
        where T : class
    {
        var repo = uow.Repository<T>();
        if (repo is null) return;
        var rows = (await repo.FindAsync(predicate, cancellationToken: ct)).ToList();
        if (rows.Count > 0)
        {
            repo.DeleteRange(rows);
        }
    }
}
