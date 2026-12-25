using StoryPlatform.Application.Features.ParentAuthoring;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;

namespace StoryPlatform.Application.Features.Moderation.Services;

public sealed record GrayZoneCheckpoint(int? JobId, string Fingerprint, bool QualityPassed);
public sealed record GrayZoneDecisionRequest(string Decision, string Reason, int RowVersion);
public sealed record GrayZoneReviewDto(int ItemId, int StoryVersionId, int VersionNo, string Title,
    string Content, string AgeBand, int? ReadingLevel, string? Flags, int RowVersion);

/// <summary>Uses existing version/item jsonb columns. Never starts generation or calls a provider under a lock.</summary>
public sealed class GrayZoneWorkflowService(IUnitOfWork uow, IAuditLogWriter audit, INotificationService? notifications = null,
    IAccessPolicy? accessPolicy = null, IRealtimeActivityPublisher? activityPublisher = null,
    ISystemSettingsProvider? settings = null)
{
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];

    public static GrayZoneAssessment? ReadAssessment(StoryVersion version)
    {
        try
        {
            var root = PublicReviewState.ParseOrNew(version.Moderation.GrayZoneFlags);
            return root["assessment"]?.Deserialize<GrayZoneAssessment>(Json);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { return null; }
    }

    public async Task<bool> RecordAsync(int storyId, int versionId, int? jobId, GrayZoneAssessment assessment,
        bool qualityPassed, CancellationToken ct, string? jobToken = null, bool finalCandidate = true)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId, cancellationToken: ct)
                ?? throw new NotFoundException("Story", storyId);
            var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == versionId && x.StoryId == storyId, cancellationToken: ct)
                ?? throw new NotFoundException("StoryVersion", versionId);
            if (assessment.AgeBand is not null && assessment.AgeBand != story.AgeBand
                || assessment.Language is not null && assessment.Language != story.Language
                || assessment.AudienceRevision.HasValue && assessment.AudienceRevision != story.AudienceRevision)
                throw new ConflictException("MODERATION_CONTEXT_CHANGED");
            if (story.IsDeleted || story.Status == StoryStatus.Rejected || story.IsPublished
                || version.Moderation.ReviewStatus != VersionReviewStatus.None)
                throw new ConflictException("MODERATION_SOURCE_LOCKED");
            if (await GrayZoneGate.HasModeratorBlockAsync(uow, story, version, ct))
                throw new ConflictException("SAFETY_MODERATION_REQUIRED");
            if (story.Scope == StoryScope.Parent && !jobId.HasValue && await uow.Repository<ParentStoryOperation>().ExistsAsync(
                x => x.StoryId == storyId && x.Kind == "FamilyConfirmation" && !x.IsDeleted && x.RevokedAt == null, ct))
                throw new ConflictException("PARENT_STORY_FINALIZED");
            StoryGenerationJob? job = null;
            if (jobId.HasValue)
            {
                job = await uow.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.Id == jobId.Value, cancellationToken: ct);
                if (job is null || job.StoryId != storyId || job.StoryVersionId != versionId || job.Status != GenerationJobStatus.Processing
                    || jobToken is not null && job.ConcurrencyToken != jobToken
                    || !await uow.Repository<StoryVersion>().ExistsAsync(x => x.Id == job.BaseStoryVersionId && x.IsCurrent, ct))
                    throw new ConflictException("MODERATION_SOURCE_CHANGED");
                uow.Repository<StoryGenerationJob>().Update(job);
            }
            else if (!version.IsCurrent) throw new ConflictException("MODERATION_SOURCE_CHANGED");

            // Gray-zone chỉ là cảnh báo tham khảo: mục GrayZoneStory cũ còn mở không được chặn việc quét lại.
            var prior = ReadAssessment(version);
            var cleared = version.Moderation.GrayZoneCleared && prior?.Fingerprint == assessment.Fingerprint
                && prior.PolicyVersion == assessment.PolicyVersion && prior.Provider == assessment.Provider
                && prior.Model == assessment.Model && prior.RiskScore == assessment.RiskScore;
            version.Moderation.ModerationZone = assessment.Zone;
            if (!cleared)
            {
                version.Moderation.GrayZoneCleared = false;
                version.Moderation.GrayZoneClearedAt = null;
                version.Moderation.GrayZoneClearedByUserId = null;
            }
            assessment = assessment with { AudienceRevision = story.AudienceRevision };
            version.Moderation.GrayZoneFlags = JsonSerializer.Serialize(new
            {
                assessment,
                flags = assessment.Zone == ModerationZone.GrayZone ? assessment.Findings.Select((f, i) => new
                {
                    id = $"{assessment.Fingerprint[..16]}:{i}",
                    kind = f.Kind,
                    name = f.Name,
                    reason = f.Reason,
                    category = f.Category,
                    evidenceQuote = f.EvidenceQuote,
                    contextNote = f.ContextNote,
                    startOffset = f.StartOffset,
                    endOffset = f.EndOffset
                }).ToArray() : []
            }, Json);
            uow.Repository<StoryVersion>().Update(version);
            if (assessment.Zone == ModerationZone.GrayZone)
            {
                story.EverGrayZone = true;
                uow.Repository<Story>().Update(story);
            }
            if (story.Scope == StoryScope.Parent && !jobId.HasValue)
            {
                var openReviews = await uow.Repository<ModerationItem>().FindAsync(x =>
                    x.StoryId == storyId && x.StoryVersionId == versionId && !x.IsDeleted
                    && x.ItemType == ModerationItemType.GrayZoneStory && x.ParentStoryPackageId == null
                    && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed),
                    cancellationToken: ct);
                var closedLegacyReview = false;
                foreach (var review in openReviews)
                {
                    var checkpoint = TryReadCheckpoint(review.Flags);
                    if (checkpoint?.JobId is null && IsObsoleteStoryReview(version, checkpoint))
                    {
                        CloseStoryReview(review);
                        closedLegacyReview |= checkpoint is null;
                    }
                }
                if (closedLegacyReview)
                {
                    await uow.SaveChangesAsync(ct);
                    await CancelUnreviewableContentJobsAsync(storyId, versionId, ct);
                }
            }
            await uow.CommitTransactionAsync(ct);
            return false;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    private async Task<ModerationItem> RequireClaimAsync(int userId, int id, CancellationToken ct)
    {
        await (accessPolicy ?? AccessPolicy.Default(uow)).EnsureAsync(
            userId, Permissions.Review.GrayZone, mode: AccessMode.Read, deniedMessage: "MODERATOR_REQUIRED", cancellationToken: ct);
        var item = await uow.Repository<ModerationItem>().FirstOrDefaultAsync(x => x.Id == id, cancellationToken: ct)
            ?? throw new NotFoundException("ModerationItem", id);
        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, ct);
        if (item.ItemType != ModerationItemType.GrayZoneStory || item.Status != ModerationItemStatus.Claimed
            || item.ClaimedByUserId != userId || ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow)
            || item.CreatedByUserId == userId) throw new ForbiddenException("VALID_MODERATION_CLAIM_REQUIRED");
        return item;
    }

    public async Task<GrayZoneReviewDto> GetAsync(int userId, int id, CancellationToken ct)
    {
        var item = await RequireClaimAsync(userId, id, ct);
        if (item.ParentStoryPackageId.HasValue) return await ParentPackageModeration.ReviewAsync(uow, item, ct);
        var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == item.StoryVersionId && x.StoryId == item.StoryId, cancellationToken: ct)
            ?? throw new NotFoundException("StoryVersion", item.StoryVersionId ?? 0);
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == item.StoryId, cancellationToken: ct)
            ?? throw new NotFoundException("Story", item.StoryId ?? 0);
        await audit.LogAsync(userId, "GrayZoneReviewOpened", nameof(ModerationItem), id, null, new { versionId = version.Id }, ct);
        // Do not expose the assessment score, checkpoint or child identity in the package.
        var flags = PublicReviewState.ParseVersionFlags(version.Moderation.GrayZoneFlags)
            .Select(x => new
            {
                x.Id,
                x.Kind,
                x.Name,
                CriterionCode = x.Category,
                Reason = GrayZoneEvaluator.Redact(x.Reason ?? ""),
                EvidenceQuote = GrayZoneEvaluator.Redact(x.EvidenceQuote ?? ""),
                ContextNote = GrayZoneEvaluator.Redact(x.ContextNote ?? ""),
                x.StartOffset,
                x.EndOffset
            });
        var numbers = await PublicVersionNumbers.LoadAsync(uow, [story.Id], ct);
        return new(id, version.Id, numbers.GetValueOrDefault(version.Id, version.VersionNo), GrayZoneEvaluator.Redact(version.Title ?? ""),
            GrayZoneEvaluator.Redact(version.Content ?? ""), story.AgeBand, story.ReadingLevel,
            JsonSerializer.Serialize(flags, Json), item.RowVersion);
    }

    public async Task DecideAsync(int userId, int id, GrayZoneDecisionRequest request, CancellationToken ct)
    {
        if (request.Decision is not ("Clear" or "Block") || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 2000)
            throw new BadRequestException("GRAY_ZONE_DECISION_INVALID");
        var initial = await RequireClaimAsync(userId, id, ct);
        var clearAction = request.Decision == "Clear" ? "cleared" : "blocked";
        int? authorUserId = null;
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(initial.StoryId!.Value, ct);
            var item = await RequireClaimAsync(userId, id, ct);
            authorUserId = item.CreatedByUserId;
            // Attach the original concurrency value before incrementing a detached read.
            uow.Repository<ModerationItem>().Update(item);
            if (item.RowVersion != request.RowVersion) throw new ConflictException("STALE_MODERATION_ITEM");
            if (item.ParentStoryPackageId.HasValue)
            {
                await ParentPackageModeration.DecideAsync(uow, item, request.Decision == "Clear", userId, request.Reason.Trim(), ct);
                await audit.LogAsync(userId, "ParentPackageGrayZone" + request.Decision, nameof(ModerationItem), id, null,
                    new { item.ParentStoryPackageId, reason = request.Reason.Trim() }, ct);
                await uow.SaveChangesAsync(ct); await uow.CommitTransactionAsync(ct);
                await PublishDecisionAsync();
                return;
            }
            var checkpoint = TryReadCheckpoint(item.Flags);
            var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == item.StoryId, cancellationToken: ct);
            var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == item.StoryVersionId, cancellationToken: ct);
            if (story is null || story.IsDeleted || story.Scope != StoryScope.Parent || story.Status == StoryStatus.Rejected
                || version is null || version.StoryId != story.Id || version.IsDeleted
                || await GrayZoneGate.IsBlockedAsync(uow, story, version, ct))
                throw new ConflictException("MODERATION_SOURCE_CHANGED");
            var (assessment, hasAssessmentOrCorrupted) = ReadAssessmentForDecision(version);
            if (checkpoint is null)
            {
                // Chỉ cho phép fallback hồ sơ legacy hợp lệ chưa từng dùng schema GrayZoneAssessment mới.
                if (hasAssessmentOrCorrupted)
                    throw new ConflictException("MODERATION_CHECKPOINT_MISSING");
                if (!version.IsCurrent || version.Moderation.ModerationZone != ModerationZone.GrayZone)
                    throw new ConflictException("MODERATION_SOURCE_CHANGED");
            }
            else if (assessment?.Fingerprint != checkpoint.Fingerprint)
            {
                throw new ConflictException("MODERATION_SOURCE_CHANGED");
            }
            authorUserId ??= story.AuthorUserId;
            StoryGenerationJob? job = null;
            if (checkpoint?.JobId is int jobId)
            {
                job = await uow.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.Id == jobId, cancellationToken: ct);
                if (job is null || job.Status != GenerationJobStatus.WaitingForModeration || job.StoryVersionId != version.Id
                    || !await uow.Repository<StoryVersion>().ExistsAsync(x => x.Id == job.BaseStoryVersionId && x.IsCurrent, ct))
                    throw new ConflictException("MODERATION_SOURCE_CHANGED");
                uow.Repository<StoryGenerationJob>().Update(job);
            }
            else
            {
                if (!version.IsCurrent) throw new ConflictException("MODERATION_SOURCE_CHANGED");
                var waitingJobs = await uow.Repository<StoryGenerationJob>().FindAsync(
                    x => x.StoryId == story.Id
                         && (x.StoryVersionId == version.Id || x.StoryVersionId == null)
                         && x.Status == GenerationJobStatus.WaitingForModeration
                         && !x.IsDeleted,
                    cancellationToken: ct);
                job = waitingJobs.OrderByDescending(x => x.Id).FirstOrDefault();
                if (job is not null)
                    uow.Repository<StoryGenerationJob>().Update(job);
            }
            var clear = request.Decision == "Clear";
            item.Status = clear ? ModerationItemStatus.Cleared : ModerationItemStatus.Blocked;
            item.DecisionReason = request.Reason.Trim(); item.DecidedByUserId = userId;
            item.DecidedAt = DateTime.UtcNow; item.RowVersion++;
            version.Moderation.GrayZoneCleared = clear; version.Moderation.GrayZoneClearedByUserId = clear ? userId : null;
            version.Moderation.GrayZoneClearedAt = clear ? item.DecidedAt : null;
            if (!clear)
                version.Moderation.ModerationZone = ModerationZone.HardBlock;
            if (!clear && job is not null && !version.IsCurrent)
            {
                var oldCurrent = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == story.Id && x.IsCurrent, cancellationToken: ct)
                    ?? throw new ConflictException("MODERATION_SOURCE_CHANGED");
                oldCurrent.IsCurrent = false; uow.Repository<StoryVersion>().Update(oldCurrent);
                await uow.SaveChangesAsync(ct);
                version.IsCurrent = true;
                story.Status = StoryStatus.ContentReview; story.Title = version.Title;
                story.Content = version.Content; story.MoralLesson = version.Lesson;
                uow.Repository<Story>().Update(story);
            }
            if (job is not null)
            {
                job.Status = clear ? GenerationJobStatus.Pending : GenerationJobStatus.Failed;
                job.ErrorCode = clear ? null : "GRAY_ZONE_BLOCKED";
                job.ConcurrencyToken = Guid.NewGuid().ToString("N"); job.LeaseExpiresAt = null;
                if (clear) job.AttemptNo = 0;
                uow.Repository<StoryGenerationJob>().Update(job);
            }
            // Moderator chặn: truyện không đi tiếp, trả lượt AI đang giữ. Truyện đã được trừ lượt (chặn bản sinh lại)
            // không bị ảnh hưởng.
            if (!clear)
                await TokenQuotaService.ReleaseStoryCreditAsync(uow, story.Id, ct, extendExpired: story.Source == StorySource.Ai);
            uow.Repository<ModerationItem>().Update(item); uow.Repository<StoryVersion>().Update(version);
            await audit.LogAsync(userId, "GrayZone" + request.Decision, nameof(ModerationItem), id, null,
                new { versionId = version.Id, reason = request.Reason.Trim() }, ct);
            if (notifications is not null)
            {
                var blockedCategories = clear
                    ? Array.Empty<string>()
                    : ResolveBlockedCategories(assessment, version.Moderation.GrayZoneFlags);
                await notifications.CreateAsync(story.AuthorUserId, NotificationType.ContentModerationResult,
                    JsonSerializer.Serialize(new
                    {
                        itemId = id,
                        itemType = nameof(ModerationItemType.GrayZoneStory),
                        storyId = story.Id,
                        storyVersionId = version.Id,
                        storyTitle = story.Title,
                        decision = request.Decision,
                        reason = clear ? null : "SAFETY_REVIEW_BLOCKED",
                        categories = blockedCategories
                    }, Json), ct);
            }
            await uow.CommitTransactionAsync(ct);
            await PublishDecisionAsync();
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }

        async Task PublishDecisionAsync()
        {
            if (activityPublisher == null) return;
            const string itemType = nameof(ModerationItemType.GrayZoneStory);
            await activityPublisher.PublishToRolesAsync(
                StaffRoles,
                new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, clearAction, id, initial.StoryId, itemType, userId),
                ct);
            if (authorUserId is > 0)
            {
                await activityPublisher.PublishToUserAsync(
                    authorUserId.Value,
                    new RealtimeActivityEvent(RealtimeTopics.CreatorStories, clearAction, id, initial.StoryId, itemType, userId),
                    ct);
            }
        }
    }

    private static (GrayZoneAssessment? Assessment, bool HasAssessmentOrCorrupted) ReadAssessmentForDecision(StoryVersion version)
    {
        var raw = version.Moderation.GrayZoneFlags;
        if (string.IsNullOrWhiteSpace(raw)) return (null, false);
        try
        {
            var node = JsonNode.Parse(raw);
            if (node is not JsonObject root) return (null, true);
            if (!root.TryGetPropertyValue("assessment", out var assessmentNode) || assessmentNode is null)
                return (null, false);
            var parsed = assessmentNode.Deserialize<GrayZoneAssessment>(Json);
            return (parsed, true);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            return (null, true);
        }
    }

    private static string[] ResolveBlockedCategories(GrayZoneAssessment? assessment, string? grayZoneFlags)
    {
        if (assessment?.Findings is { Count: > 0 })
        {
            var fromAssessment = assessment.Findings
                .Select(x => x?.Category?.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (fromAssessment.Length > 0) return fromAssessment;
        }

        var fromFlags = PublicReviewState.ParseVersionFlags(grayZoneFlags)
            .Select(x => !string.IsNullOrWhiteSpace(x.Category)
                ? x.Category.Trim()
                : !string.IsNullOrWhiteSpace(x.Reason)
                    ? x.Reason.Trim()
                    : x.Name.Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (fromFlags.Length > 0) return fromFlags;

        var topReasonNode = PublicReviewState.ParseOrNew(grayZoneFlags)["reason"];
        return topReasonNode is JsonValue val && val.TryGetValue<string>(out var topReason) && !string.IsNullOrWhiteSpace(topReason)
            ? [topReason.Trim()]
            : Array.Empty<string>();
    }

    private static GrayZoneCheckpoint? TryReadCheckpoint(string? flags)
    {
        if (string.IsNullOrWhiteSpace(flags)) return null;
        try
        {
            var checkpoint = JsonSerializer.Deserialize<GrayZoneCheckpoint>(flags, Json);
            return checkpoint is not null && !string.IsNullOrWhiteSpace(checkpoint.Fingerprint) ? checkpoint : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool IsObsoleteStoryReview(StoryVersion? version, GrayZoneCheckpoint? checkpoint)
    {
        if (version is not { IsCurrent: true, IsDeleted: false }
            || version.Moderation.ModerationZone != ModerationZone.GrayZone)
            return true;

        var (assessment, hasAssessmentOrCorrupted) = ReadAssessmentForDecision(version);
        return checkpoint is null
            ? hasAssessmentOrCorrupted
            : assessment?.Fingerprint != checkpoint.Fingerprint;
    }

    private void CloseStoryReview(ModerationItem item)
    {
        var items = uow.Repository<ModerationItem>();
        items.Update(item);
        item.Status = ModerationItemStatus.Closed;
        item.ClosedReason = "SOURCE_CANCELLED_OR_REPLACED";
        item.RowVersion++;
        items.Update(item);
    }

    private async Task CancelUnreviewableContentJobsAsync(int storyId, int versionId, CancellationToken ct)
    {
        if (await uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == storyId && x.StoryVersionId == versionId
            && x.ItemType == ModerationItemType.GrayZoneStory && x.ParentStoryPackageId == null && !x.IsDeleted
            && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct))
            return;

        var jobs = await FindWaitingContentJobsAsync(ct, storyId, versionId);
        foreach (var job in jobs)
            CancelWaitingJob(job);
    }

    private Task<IReadOnlyList<StoryGenerationJob>> FindWaitingContentJobsAsync(
        CancellationToken ct, int? storyId = null, int? versionId = null) =>
        uow.Repository<StoryGenerationJob>().FindAsync(x => x.Status == GenerationJobStatus.WaitingForModeration
            && x.Operation == GenerationJobOperation.GenerateContent && x.ParentStoryPackageId == null && !x.IsDeleted
            && x.StoryVersionId != null && (storyId == null || x.StoryId == storyId)
            && (versionId == null || x.StoryVersionId == versionId), cancellationToken: ct);

    private void CancelWaitingJob(StoryGenerationJob job)
    {
        var jobs = uow.Repository<StoryGenerationJob>();
        jobs.Update(job);
        job.Status = GenerationJobStatus.Cancelled;
        job.ConcurrencyToken = Guid.NewGuid().ToString("N");
        job.LeaseExpiresAt = null;
        jobs.Update(job);
    }

    public async Task CloseObsoleteAsync(CancellationToken ct)
    {
        var waitingVersions = (await FindWaitingContentJobsAsync(ct))
            .Select(x => x.StoryVersionId!.Value).Distinct().ToList();
        var candidates = await uow.Repository<ModerationItem>().FindAsync(x => x.ItemType == ModerationItemType.GrayZoneStory
            && !x.IsDeleted && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed
                || (x.Status == ModerationItemStatus.Closed && x.ClosedReason == "SOURCE_CANCELLED_OR_REPLACED"
                    && x.ParentStoryPackageId == null && x.StoryVersionId.HasValue && waitingVersions.Contains(x.StoryVersionId.Value))),
            cancellationToken: ct);
        foreach (var candidate in candidates)
        {
            if (!candidate.StoryId.HasValue) continue;
            await uow.BeginTransactionAsync(ct);
            try
            {
                await uow.AcquireTransactionLockAsync(candidate.StoryId.Value, ct);
                var item = await uow.Repository<ModerationItem>().FirstOrDefaultAsync(x => x.Id == candidate.Id, cancellationToken: ct);
                if (item is { Status: ModerationItemStatus.Closed, ClosedReason: "SOURCE_CANCELLED_OR_REPLACED",
                    ParentStoryPackageId: null, StoryId: int closedStoryId, StoryVersionId: int closedVersionId }
                    && TryReadCheckpoint(item.Flags) is null)
                {
                    await CancelUnreviewableContentJobsAsync(closedStoryId, closedVersionId, ct);
                    await uow.CommitTransactionAsync(ct);
                    continue;
                }
                if (item is null || item.Status is not (ModerationItemStatus.Pending or ModerationItemStatus.Claimed))
                { await uow.CommitTransactionAsync(ct); continue; }
                if (item.ParentStoryPackageId.HasValue)
                {
                    if (await ParentPackageModeration.IsObsoleteAsync(uow, item, ct))
                    {
                        uow.Repository<ModerationItem>().Update(item);
                        item.Status = ModerationItemStatus.Closed; item.ClosedReason = "PACKAGE_SOURCE_CHANGED"; item.RowVersion++;
                        uow.Repository<ModerationItem>().Update(item);
                    }
                    await uow.SaveChangesAsync(ct); await uow.CommitTransactionAsync(ct); continue;
                }
                var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == item.StoryId, cancellationToken: ct);
                var checkpoint = TryReadCheckpoint(item.Flags);
                var job = checkpoint?.JobId is int jobId
                    ? await uow.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.Id == jobId, cancellationToken: ct) : null;
                var version = checkpoint?.JobId is null
                    ? await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == item.StoryVersionId && x.StoryId == item.StoryId, cancellationToken: ct)
                    : null;
                var obsolete = story is null || story.IsDeleted || story.Status == StoryStatus.Rejected
                    || (checkpoint?.JobId is not null ? job is null || job.Status == GenerationJobStatus.Cancelled
                        || !await uow.Repository<StoryVersion>().ExistsAsync(x => x.Id == job.BaseStoryVersionId && x.IsCurrent, ct)
                        : IsObsoleteStoryReview(version, checkpoint));
                if (obsolete)
                {
                    CloseStoryReview(item);
                    if (job?.Status == GenerationJobStatus.WaitingForModeration)
                        CancelWaitingJob(job);
                    else if (checkpoint is null && item.StoryId is int storyId && item.StoryVersionId is int versionId)
                    {
                        await uow.SaveChangesAsync(ct);
                        await CancelUnreviewableContentJobsAsync(storyId, versionId, ct);
                    }
                }
                await uow.CommitTransactionAsync(ct);
            }
            catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
        }
    }
}
