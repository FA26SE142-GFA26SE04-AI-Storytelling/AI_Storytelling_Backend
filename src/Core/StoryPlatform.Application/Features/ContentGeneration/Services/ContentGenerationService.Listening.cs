using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using Microsoft.Extensions.Logging;

namespace StoryPlatform.Application.Features.ContentGeneration.Services;

/// <summary>Phase 4: sinh tương tác lúc nghe. Mỗi loại trong kế hoạch là một job; các job chạy song song sau Quiz.</summary>
public sealed partial class ContentGenerationService
{
    private static readonly StoryBlockParser ListeningBlockParser = new();

    private async Task ProcessListeningWithLeaseAsync(int jobId, string token, CancellationToken ct)
    {
        if (_leaseRenewer is null) { await ProcessListeningAsync(jobId, token, ct); return; }
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var renewalStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task RenewAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_jobLease.TotalSeconds / 3, 1, 60)), renewalStop.Token);
                    var retained = await _leaseRenewer.RenewAsync(jobId, token, _jobLease, renewalStop.Token);
                    renewalStop.Token.ThrowIfCancellationRequested();
                    if (!retained)
                    {
                        work.Cancel();
                        throw new InvalidOperationException("STALE_JOB_RESULT");
                    }
                }
            }
            catch (OperationCanceledException) when (renewalStop.IsCancellationRequested) { }
            catch { work.Cancel(); throw; }
        }
        var renewal = RenewAsync();
        try { await ProcessListeningAsync(jobId, token, work.Token, renewalStop.Cancel); }
        finally
        {
            renewalStop.Cancel();
            await renewal;
        }
    }

    private async Task ProcessListeningAsync(int jobId, string claimedToken, CancellationToken cancellationToken, Action? stopRenewal = null)
    {
        var state = await LoadArtifactStateAsync(jobId, GenerationJobOperation.GenerateListeningInteraction, cancellationToken);
        var type = state.Job.ListeningInteractionType ?? throw new InvalidOperationException("INVALID_PHASE3_HANDOFF");
        var versionId = state.Version.Id;
        if (!await _unitOfWork.Repository<StoryVocabulary>().ExistsAsync(x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId, cancellationToken) ||
            !await _unitOfWork.Repository<QuizItem>().ExistsAsync(x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId, cancellationToken))
            throw new InvalidOperationException("INVALID_PHASE3_HANDOFF");
        var receipt = ReadListeningState(state.Job.GenerationMetadataJson);
        // Job tạo trước khi có bộ theo tuổi chưa ghi TargetAge: lấy tuổi đầu tiên đã xây của nhóm (0 = không có, kế hoạch rỗng).
        var targetAge = receipt.TargetAge > 0 ? receipt.TargetAge
            : ListeningAgeSets.TargetAgesFor(ListeningInteractionGenerator.ToAgeBand(state.Context.AgeBand)).FirstOrDefault();
        var scope = ListeningInteractionGenerator.CreateScope(state.Version, state.Context, targetAge);
        // Job tạo khi loại này còn trong kế hoạch: nay truyện không đủ nhân vật thì bỏ qua, không gọi AI, để gói vẫn hoàn tất.
        var skipped = scope.Plan.Items.All(x => x.Type != type);
        if (skipped && (scope.Plan.Items.Count == 0 || !ListeningInteractionPlanner.BelongsToSet(scope.TargetAge, type)))
            throw new InvalidOperationException("INVALID_PHASE3_HANDOFF");
        IReadOnlyList<ListeningInteractionDraft> drafts = [];
        var metadata = new GenerationMetadataDto();
        Exception? rejected = null;
        if (!skipped && !await HasListeningTypeAsync(versionId, type, scope.TargetAge, cancellationToken))
        {
            if (receipt.PinnedRequest is null) receipt.MaximumValidationAttempts = _artifactMaxAttempts;
            try
            {
                (drafts, metadata) = await _listeningGenerator.GenerateAsync(scope, type, $"listening-job-{state.Job.Id}", cancellationToken,
                    receipt, (value, ct) => PersistListeningStateAsync(state, claimedToken, value, ct));
            }
            catch (InvalidOperationException ex) when (ListeningInteractionGenerator.IsValidationFailure(ex, type)) { rejected = ex; }
        }

        var recoveringMedia = ListeningMediaRecovery.IsRecoveryJob(state.Job);
        stopRenewal?.Invoke(); // Provider work is over; completion rotates the token and owns the short final transaction.
        await CompleteArtifactAsync(state, claimedToken, metadata, async () =>
        {
            if (!skipped && !await HasListeningTypeAsync(versionId, type, scope.TargetAge, cancellationToken))
            {
                if (rejected is null)
                    await _listeningGenerator.InsertAsync(versionId, drafts, cancellationToken, targetAge: scope.TargetAge);
                else
                    await LeaveOutListeningAsync(state, scope, type, rejected, cancellationToken);
            }
            // Job bù cho media không đổi bước của truyện; ListeningMediaRecovery tự nối tiếp.
            if (recoveringMedia) return new ArtifactOutcome([], PackageComplete: true);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return await ListeningOutcomeAsync(state, scope, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// AI viết không đạt một loại thì bỏ riêng loại đó để truyện đi tiếp; bước duyệt hiện loại này là đã bỏ và cho khôi phục.
    /// Loại cuối cùng của một tuổi thì không bỏ: lỗi được báo như trước, vì bộ nghe rỗng không dùng được.
    /// </summary>
    private async Task LeaveOutListeningAsync(ArtifactState state, ListeningScope scope, ListeningInteractionType type, Exception rejected, CancellationToken cancellationToken)
    {
        var left = await ListeningSkips.LoadAsync(_unitOfWork, state.Version.Id, cancellationToken);
        if (scope.Plan.Items.All(x => x.Type == type || left.Contains((scope.TargetAge, x.Type))))
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(rejected);
        var story = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(x => x.Id == state.Job.StoryId, cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("STORY_NOT_FOUND");
        await ListeningSkips.SkipAsync(_unitOfWork, _listeningGenerator, story.Id, state.Version.Id, state.Job.RequestedByUserId ?? story.AuthorUserId,
            scope.TargetAge, type, cancellationToken, bySystem: true);
        _logger.LogWarning("Listening type left out after validation failures JobId={JobId} StoryId={StoryId} VersionId={VersionId} Type={Type} TargetAge={TargetAge} ValidationCode={ValidationCode}",
            state.Job.Id, story.Id, state.Version.Id, type, scope.TargetAge, rejected.Data["ValidationCode"] as string);
    }

    private static ListeningJobState ReadListeningState(string? json) => string.IsNullOrWhiteSpace(json)
        ? new() : JsonSerializer.Deserialize<ListeningJobState>(json, JsonOptions) ?? throw new InvalidOperationException("LISTENING_SNAPSHOT_INVALID");

    private Task<bool> PersistListeningStateAsync(ArtifactState state, string token, ListeningJobState value, CancellationToken ct) =>
        InStoryTransactionAsync(state.Job.StoryId, async () =>
        {
            var job = await RequireClaimedJobAsync(state.Job.Id, token, ct);
            var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == state.Version.Id && x.IsCurrent, cancellationToken: ct);
            if (version is null || ListeningJobState.Fingerprint(ListeningInteractionGenerator.CreateScope(version, state.Context, value.TargetAge)) != value.SourceFingerprint)
                throw new InvalidOperationException("LISTENING_SOURCE_STALE");
            if (value.PinnedRequest?.Snapshot is { } snapshot && job.PromptCatalogVersionId is int catalogId)
                value.PinnedRequest = value.PinnedRequest with { Snapshot = snapshot with { PromptCatalogVersionId = catalogId } };
            job.GenerationMetadataJson = JsonSerializer.Serialize(value, JsonOptions);
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            return true;
        }, ct);

    private async Task<bool> DeferListeningAsync(StoryGenerationJob observed, string token, Exception error, CancellationToken ct)
    {
        if (observed.Operation != GenerationJobOperation.GenerateListeningInteraction) return false;
        var transient = error is TimeoutException or TaskCanceledException || error is HttpRequestException { StatusCode: null } ||
            error is AIServiceRequestException ai && ai.ErrorCode != "AI_OUTPUT_TRUNCATED" && ai.StatusCode != 501 &&
            (ai.StatusCode is 408 or 429 || ai.StatusCode >= 500 && ai.ErrorCode != "AI_OUTPUT_INVALID");
        if (!transient) return false;
        return await InStoryTransactionAsync(observed.StoryId, async () =>
        {
            var job = await RequireClaimedJobAsync(observed.Id, token, ct);
            var state = ReadListeningState(job.GenerationMetadataJson);
            if (job.AttemptNo >= Math.Max(3, job.MaxAttempts) || state.ProviderCalls >= 3) return false;
            var rateLimited = error is AIServiceRequestException { StatusCode: 429 };
            var hint = (error as AIServiceRequestException)?.RetryAfter;
            var delay = hint is { } duration && duration > TimeSpan.Zero ? duration.TotalSeconds :
                rateLimited ? 60 : 2 * Math.Pow(2, Math.Min(job.AttemptNo, 5)) + Random.Shared.NextDouble();
            job.Status = GenerationJobStatus.Pending;
            job.Stage = JobStage.ContentArtifactPending;
            job.ErrorCode = rateLimited ? "LISTENING_PROVIDER_RATE_LIMITED" : "LISTENING_PROVIDER_UNAVAILABLE";
            job.NextAttemptAt = DateTime.UtcNow.AddSeconds(Math.Clamp(delay, 1, 86400));
            job.LeaseExpiresAt = null;
            job.MaxAttempts = Math.Max(3, job.MaxAttempts);
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            RotateToken(job);
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            return true;
        }, ct);
    }

    private Task<bool> HasListeningTypeAsync(int versionId, ListeningInteractionType type, int targetAge, CancellationToken cancellationToken) =>
        _unitOfWork.Repository<ListeningInteraction>().ExistsAsync(
            x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId && x.Type == type && x.TargetAge == targetAge && !x.IsDeleted, cancellationToken);

    /// <summary>Mọi loại tương tác truyện phải có, theo thứ tự tuổi rồi thứ tự kế hoạch.</summary>
    private static IReadOnlyList<NextArtifact> ListeningArtifacts(ArtifactState state)
    {
        var blocks = ListeningBlockParser.Parse(state.Version.Content!);
        return ListeningAgeSets.RequiredAgesFor(ListeningInteractionGenerator.ToAgeBand(state.Context.AgeBand), state.ListeningTargetAge)
            .SelectMany(age => ListeningInteractionPlanner.Create(age, blocks).Items
                .Select(item => new NextArtifact(GenerationJobOperation.GenerateListeningInteraction, item.Type, age)))
            .ToArray();
    }

    /// <summary>
    /// Các loại chạy song song nên không có "loại cuối" cố định. Dưới khóa truyện, loại nào lưu xong sau cùng thì chốt gói;
    /// loại còn thiếu mà chưa có job (chuỗi cũ tạo từng job một) được tạo nốt.
    /// </summary>
    private async Task<ArtifactOutcome> ListeningOutcomeAsync(ArtifactState state, ListeningScope scope, CancellationToken cancellationToken)
    {
        var versionId = state.Version.Id;
        var saved = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: cancellationToken);
        var skippedTypes = await ListeningSkips.LoadAsync(_unitOfWork, versionId, cancellationToken);
        var missing = ListeningArtifacts(state).Where(x => !ListeningAgeSets.HasType(saved, x.TargetAge!.Value, x.ListeningType!.Value) &&
            !skippedTypes.Contains((x.TargetAge.Value, x.ListeningType.Value))).ToArray();
        // Vùng neo của các loại trong một tuổi không chồng nhau; vẫn kiểm lại cả bộ ngay khi tuổi đó đủ loại.
        if (missing.All(x => x.TargetAge != scope.TargetAge) &&
            !(await _listeningGenerator.InspectAsync(scope, cancellationToken)).Valid)
            throw new InvalidOperationException("LISTENING_PACKAGE_INVALID");
        // Còn job khác đang chờ/chạy thì chưa chốt: job đó chốt sau, tránh kéo truyện đã duyệt về lại bước duyệt.
        return new(missing, missing.Length == 0 && !await HasOtherActiveListeningAsync(state.Job.Id, versionId, cancellationToken));
    }

    private Task<bool> HasOtherActiveListeningAsync(int jobId, int versionId, CancellationToken cancellationToken) =>
        _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(x => x.Id != jobId && x.StoryVersionId == versionId && !x.IsDeleted &&
            x.ParentStoryPackageId == null && x.Operation == GenerationJobOperation.GenerateListeningInteraction &&
            (x.Status == GenerationJobStatus.Pending || x.Status == GenerationJobStatus.Processing), cancellationToken);

    /// <summary>Loại này xong sau cùng nhưng có loại khác đã lỗi: trả chỗ tạo truyện của tài khoản, như khi job lỗi là job cuối.</summary>
    private async Task SettleFailedListeningAsync(StoryGenerationJob completed, int versionId, CancellationToken cancellationToken)
    {
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (await HasOtherActiveListeningAsync(completed.Id, versionId, cancellationToken)) return;
        var failed = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted &&
                x.ParentStoryPackageId == null && x.Operation == GenerationJobOperation.GenerateListeningInteraction &&
                x.Status == GenerationJobStatus.Failed, cancellationToken: cancellationToken))
            .OrderByDescending(x => x.Id).FirstOrDefault();
        var story = failed is null ? null : await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(
            x => x.Id == completed.StoryId, cancellationToken: cancellationToken);
        if (story is not null)
            await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, cancellationToken, failed!.Id);
    }

    private static string ListeningJobsState(IReadOnlyCollection<StoryGenerationJob> jobs)
    {
        if (jobs.Count == 0) return "not_started";
        GenerationJobStatus[] priority = [GenerationJobStatus.Processing, GenerationJobStatus.Pending, GenerationJobStatus.Failed];
        foreach (var status in priority)
            if (jobs.Any(x => x.Status == status)) return status.ToString().ToLowerInvariant();
        return jobs.OrderByDescending(x => x.Id).First().Status.ToString().ToLowerInvariant();
    }
}
