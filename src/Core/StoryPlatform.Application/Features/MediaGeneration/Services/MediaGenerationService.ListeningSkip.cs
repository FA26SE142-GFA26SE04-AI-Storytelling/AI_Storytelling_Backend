using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    // Mỗi tuổi phải còn ít nhất một tương tác, nên tương tác cuối cùng của một tuổi không bỏ được.
    private static bool CanSkipInteraction(Story? story, ListeningInteraction interaction, IReadOnlyList<ListeningInteraction> all) =>
        story?.Source == StorySource.Ai && interaction.TargetAge is int age && all.Any(x => x.Id != interaction.Id && x.TargetAge == age);

    /// <summary>
    /// Người tạo bỏ hẳn một tương tác có tranh hoặc âm thanh đã dừng vì lỗi, để phần còn lại của gói media hoàn tất.
    /// Không áp dụng cho tranh và giọng đọc của chính truyện.
    /// </summary>
    public async Task<MediaGenerationProgress> SkipListeningInteractionAsync(
        int userId, int storyId, int interactionId, CancellationToken cancellationToken = default)
    {
        await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
        bool packageStopped;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var story = await FreshAsync<Story>(storyId, cancellationToken) ?? throw new NotFoundException("Story", storyId);
            MediaStoryAccess.EnsureSupported(story);
            await EnsureMutationPermissionAsync(story, userId, cancellationToken);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, null, cancellationToken);
            if (story.Status != StoryStatus.MediaProcessing) throw new ConflictException("MEDIA_JOB_RETRY_NOT_ALLOWED");
            var job = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(x => x.StoryId == storyId &&
                    x.Operation == GenerationJobOperation.GenerateMediaPackage && x.ParentStoryPackageId == null && !x.IsDeleted,
                    cancellationToken: cancellationToken)).OrderByDescending(x => x.Id).FirstOrDefault()
                ?? throw new NotFoundException("Media generation job", storyId);
            var failedImages = await FindFailedImageBranchAsync(job, cancellationToken);
            if (job.Status != GenerationJobStatus.Failed && failedImages is null) throw new ConflictException("MEDIA_JOB_NOT_FAILED");
            var versionId = job.StoryVersionId ?? throw new ConflictException("INVALID_MEDIA_HANDOFF");
            var version = await FreshAsync<StoryVersion>(versionId, cancellationToken);
            if (version is not { IsCurrent: true }) throw new ConflictException("INVALID_MEDIA_HANDOFF");

            var interactions = await LoadListeningInteractionsAsync(versionId, cancellationToken);
            var interaction = interactions.FirstOrDefault(x => x.Id == interactionId)
                ?? throw new NotFoundException("Listening interaction", interactionId);
            if (!CanSkipInteraction(story, interaction, interactions)) throw new ConflictException("LISTENING_INTERACTION_REQUIRED");
            if ((await GetListeningMediaIssuesAsync(job, version.MediaState.MediaPackageRevision, cancellationToken)).All(x => x.InteractionId != interactionId))
                throw new ConflictException("LISTENING_INTERACTION_NOT_STUCK");

            await RemoveInteractionAsync(interaction, cancellationToken);
            ListeningSkips.Add(job, interaction.TargetAge!.Value, interaction.Type);
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            RotateToken(job);
            if (failedImages is not null)
            {
                // Không còn ảnh nào hỏng thì nhánh ảnh xong luôn; còn thì vẫn chờ người dùng bỏ tiếp hoặc thử lại.
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                var completed = await _unitOfWork.Repository<MediaAssetGenerationTask>().CountAsync(x => x.BranchJobId == failedImages.Id && !x.IsDeleted &&
                    x.PackageRevision == failedImages.MediaPackageRevision && x.Status != GenerationJobStatus.Completed, cancellationToken) == 0;
                if (completed)
                {
                    failedImages.Status = GenerationJobStatus.Completed;
                    failedImages.ErrorCode = null;
                    failedImages.CompletedAt = _clock.GetUtcNow().UtcDateTime;
                    _unitOfWork.Repository<StoryGenerationJob>().Update(failedImages);
                    RotateToken(failedImages);
                }
            }
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            _logger.LogInformation("Listening interaction skipped Story={StoryId} Version={VersionId} Interaction={InteractionId} Type={Type} User={UserId}",
                storyId, versionId, interactionId, interaction.Type, userId);
            packageStopped = job.Status == GenerationJobStatus.Failed;
        }
        catch
        {
            await RollbackMediaAsync(CancellationToken.None);
            throw;
        }
        // Cả gói đã dừng: chạy lại phần còn thiếu; tranh và giọng đọc đã xong được giữ nguyên.
        return packageStopped ? await RetryAsync(userId, storyId, cancellationToken) : await GetProgressAsync(userId, storyId, cancellationToken);
    }

    private async Task RemoveInteractionAsync(ListeningInteraction interaction, CancellationToken ct)
    {
        var options = await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted, cancellationToken: ct);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.ListeningInteractionId == interaction.Id &&
            x.StoryVersionId == interaction.StoryVersionId && x.ParentStoryPackageId == null && !x.IsDeleted, cancellationToken: ct);
        var assetIds = assets.Select(x => x.Id).ToList();
        var tasks = await _unitOfWork.Repository<MediaAssetGenerationTask>().FindAsync(x => assetIds.Contains(x.MediaAssetId) && !x.IsDeleted, cancellationToken: ct);
        void Remove<T>(IEnumerable<T> items) where T : BaseEntity
        {
            foreach (var item in items) { item.IsDeleted = true; _unitOfWork.Repository<T>().Update(item); }
        }
        Remove(tasks); Remove(assets); Remove(options); Remove([interaction]);
    }
}
