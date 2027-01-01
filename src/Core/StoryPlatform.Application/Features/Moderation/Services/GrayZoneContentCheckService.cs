using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AiActivity.Services;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

public sealed record GrayZoneCheckFindingDto(
    string Kind,
    string Name,
    string CriterionCode,
    string Reason,
    string? EvidenceQuote = null,
    string? ContextNote = null,
    int? StartOffset = null,
    int? EndOffset = null);

public sealed record GrayZoneContentCheckDto(int StoryVersionId, string Status, bool WaitingForModeration)
{
    /// <summary>Trạng thái khi AI không trả được kết quả, chỉ dùng cho nơi gọi chấp nhận trường hợp đó.</summary>
    public const string Unavailable = "Unavailable";
    [System.Text.Json.Serialization.JsonIgnore] public Exception? Failure { get; init; }
    public decimal? RiskScore { get; init; }
    public IReadOnlyList<GrayZoneCheckFindingDto> Findings { get; init; } = [];
}

public sealed class GrayZoneContentCheckService(IUnitOfWork uow, IGrayZoneEvaluator evaluator,
    GrayZoneWorkflowService workflow, IChildProfileAccessGuard supervision,
    IAccountAiActivityService? aiActivity = null,
    ILogger<GrayZoneContentCheckService>? logger = null)
{
    private readonly IAccountAiActivityService _aiActivity = aiActivity ?? new AccountAiActivityService(uow);
    public bool IsConfigured => evaluator.IsConfigured;

    /// <param name="isAdvisoryFailure">Lỗi của AI được trả về dưới dạng kết quả "Unavailable" thay vì ném ra; lỗi khác vẫn ném.</param>
    public async Task<GrayZoneContentCheckDto> CheckAsync(int userId, int storyId, int versionId, CancellationToken ct,
        Func<Exception, bool>? isAdvisoryFailure = null)
    {
        var user = await uow.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Story", storyId);
        if (user is null || user.IsDeleted || user.Status != AccountStatus.Active || user.LockedUntil > DateTime.UtcNow
            || story.Scope == StoryScope.Creator && (!StoryPlatform.Application.Common.CommunityAuthorAccess.IsActiveAuthor(user, DateTime.UtcNow) || story.AuthorUserId != userId))
            throw new ForbiddenException("AUTHORING_ACCESS_REQUIRED");
        StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        if (story.Scope == StoryScope.Creator && (story.IsPublished
            || await uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == storyId && !x.IsDeleted
                // Reports retain the snapshot they were filed against. A report on an older
                // version must not freeze safety checks for a new editable revision.
                && (x.ItemType != ModerationItemType.ContentReport || x.StoryVersionId == null || x.StoryVersionId == versionId)
                && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct)))
            throw new ConflictException("MODERATION_SOURCE_LOCKED");
        var blocked = new List<string>();
        if (story.Scope == StoryScope.Parent)
        {
            if (!story.ChildProfileId.HasValue) throw new ConflictException("CHILD_CONTEXT_REQUIRED");
            await supervision.EnsureOwnerAsync(story.ChildProfileId.Value, userId, ct);
            if (await uow.Repository<ParentStoryOperation>().ExistsAsync(x => x.StoryId == storyId
                && x.Kind == "FamilyConfirmation" && !x.IsDeleted && x.RevokedAt == null, ct))
                throw new ConflictException("PARENT_STORY_FINALIZED");
            var policy = await uow.Repository<SafetyPolicy>().FirstOrDefaultAsync(x => x.ChildProfileId == story.ChildProfileId, cancellationToken: ct)
                ?? throw new ConflictException("SAFETY_POLICY_REQUIRED");
            if (!policy.ConsentRecorded || !policy.ConsentRecordedAt.HasValue || policy.ConsentPolicyVersion <= 0)
                throw new ForbiddenException("CONSENT_REQUIRED");
            if (ConsentPolicy.IsOutdated(policy.ConsentPolicyVersion)) throw new ForbiddenException("CONSENT_OUTDATED");
            var rules = await uow.Repository<SafetyPolicyCategory>().FindAsync(x => x.SafetyPolicyId == policy.Id && x.Rule == PolicyRule.Blocked, cancellationToken: ct);
            // List.Contains remains an EF-translatable call; array.Contains can bind to ReadOnlySpan in C# 14.
            var ids = rules.Select(x => x.ContentCategoryId).ToList();
            var categories = await uow.Repository<ContentCategory>().FindAsync(x => x.IsActive && ids.Contains(x.Id), cancellationToken: ct);
            blocked.AddRange(categories.SelectMany(x => new[] { x.Code, x.DisplayName }));
        }
        var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == versionId && x.StoryId == storyId && x.IsCurrent, cancellationToken: ct)
            ?? throw new ConflictException("CURRENT_SAVED_VERSION_REQUIRED");
        if (await GrayZoneGate.HasModeratorBlockAsync(uow, story, version, ct))
            throw new ConflictException("SAFETY_MODERATION_REQUIRED");
        if (!evaluator.IsConfigured) throw new ConflictException("MODERATION_NOT_CONFIGURED");
        if (story.Scope == StoryScope.Creator && version.Moderation.ReviewStatus != VersionReviewStatus.None)
            throw new ConflictException("MODERATION_SOURCE_LOCKED");
        var validity = new CreatorSafetyCheckService(uow, evaluator);
        var prior = CreatorSafetyCheckService.Read(version);
        var phase = prior?.Phase == "phase3" ? "phase3" : "phase1";
        var parts = GrayZoneEvaluator.TextParts(version.Title ?? "", version.Content ?? "");
        if (phase == "phase3") parts = parts.Concat(GrayZoneEvaluator.LessonParts(version.Lesson, version.LessonMessage)).ToArray();
        var scan = story.Scope == StoryScope.Creator ? await validity.BuildScanAsync(story, version, ct)
            : new GrayZoneScan(phase, story.AgeBand, story.Language, parts, blocked) { ReadingLevel = story.ReadingLevel };
        var current = prior is not null && (story.Scope == StoryScope.Creator
            ? await validity.IsCurrentAsync(story, version, scan, prior, ct)
            : prior.Fingerprint == GrayZoneEvaluator.Fingerprint(scan) && await evaluator.CanReuseAsync(prior, ct));
        if (current && story.Scope == StoryScope.Creator)
            return ToDto(versionId, prior!, false);

        GrayZoneAssessment assessment;
        if (current)
        {
            assessment = prior!;
        }
        else
        {
            var checkToken = Guid.NewGuid().ToString("N");
            var checkJob = new StoryGenerationJob
            {
                StoryId = storyId,
                StoryVersionId = versionId,
                RequestedByUserId = userId,
                Operation = GenerationJobOperation.GrayZoneCheck,
                Stage = JobStage.ContentReview,
                Status = GenerationJobStatus.Processing,
                ConcurrencyToken = checkToken,
                LeaseExpiresAt = DateTime.UtcNow.Add(GrayZoneCheckRecoveryService.ExecutionTimeout),
                StartedAt = DateTime.UtcNow,
                MaxAttempts = 1
            };

            await uow.BeginTransactionAsync(ct);
            try
            {
                await uow.AcquireAccountAiActivityLockAsync(story.AuthorUserId, ct);
                await uow.AcquireTransactionLockAsync(storyId, ct);
                // Kiểm tra truyện phụ huynh tự viết không phải là làm truyện AI nên không chiếm suất.
                if (!ParentStoryContext.IsEditorStory(story))
                    await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.TaskOnly, ct);
                checkJob.StartedAt = DateTime.UtcNow;
                checkJob.LeaseExpiresAt = checkJob.StartedAt.Add(GrayZoneCheckRecoveryService.ExecutionTimeout);
                await RetireFinishedChecksAsync(storyId, versionId, ct);
                await uow.Repository<StoryGenerationJob>().AddAsync(checkJob, ct);
                await uow.CommitTransactionAsync(ct);
            }
            catch
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }

            var succeeded = false;
            var ownsResult = false;
            Exception? failure = null;
            assessment = null!;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var remaining = checkJob.LeaseExpiresAt!.Value - DateTime.UtcNow;
            deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                assessment = await evaluator.EvaluateAsync(scan, deadline.Token).WaitAsync(deadline.Token);
                succeeded = true;
            }
            catch (Exception ex) when (isAdvisoryFailure?.Invoke(ex) == true)
            {
                failure = ex;
            }
            finally
            {
                await uow.BeginTransactionAsync(CancellationToken.None);
                try
                {
                    await uow.AcquireAccountAiActivityLockAsync(story.AuthorUserId, CancellationToken.None);
                    await uow.AcquireTransactionLockAsync(storyId, CancellationToken.None);
                    var trackedJob = await uow.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                        x => x.Id == checkJob.Id &&
                             x.ConcurrencyToken == checkToken &&
                             x.Status == GenerationJobStatus.Processing &&
                             (!succeeded || x.LeaseExpiresAt > DateTime.UtcNow),
                        cancellationToken: CancellationToken.None);
                    if (trackedJob is not null)
                    {
                        ownsResult = true;
                        uow.Repository<StoryGenerationJob>().Update(trackedJob);
                        trackedJob.Status = succeeded ? GenerationJobStatus.Completed : GenerationJobStatus.Failed;
                        trackedJob.CompletedAt = DateTime.UtcNow;
                        trackedJob.LeaseExpiresAt = null;
                        trackedJob.ConcurrencyToken = Guid.NewGuid().ToString("N");
                        uow.Repository<StoryGenerationJob>().Update(trackedJob);
                        await uow.SaveChangesAsync(CancellationToken.None);
                    }
                    await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, storyId, CancellationToken.None);
                    await uow.CommitTransactionAsync(CancellationToken.None);
                }
                catch (Exception cleanupEx)
                {
                    await uow.RollbackTransactionAsync(CancellationToken.None);
                    logger?.LogWarning(
                        "GrayZone check cleanup failed StoryId={StoryId} JobId={JobId} Succeeded={Succeeded} ErrorType={ErrorType}",
                        storyId, checkJob.Id, succeeded, cleanupEx.GetType().Name);
                    if (succeeded)
                    {
                        throw;
                    }
                }
            }
            if (failure is not null)
                return new(versionId, GrayZoneContentCheckDto.Unavailable, false) { Failure = failure };
            if (!ownsResult) throw new ConflictException("STALE_JOB_RESULT");
        }

        assessment = assessment with { AudienceRevision = story.AudienceRevision };
        var waiting = await workflow.RecordAsync(storyId, versionId, null, assessment, true, ct);
        return ToDto(versionId, assessment, waiting);
    }

    /// <summary>
    /// Mỗi phiên bản truyện chỉ có một lượt kiểm tra chưa xoá (unique index theo Operation và StoryVersionId),
    /// nên lượt đã kết thúc phải nhường chỗ thì mới kiểm tra lại được. Xoá mềm để giữ lịch sử.
    /// </summary>
    private async Task RetireFinishedChecksAsync(int storyId, int versionId, CancellationToken ct)
    {
        var finished = await uow.Repository<StoryGenerationJob>().FindAsync(x => x.StoryId == storyId && x.StoryVersionId == versionId
            && x.Operation == GenerationJobOperation.GrayZoneCheck && !x.IsDeleted
            && (x.Status == GenerationJobStatus.Failed || x.Status == GenerationJobStatus.Completed || x.Status == GenerationJobStatus.Cancelled),
            cancellationToken: ct);
        if (finished.Count == 0) return;
        foreach (var job in finished)
        {
            uow.Repository<StoryGenerationJob>().Update(job);
            job.IsDeleted = true;
        }
        await uow.SaveChangesAsync(ct);
    }

    private static GrayZoneContentCheckDto ToDto(int versionId, GrayZoneAssessment assessment, bool waiting) =>
        new(versionId, assessment.Zone.ToString(), waiting)
        {
            RiskScore = assessment.RiskScore,
            Findings = assessment.Findings.Select(f => new GrayZoneCheckFindingDto(
                f.Kind,
                f.Name,
                f.Category,
                f.Reason,
                f.EvidenceQuote,
                f.ContextNote,
                f.StartOffset,
                f.EndOffset)).ToArray()
        };
}
