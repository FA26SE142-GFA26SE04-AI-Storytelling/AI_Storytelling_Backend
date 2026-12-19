using System.Text.Json;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.TokenQuota.Services;

namespace StoryPlatform.Application.Features.ContentGeneration.Services;

public sealed partial class ContentGenerationService
{
    private async Task<bool> RetryLearningArtifactsAsync(int userId, int storyId, string operation, CancellationToken ct)
    {
        return await InAccountAndStoryTransactionAsync(userId, storyId, async () =>
        {
            var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent && x.Content != null, cancellationToken: ct);
            if (version is null) return false;
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, version.Id, ct);
            var root = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.StoryId == storyId &&
                x.StoryVersionId == version.Id && x.Operation == GenerationJobOperation.GenerateVocabulary, cancellationToken: ct);
            if (root is null) return false;
            await _learningBatches!.ValidateSourceAsync(root.Id, story, version, userId, ct);
            var hash = LearningBatchAccess.Hash(new { kind = "learning-retry", storyId, version.Id });
            var receipt = await _unitOfWork.Repository<StoryAuthoringOperation>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.OperationId == operation, cancellationToken: ct);
            if (receipt is not null)
            {
                if (receipt.ActorUserId != userId || receipt.Kind != "learning-retry" || receipt.RequestHash != hash)
                    throw new ConflictException("LEARNING_RETRY_KEY_CONFLICT");
                return true;
            }
            if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(x => x.StoryId == storyId &&
                x.Operation != GenerationJobOperation.GenerateDiscussion &&
                x.Operation != GenerationJobOperation.GrayZoneCheck &&
                (x.Status == GenerationJobStatus.Processing || x.Status == GenerationJobStatus.Pending), ct))
                throw new ConflictException("LEARNING_JOB_ACTIVE");
            await TokenQuotaService.EnsureArtifactRetryAllowedAsync(_unitOfWork, storyId, DateTime.UtcNow, ct);
            var failedJobs = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(x => x.StoryVersionId == version.Id &&
                (x.Operation == GenerationJobOperation.GenerateVocabulary || x.Operation == GenerationJobOperation.GenerateQuiz ||
                 x.Operation == GenerationJobOperation.GenerateListeningInteraction) &&
                x.Status == GenerationJobStatus.Failed, cancellationToken: ct))
                .OrderByDescending(x => x.CompletedAt ?? x.StartedAt).ThenByDescending(x => x.Id).ToArray();
            var failed = failedJobs.FirstOrDefault();
            if (failed is null)
            {
                // Truyện tạo trước khi có bộ nghe theo tuổi: thiếu bộ nhưng không có job lỗi để chạy lại.
                if (story.Status != StoryStatus.ContentReview || story.Source != StorySource.Ai ||
                    await ListeningMediaRecovery.NextMissingAsync(_unitOfWork, story, version, ct) is not { } missing)
                    throw new ConflictException("LEARNING_JOB_NOT_FAILED");
                await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, ct);
                await QueueMissingListeningAsync(root, version.Id, missing.Age, missing.Type, ct);
                await _unitOfWork.Repository<StoryAuthoringOperation>().AddAsync(new()
                {
                    StoryId = storyId, StoryVersionId = version.Id, ActorUserId = userId, OperationId = operation,
                    Kind = "learning-retry", RequestHash = hash, OperationResponseJson = JsonSerializer.Serialize(new { missing.Age })
                }, ct);
                return true;
            }
            await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, ct);
            var batches = await _unitOfWork.Repository<LearningArtifactGenerationBatch>().FindAsync(x => x.RootJobId == root.Id, cancellationToken: ct);
            // Completed means that a batch passed its own checks, not necessarily the merged quiz checks.
            // Rebuild the rejected quiz package through its coordinator; leave validated vocabulary untouched.
            var rebuildQuiz = failed.Operation == GenerationJobOperation.GenerateQuiz && failed.ErrorCode == "QUIZ_VALIDATION_FAILED" &&
                batches.Any(x => x.Kind.StartsWith("quiz_", StringComparison.Ordinal));
            foreach (var batch in batches.Where(x => x.Status != GenerationJobStatus.Completed ||
                         rebuildQuiz && x.Kind.StartsWith("quiz_", StringComparison.Ordinal)))
            {
                _unitOfWork.Repository<LearningArtifactGenerationBatch>().Update(batch);
                batch.Status = GenerationJobStatus.Pending; batch.AttemptCount = 0;
                batch.ErrorCode = rebuildQuiz && batch.Kind.StartsWith("quiz_", StringComparison.Ordinal)
                    ? "QUIZ_VALIDATION_FAILED" : LearningValidationFeedback.Normalize(batch.ErrorCode);
                batch.LeaseExpiresAt = batch.NextAttemptAt = batch.CompletedAt = null;
                batch.ResultJson = null; batch.ShortfallReason = null;
                batch.ConcurrencyToken = Guid.NewGuid().ToString("N");
                _unitOfWork.Repository<LearningArtifactGenerationBatch>().Update(batch);
            }
            var resume = rebuildQuiz ? root : failed;
            // Các tương tác chạy song song nên có thể nhiều loại cùng lỗi: một lần bấm Thử lại mở lại tất cả.
            var resumeAll = resume.Operation == GenerationJobOperation.GenerateListeningInteraction && !ListeningMediaRecovery.IsRecoveryJob(resume)
                ? failedJobs.Where(x => x.Operation == GenerationJobOperation.GenerateListeningInteraction && !ListeningMediaRecovery.IsRecoveryJob(x)).ToArray()
                : [resume];
            foreach (var item in resumeAll) Reopen(item);
            // The quiz job stays Failed until the vocabulary coordinator has rebuilt all quiz batches.
            // This prevents a second worker from consuming a partially regenerated package.
            await _unitOfWork.Repository<StoryAuthoringOperation>().AddAsync(new()
            {
                StoryId = storyId, StoryVersionId = version.Id, ActorUserId = userId, OperationId = operation,
                Kind = "learning-retry", RequestHash = hash, OperationResponseJson = JsonSerializer.Serialize(new { failed.Id })
            }, ct);
            return true;
        }, ct);
    }

    private void Reopen(StoryGenerationJob job)
    {
        job.Status = GenerationJobStatus.Pending; job.AttemptNo = 0; job.ErrorCode = null;
        job.LeaseExpiresAt = job.CompletedAt = job.NextAttemptAt = null;
        if (job.Operation == GenerationJobOperation.GenerateListeningInteraction)
        {
            var listening = ReadListeningState(job.GenerationMetadataJson);
            listening.ProviderCalls = listening.ValidationFailures = 0;
            listening.PreviousErrors = [];
            // A manual retry re-pins from the current prompt and source instead of replaying the rejected request.
            listening.PinnedRequest = null;
            listening.SourceFingerprint = string.Empty;
            job.GenerationMetadataJson = JsonSerializer.Serialize(listening, JsonOptions);
            job.MaxAttempts = 3;
        }
        _unitOfWork.Repository<StoryGenerationJob>().Update(job);
        RotateToken(job);
        _unitOfWork.Repository<StoryGenerationJob>().Update(job);
    }

    // Job thường của chuỗi nghe: hoàn tất sẽ tạo nốt các loại/tuổi còn thiếu và kiểm tra cả gói như lần tạo đầu.
    private async Task QueueMissingListeningAsync(StoryGenerationJob root, int versionId, int age,
        ListeningInteractionType type, CancellationToken ct)
    {
        var key = $"p3:{root.StoryId}:{versionId}:{OperationName(GenerationJobOperation.GenerateListeningInteraction)}:a{age}:{type}";
        var existing = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.StoryVersionId == versionId &&
            x.Operation == GenerationJobOperation.GenerateListeningInteraction && x.OperationKey == key, cancellationToken: ct);
        if (existing is null)
        {
            await EnsureNextJobAsync(root, versionId, new NextArtifact(GenerationJobOperation.GenerateListeningInteraction, type, age), ct);
            return;
        }
        // Job cùng khóa đã kết thúc nhưng bộ vẫn thiếu: mở lại thay vì bỏ qua âm thầm.
        _unitOfWork.Repository<StoryGenerationJob>().Update(existing);
        existing.Status = GenerationJobStatus.Pending; existing.Stage = JobStage.ContentArtifactPending;
        existing.AttemptNo = 0; existing.MaxAttempts = 3; existing.ErrorCode = existing.FallbackMessage = null;
        existing.LeaseExpiresAt = existing.CompletedAt = existing.NextAttemptAt = null;
        existing.GenerationMetadataJson = JsonSerializer.Serialize(new ListeningJobState { TargetAge = age }, JsonOptions);
        RotateToken(existing);
        _unitOfWork.Repository<StoryGenerationJob>().Update(existing);
    }
}
