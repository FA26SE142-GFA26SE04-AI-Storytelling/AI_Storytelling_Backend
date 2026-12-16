using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AiActivity.Services;
using StoryPlatform.Application.Features.GenerationFailures;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class OutlineJobFailureFinalizer : IOutlineJobFailureFinalizer
{
    private const string HardBlockCode = "MODERATION_HARD_BLOCK";

    private readonly IServiceScopeFactory _scopeFactory;

    public OutlineJobFailureFinalizer(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public Task MarkFailedAsync(
        int jobId,
        string expectedConcurrencyToken,
        string errorCode,
        CancellationToken cancellationToken = default) =>
        MarkFailedAsync(jobId, expectedConcurrencyToken, GenerationFailure.FromCode(errorCode), cancellationToken);

    public async Task MarkFailedAsync(
        int jobId,
        string expectedConcurrencyToken,
        GenerationFailure failure,
        CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetService<IUnitOfWork>();
        if (unitOfWork is null)
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var job = await context.StoryGenerationJobs.FirstOrDefaultAsync(
                item => item.Id == jobId &&
                        item.Status == GenerationJobStatus.Processing &&
                        item.ConcurrencyToken == expectedConcurrencyToken,
                cancellationToken);
            if (job is null) return;
            job.Status = GenerationJobStatus.Failed;
            job.Stage = JobStage.OutlineFailed;
            job.ErrorCode = failure.ErrorCode;
            job.FailureSource = failure.Source;
            job.FailureCategories = failure.StoredCategories();
            job.FallbackMessage = "Không thể tạo outline an toàn. Vui lòng thử lại hoặc điều chỉnh input.";
            job.CompletedAt = DateTime.UtcNow;
            job.LeaseExpiresAt = null;
            job.ConcurrencyToken = Guid.NewGuid().ToString("N");
            await context.SaveChangesAsync(cancellationToken);
            return;
        }

        var jobInfo = await unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
            item => item.Id == jobId &&
                    item.Status == GenerationJobStatus.Processing &&
                    item.ConcurrencyToken == expectedConcurrencyToken,
            cancellationToken: cancellationToken);
        if (jobInfo is null) return;
        var storyInfo = await unitOfWork.Repository<Story>().FirstOrDefaultAsync(
            s => s.Id == jobInfo.StoryId,
            cancellationToken: cancellationToken);
        if (storyInfo is null) return;

        var aiActivity = scope.ServiceProvider.GetService<IAccountAiActivityService>()
            ?? new AccountAiActivityService(unitOfWork);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await unitOfWork.AcquireAccountAiActivityLockAsync(storyInfo.AuthorUserId, cancellationToken);
            await unitOfWork.AcquireTransactionLockAsync(jobInfo.StoryId, cancellationToken);

            var job = await unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.Id == jobId &&
                        item.Status == GenerationJobStatus.Processing &&
                        item.ConcurrencyToken == expectedConcurrencyToken,
                cancellationToken: cancellationToken);
            if (job is null)
            {
                await unitOfWork.CommitTransactionAsync(cancellationToken);
                return;
            }

            unitOfWork.Repository<StoryGenerationJob>().Update(job); // Preserve the observed concurrency token.
            job.Status = GenerationJobStatus.Failed;
            job.Stage = JobStage.OutlineFailed;
            job.ErrorCode = failure.ErrorCode;
            job.FailureSource = failure.Source;
            job.FailureCategories = failure.StoredCategories();
            job.FallbackMessage = "Không thể tạo outline an toàn. Vui lòng thử lại hoặc điều chỉnh input.";
            job.CompletedAt = DateTime.UtcNow;
            job.LeaseExpiresAt = null;
            job.ConcurrencyToken = Guid.NewGuid().ToString("N");
            unitOfWork.Repository<StoryGenerationJob>().Update(job);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            if (failure.Source != GenerationFailureSource.User)
                await TokenQuotaService.ExcludeJobTokensFromBudgetAsync(unitOfWork, job.Id, cancellationToken);
            if (job.Operation == GenerationJobOperation.GenerateOutline)
            {
                if (failure is { ErrorCode: HardBlockCode, Source: GenerationFailureSource.User })
                {
                    // Dàn ý ban đầu bị chặn vì chính yêu cầu của người dùng: không thử lại với yêu cầu cũ được, trừ lượt ngay.
                    await TokenQuotaService.ChargeStoryCreditAsync(unitOfWork, job.StoryId, cancellationToken);
                }
                else if (!await TokenQuotaService.HasBudgetedHoldAsync(unitOfWork, job.StoryId, cancellationToken))
                {
                    // Lượt cũ (không có ngân sách token): trả lượt như trước. Lượt có ngân sách thì giữ cho các lần thử lại.
                    await TokenQuotaService.ReleaseStoryCreditAsync(unitOfWork, job.StoryId, cancellationToken,
                        extendExpired: failure.Source != GenerationFailureSource.User);
                }
            }
            await aiActivity.ReconcileStoryAiActivityAsync(storyInfo.AuthorUserId, jobInfo.StoryId, cancellationToken, failedJobId: job.Id);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }
}
