using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Events.Interfaces;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;

namespace StoryPlatform.Application.Features.Moderation.Services;

public sealed class CreatorPublicationService(IUnitOfWork uow, IModerationQueueService queue, IAuditLogWriter audit,
    IGrayZoneEvaluator? moderation = null, INotificationService? notifications = null,
    INotificationRealtimePublisher? publisher = null, ILogger<CreatorPublicationService>? logger = null,
    IEventIntegrationHooks? eventHooks = null, IAccessPolicy? accessPolicy = null,
    IRealtimeActivityPublisher? activityPublisher = null, TimeProvider? clock = null,
    IMediaStorage? mediaStorage = null, IStoryCoverResolver? covers = null,
    ISystemSettingsProvider? settings = null) : ICreatorPublicationService
{
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    /// <summary>Cùng thời hạn link xem trước media của creator (MediaGenerationService.PreviewUrlAsync).</summary>
    private static readonly TimeSpan FindingMediaUrlLifetime = TimeSpan.FromMinutes(10);
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];
    public async Task<CreatorPublicationStatus> GetStatusAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var story = await AuthorizeCreator(userId, storyId, ct);
        var allVersions = (await uow.Repository<StoryVersion>().FindAsync(
            x => x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)).ToList();
        var version = allVersions.FirstOrDefault(x => x.IsCurrent) ?? throw new NotFoundException("StoryVersion");
        var versionsById = allVersions.ToDictionary(v => v.Id);
        var numbers = await PublicVersionNumbers.LoadAsync(uow, [storyId], ct);
        var moderationItems = (await uow.Repository<ModerationItem>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted &&
            (x.ItemType == ModerationItemType.PublicStoryReview ||
             x.ItemType == ModerationItemType.PublicStoryRemoval ||
             x.ItemType == ModerationItemType.ContentReport), cancellationToken: ct)).ToList();
        var open = moderationItems.Where(x =>
            (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval) &&
            (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed)).OrderByDescending(x => x.Id).FirstOrDefault();
        var hasOpenContentReport = moderationItems.Any(IsOpenContentReport);
        var reviews = moderationItems.Where(x => x.ItemType == ModerationItemType.PublicStoryReview).ToList();
        var latest = reviews.OrderByDescending(x => x.Id).FirstOrDefault();
        var decided = reviews.Where(x => x.DecidedAt != null && x.Status is ModerationItemStatus.Approved
                or ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected)
            .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        var archivedDecision = story.ArchivedAt != null
            ? moderationItems.Where(x =>
                    (x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.Archived)
                    || (x.ItemType == ModerationItemType.PublicStoryReview && x.Status == ModerationItemStatus.Rejected))
                .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault()
            : null;
        var latestDecision = archivedDecision ?? moderationItems.Where(x => x.DecidedAt != null &&
                ((x.ItemType == ModerationItemType.PublicStoryReview && x.Status is ModerationItemStatus.Approved or ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected) ||
                 (x.ItemType == ModerationItemType.PublicStoryRemoval && x.Status is ModerationItemStatus.Approved or ModerationItemStatus.Rejected) ||
                 (x.ItemType == ModerationItemType.ContentReport && x.Status is ModerationItemStatus.Archived or ModerationItemStatus.ChangesRequested)))
            .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        var links = await uow.Repository<StoryCategory>().FindAsync(x => x.StoryId == storyId, cancellationToken: ct);
        var proposedIds = PublicStoryLabels.Parse(latest?.ProposedContentCategoryIds);
        var categoryIds = links.Select(x => x.ContentCategoryId).Concat(proposedIds).Distinct().ToList();
        var categories = await uow.Repository<ContentCategory>().FindAsync(x => categoryIds.Contains(x.Id), cancellationToken: ct);

        var priorApprovalItems = reviews
            .Where(x => x.Status == ModerationItemStatus.Approved)
            .OrderBy(x => x.DecidedAt ?? x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToList();
        var removalHistoryItems = moderationItems
            .Where(x =>
                (x.ItemType == ModerationItemType.ContentReport && x.Status is ModerationItemStatus.Archived or ModerationItemStatus.ChangesRequested) ||
                (x.ItemType == ModerationItemType.PublicStoryReview && x.Status is ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected) ||
                (x.ItemType == ModerationItemType.PublicStoryRemoval && x.Status == ModerationItemStatus.Approved))
            .OrderBy(x => x.DecidedAt ?? x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToList();

        var deciderIds = priorApprovalItems.Concat(removalHistoryItems)
            .Where(x => x.DecidedByUserId.HasValue)
            .Select(x => x.DecidedByUserId!.Value)
            .Distinct()
            .ToList();
        var userRepo = uow.Repository<UserAccount>();
        var deciders = deciderIds.Count > 0 && userRepo is not null
            ? (await userRepo.FindAsync(u => deciderIds.Contains(u.Id), cancellationToken: ct)).ToDictionary(u => u.Id)
            : new Dictionary<int, UserAccount>();

        var priorApprovals = priorApprovalItems.Select(x =>
        {
            versionsById.TryGetValue(x.StoryVersionId ?? 0, out var ver);
            return new CreatorApprovalHistoryDto(
                x.Id,
                x.StoryVersionId,
                ver is null ? null : numbers.GetValueOrDefault(ver.Id, ver.VersionNo),
                x.DecidedAt,
                ResolveDeciderName(deciders, x.DecidedByUserId));
        }).ToList();

        var removalHistory = removalHistoryItems.Select(x =>
        {
            var itemTargetVersionId = x.TargetVersionId ?? x.StoryVersionId;
            int? itemTargetVersionNo = itemTargetVersionId.HasValue && versionsById.TryGetValue(itemTargetVersionId.Value, out var tv)
                ? numbers.GetValueOrDefault(tv.Id, tv.VersionNo)
                : null;
            var itemOutcome = !string.IsNullOrWhiteSpace(x.DecisionOutcome)
                ? x.DecisionOutcome!
                : DeriveLegacyOutcome(x);
            var itemArchivedReason = (itemOutcome == StoryModerationOutcome.RemoveAndLock.ToString() || x.Status == ModerationItemStatus.Archived)
                ? story.ArchivedReason?.ToString()
                : null;
            return new CreatorModerationDecisionHistoryDto(
                x.Id,
                x.ItemType.ToString(),
                itemOutcome,
                x.Status.ToString(),
                itemArchivedReason,
                ExtractDecisionReason(x),
                ResolveItemViolatedParts(x),
                itemTargetVersionId,
                itemTargetVersionNo,
                x.DecidedAt,
                ResolveDeciderName(deciders, x.DecidedByUserId));
        }).ToList();

        var isLocked = StoryModerationPolicy.IsRemovedAndLocked(story);
        var moderationOutcome = story.ModerationOutcome != StoryModerationOutcome.None
            ? story.ModerationOutcome.ToString()
            : (isLocked ? StoryModerationOutcome.RemoveAndLock.ToString() : "None");
        var violatedParts = StoryModerationParts.Parse(story.ViolatedPartsJson);
        if (violatedParts.Count == 0 && latestDecision != null)
        {
            violatedParts = ResolveItemViolatedParts(latestDecision);
        }

        var targetVersionId = story.ModerationTargetVersionId ?? latestDecision?.TargetVersionId ?? latestDecision?.StoryVersionId;
        int? targetVersionNo = targetVersionId.HasValue && versionsById.TryGetValue(targetVersionId.Value, out var targetVer)
            ? numbers.GetValueOrDefault(targetVer.Id, targetVer.VersionNo)
            : null;

        var dueAt = LatestMinorRequest(moderationItems)?.RevisionDueAt;
        var latestRound = await new ModerationFindingService(uow).ListLatestRoundAsync(storyId, ct);
        var hasSavedInput = await HasSavedInputAsync(story, ct);
        var utcNow = _clock.GetUtcNow().UtcDateTime;
        var isTrashed = story.TrashedAt.HasValue;
        var canRestoreFromTrash = isTrashed
            && story.WorkspaceRemovedAt == null
            && story.TrashPurgeStartedAt == null
            && story.RestoreDeadlineAt.HasValue
            && story.RestoreDeadlineAt.Value > utcNow;
        var canMoveToTrash = !isTrashed
            && (await StoryPlatform.Application.Features.CreatorAuthoring.Services.CreatorStoryTrashPolicy
                .EvaluateAsync(uow, story, ct)).Eligible;
        var canResubmitLabels = !isTrashed && !isLocked && !story.IsPublished && story.Status == StoryStatus.Ready && open == null
            && version.Moderation.ReviewStatus == VersionReviewStatus.ChangesRequested
            && decided?.Status == ModerationItemStatus.ChangesRequested && decided.StoryVersionId == version.Id
            && PublicStoryLabels.HasOnlyMetadataFeedback(decided.Feedback);
        var canCreateRevision = !isTrashed && !hasOpenContentReport && ComputeCanCreateRevision(story, version, moderationItems, reviews, open != null, isLocked);
        var versionImmutable = version.Moderation.ReviewStatus != VersionReviewStatus.None
            || version.Moderation.ReviewSubmittedAt != null
            || reviews.Any(r => r.StoryVersionId == version.Id);
        var isSelfRejected = story.Status == StoryStatus.Rejected && !isLocked;
        var canEditBase = !isTrashed && !isLocked && !story.IsPublished && open == null && !isSelfRejected && !versionImmutable;
        var canResubmitWithdrawn = !isTrashed && !isLocked && open == null
            && await WithdrawnPublicStorySubmission.FindReusableAsync(uow, story, version, ct) != null;
        // Khớp với PublicStorySubmissionService: bản đã từng gửi chỉ gửi lại được khi mọi lần trước đều được rút lúc còn chờ.
        var canSubmitVersion = canResubmitLabels
            || (version.Moderation.ReviewStatus == VersionReviewStatus.None && (!versionImmutable || canResubmitWithdrawn));
        var allowedActions = new CreatorStoryAllowedActionsDto(
            CanCreateRevision: canCreateRevision,
            CanViewRemovalReason: isLocked || story.ModerationOutcome == StoryModerationOutcome.RequestEditAndResubmit || removalHistory.Count > 0,
            CanEditContent: canEditBase && story.Status is StoryStatus.Draft or StoryStatus.OutlineReview or StoryStatus.ContentReview,
            CanEditMedia: canEditBase && story.Status is StoryStatus.Draft or StoryStatus.ContentReview or StoryStatus.MediaProcessing or StoryStatus.MediaReview or StoryStatus.Ready,
            CanEditCover: !isTrashed && !isLocked && !story.IsPublished && open == null && !isSelfRejected && story.Status == StoryStatus.Ready,
            CanSubmitReview: !isTrashed && !isLocked && !story.IsPublished && open == null && story.Status == StoryStatus.Ready
                && !string.IsNullOrWhiteSpace(story.CoverImageUrl)
                && canSubmitVersion,
            CanResumeAi: !isTrashed && !isLocked && !story.IsPublished && open == null && !isSelfRejected && story.Source == StorySource.Ai
                && story.Status is StoryStatus.Draft or StoryStatus.OutlineReview or StoryStatus.ContentReview or StoryStatus.MediaProcessing or StoryStatus.MediaReview,
            CanReuseIdea: hasSavedInput && await StoryIdeaReusePolicy.IsIdeaReusePermittedAsync(uow, story, ct),
            HasSavedInput: hasSavedInput,
            CanMoveToTrash: canMoveToTrash,
            CanRestoreFromTrash: canRestoreFromTrash);

        return new(storyId, version.Id, story.IsPublished && !isLocked, version.Moderation.ReviewStatus.ToString(), open?.Id, open?.ItemType.ToString(), open?.Status.ToString())
        {
            RevisionDueAt = dueAt,
            RevisionExpiredUnpublished = IsRevisionExpiredUnpublished(story, dueAt, version.Id, moderationItems),
            FindingCount = latestRound.Count,
            AnsweredFindingCount = latestRound.Count(x => x.CreatorResponse != null),
            SafetyCheck = await new CreatorSafetyCheckService(uow, moderation).GetAsync(story, version, ct),
            CanResubmitWithdrawn = canResubmitWithdrawn,
            CanResubmitLabels = canResubmitLabels,
            Labels = links.Join(categories, link => link.ContentCategoryId, category => category.Id,
                (link, category) => new PublicReviewLabelDto { ContentCategoryId = category.Id, Code = category.Code,
                    DisplayName = category.DisplayName, Group = category.Group.ToString(), Source = link.Source.ToString() }).OrderBy(x => x.ContentCategoryId).ToList(),
            LastProposedLabels = categories.Where(category => proposedIds.Contains(category.Id)).OrderBy(x => x.Id)
                .Select(category => new PublicReviewLabelDto { ContentCategoryId = category.Id, Code = category.Code,
                    DisplayName = category.DisplayName, Group = category.Group.ToString(), Source = TagSource.Creator.ToString() }).ToList(),
            IsArchived = story.ArchivedAt != null,
            ArchivedAt = story.ArchivedAt,
            ArchivedReason = story.ArchivedReason?.ToString(),
            LatestDecisionType = latestDecision?.ItemType.ToString(),
            LatestDecisionStatus = latestDecision?.Status.ToString(),
            LatestDecisionReason = ExtractDecisionReason(latestDecision),
            LatestDecidedAt = latestDecision?.DecidedAt,
            ReviewFeedback = latestDecision?.ItemType == ModerationItemType.PublicStoryReview ? latestDecision.Feedback : null,
            ModerationOutcome = moderationOutcome,
            ViolatedParts = violatedParts,
            TargetVersionId = targetVersionId,
            TargetVersionNo = targetVersionNo,
            IsLocked = isLocked,
            HasOpenContentReport = hasOpenContentReport,
            IsTrashed = isTrashed,
            TrashedAt = story.TrashedAt,
            RestoreDeadlineAt = story.RestoreDeadlineAt,
            AllowedActions = allowedActions,
            PriorApprovals = priorApprovals,
            RemovalHistory = removalHistory
        };
    }

    private static bool ComputeCanCreateRevision(
        Story story,
        StoryVersion current,
        IReadOnlyList<ModerationItem> allItems,
        IReadOnlyList<ModerationItem> reviews,
        bool hasOpenModeration,
        bool isLocked)
    {
        var keptPublic = IsKeptPublicForRevision(story, current, allItems);
        if (isLocked || (story.IsPublished && !keptPublic) || hasOpenModeration || story.Status == StoryStatus.Rejected)
            return false;
        if (keptPublic) return true;

        if (story.ModerationOutcome == StoryModerationOutcome.RequestEditAndResubmit)
        {
            var submittedCurrent = reviews.Any(x => x.StoryVersionId == current.Id);
            return (story.ModerationTargetVersionId.HasValue && current.Id == story.ModerationTargetVersionId.Value)
                || current.Moderation.ReviewStatus != VersionReviewStatus.None
                || current.Moderation.ReviewSubmittedAt != null
                || submittedCurrent
                || story.Status == StoryStatus.Ready;
        }

        if (current.Moderation.ReviewStatus == VersionReviewStatus.Approved)
        {
            return allItems.Any(x =>
                x.ItemType == ModerationItemType.PublicStoryRemoval &&
                x.StoryVersionId == current.Id &&
                x.Status == ModerationItemStatus.Approved &&
                x.RemovedAt != null);
        }

        var submitted = reviews.Any(x => x.StoryVersionId == current.Id);
        return submitted || current.Moderation.ReviewStatus != VersionReviewStatus.None || story.Status == StoryStatus.Ready;
    }

    private async Task<bool> HasSavedInputAsync(Story story, CancellationToken ct)
    {
        if (story.Source != StorySource.Ai) return false;
        var repo = uow.Repository<StoryGenerationRequest>();
        if (repo == null) return false;
        var requests = await repo.FindAsync(
            x => x.StoryId == story.Id && !x.IsDeleted
                 && x.Status == GenerationInputStatus.InputAccepted && x.AcceptedInputJson != null,
            cancellationToken: ct);
        foreach (var req in requests)
        {
            if (string.IsNullOrWhiteSpace(req.AcceptedInputJson)) continue;
            try
            {
                using var doc = JsonDocument.Parse(req.AcceptedInputJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("topic", out var topic)
                    && topic.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(topic.GetString()))
                {
                    return true;
                }
            }
            catch (JsonException) { }
        }
        return false;
    }

    private static string? ResolveDeciderName(IReadOnlyDictionary<int, UserAccount> deciders, int? userId) =>
        userId.HasValue && deciders.TryGetValue(userId.Value, out var user)
            ? ModerationQueuePolicy.DisplayName(user)
            : null;

    private static string DeriveLegacyOutcome(ModerationItem item) => item.ItemType switch
    {
        ModerationItemType.ContentReport when item.Status == ModerationItemStatus.Archived => StoryModerationOutcome.RemoveAndLock.ToString(),
        ModerationItemType.ContentReport when item.Status == ModerationItemStatus.ChangesRequested => StoryModerationOutcome.RequestEditAndResubmit.ToString(),
        ModerationItemType.PublicStoryReview when item.Status == ModerationItemStatus.ChangesRequested => StoryModerationOutcome.RequestEditAndResubmit.ToString(),
        ModerationItemType.PublicStoryReview when item.Status == ModerationItemStatus.Rejected => StoryModerationOutcome.RemoveAndLock.ToString(),
        _ => item.Status.ToString()
    };

    private static List<string> ResolveItemViolatedParts(ModerationItem item)
    {
        var parsed = StoryModerationParts.Parse(item.ViolatedPartsJson);
        if (parsed.Count > 0 || string.IsNullOrWhiteSpace(item.Feedback)) return parsed;
        try
        {
            using var doc = JsonDocument.Parse(item.Feedback);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            if (doc.RootElement.TryGetProperty("violatedParts", out var vp) && vp.ValueKind == JsonValueKind.Array)
            {
                return StoryModerationParts.Parse(vp.GetRawText());
            }
            if (doc.RootElement.TryGetProperty("parts", out var partsEl) && partsEl.ValueKind == JsonValueKind.Array)
            {
                var dtos = new List<ChangeRequestPartDto>();
                foreach (var p in partsEl.EnumerateArray())
                {
                    if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("partType", out var pt) && pt.ValueKind == JsonValueKind.String)
                    {
                        dtos.Add(new ChangeRequestPartDto { PartType = pt.GetString() ?? string.Empty });
                    }
                }
                return StoryModerationParts.FromChangeParts(dtos);
            }
        }
        catch (JsonException) { }
        return [];
    }

    private static string? ExtractDecisionReason(ModerationItem? item)
    {
        if (item == null) return null;
        if (!string.IsNullOrWhiteSpace(item.DecisionReason)) return item.DecisionReason.Trim();
        if (string.IsNullOrWhiteSpace(item.Feedback)) return null;
        try
        {
            using var doc = JsonDocument.Parse(item.Feedback);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var prop in new[] { "generalNote", "reason" })
            {
                if (doc.RootElement.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    var text = el.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
        }
        catch (JsonException) { }
        return null;
    }

    public async Task<CreatorPublicationResult> RequestRemovalAsync(int userId, int storyId, CreatorRemovalRequest input, CancellationToken ct = default)
    {
        var result = await Locked(storyId, async () =>
        {
            var story = await AuthorizeCreator(userId, storyId, ct);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000) throw new BadRequestException("REMOVAL_REASON_REQUIRED");
            if (!story.IsPublished) throw new ConflictException("STORY_NOT_PUBLISHED");
            if (eventHooks != null) await eventHooks.EnsureStoryNotLockedInEventAsync(storyId, ct);
            await EnsureNoOpenReview(storyId, ct);
            var version = await Current(storyId, ct);
            if (version.Moderation.ReviewStatus != VersionReviewStatus.Approved) throw new ConflictException("PUBLISHED_VERSION_REQUIRED");
            var item = await queue.EnqueueAsync(new EnqueueModerationItemCommand
            { ItemType = ModerationItemType.PublicStoryRemoval, StoryId = storyId, StoryVersionId = version.Id, CreatedByUserId = userId }, ct);
            item.Flags = JsonSerializer.Serialize(new { requestReason = input.Reason.Trim() });
            uow.Repository<ModerationItem>().Update(item);
            await audit.LogAsync(userId, "CreatorRemovalRequested", nameof(ModerationItem), item.Id, null,
                new { storyId, versionId = version.Id, reason = input.Reason.Trim() }, ct);
            return Result(story, version.Id, item.Id, "Pending");
        }, ct);

        if (activityPublisher != null)
        {
            const string itemType = nameof(ModerationItemType.PublicStoryRemoval);
            await activityPublisher.PublishToRolesAsync(
                StaffRoles,
                new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, "removal_requested", result.ItemId, storyId, itemType, userId),
                ct);
            await activityPublisher.PublishToUserAsync(
                userId,
                new RealtimeActivityEvent(RealtimeTopics.CreatorStories, "removal_requested", result.ItemId, storyId, itemType, userId),
                ct);
        }

        return result;
    }

    public async Task<CreatorPublicationResult> DecideRemovalAsync(int userId, int itemId, RemovalDecisionRequest input, CancellationToken ct = default)
    {
        var initial = await uow.Repository<ModerationItem>().FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken: ct)
            ?? throw new NotFoundException("ModerationItem", itemId);
        if (initial.ItemType != ModerationItemType.PublicStoryRemoval || !initial.StoryId.HasValue)
            throw new BadRequestException("NOT_A_REMOVAL_REQUEST");
        // Enforce staff access, claimed ownership and the queue's claim expiry/administrator fallback rules.
        await queue.OpenAsync(userId, itemId, ct);
        NotificationDto? notice = null;
        int recipientId = 0;
        int authorUserId = 0;
        var result = await Locked(initial.StoryId.Value, async () =>
        {
            var item = await uow.Repository<ModerationItem>().FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken: ct)
                ?? throw new NotFoundException("ModerationItem", itemId);
            // Tài khoản, quyền và NotOwnContent; AdminFallback không xét vì mục đã được nhận hợp lệ.
            await (accessPolicy ?? AccessPolicy.Default(uow)).EnsureAsync(
                userId, Permissions.Review.CreatorPublication, item, cancellationToken: ct);
            var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, ct);
            if (item.Status != ModerationItemStatus.Claimed || item.ClaimedByUserId != userId ||
                ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow) ||
                item.RowVersion != input.RowVersion) throw new ConflictException("STALE_REMOVAL_DECISION");
            if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000) throw new BadRequestException("DECISION_REASON_REQUIRED");
            var story = await uow.Repository<Story>().GetByIdAsync(item.StoryId!.Value, ct)
                ?? throw new NotFoundException("Story");
            authorUserId = story.AuthorUserId;
            var version = await Current(story.Id, ct);
            if (!story.IsPublished || version.Id != item.StoryVersionId) throw new ConflictException("STALE_PUBLISHED_VERSION");
            item.Status = input.Approve ? ModerationItemStatus.Approved : ModerationItemStatus.Rejected;
            item.DecidedByUserId = userId; item.DecidedAt = DateTime.UtcNow;
            item.DecisionReason = input.Reason.Trim(); item.RowVersion++;
            if (input.Approve)
            {
                var removedAt = DateTime.UtcNow;
                story.IsPublished = false;
                story.UnpublishedAt = removedAt;
                story.ChildVisibleAt = null;
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
                item.RemovedAt = removedAt;
                uow.Repository<Story>().Update(story);
            }
            uow.Repository<ModerationItem>().Update(item);
            await audit.LogAsync(userId, input.Approve ? "CreatorRemovalApproved" : "CreatorRemovalRejected", nameof(ModerationItem), item.Id,
                null, new { storyId = story.Id, versionId = version.Id, reason = item.DecisionReason }, ct);
            var recipient = await uow.Repository<UserAccount>().GetByIdAsync(story.AuthorUserId, ct);
            if (notifications != null && recipient is { IsDeleted: false, Status: AccountStatus.Active })
            {
                recipientId = recipient.Id;
                notice = await notifications.CreateStoredAsync(recipient.Id, NotificationType.ContentModerationResult,
                    JsonSerializer.Serialize(new { itemId = item.Id, itemType = ModerationItemType.PublicStoryRemoval.ToString(),
                        storyId = story.Id, storyVersionId = version.Id, storyTitle = story.Title,
                        decision = input.Approve ? "approved" : "rejected", reason = item.DecisionReason }), ct);
            }
            return Result(story, version.Id, item.Id, item.Status.ToString());
        }, ct);
        if (notice != null && publisher != null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try { await publisher.PublishAsync(recipientId, notice, timeout.Token); }
            catch (Exception ex) { logger?.LogWarning(ex, "Removal decision notification stored but realtime failed for item {ItemId}", itemId); }
        }
        if (activityPublisher != null)
        {
            const string itemType = nameof(ModerationItemType.PublicStoryRemoval);
            var action = input.Approve ? "removal_approved" : "removal_rejected";
            await activityPublisher.PublishToRolesAsync(
                StaffRoles,
                new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, action, itemId, initial.StoryId, itemType, userId),
                ct);
            if (authorUserId > 0)
            {
                await activityPublisher.PublishToUserAsync(
                    authorUserId,
                    new RealtimeActivityEvent(RealtimeTopics.CreatorStories, action, itemId, initial.StoryId, itemType, userId),
                    ct);
            }
            if (input.Approve)
            {
                await activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", initial.StoryId, initial.StoryId, null, userId),
                    ct);
            }
        }
        return result;
    }

    public async Task<CreatorPublicationResult> CreateRevisionAsync(int userId, int storyId, CreatorRevisionRequest input, CancellationToken ct = default)
    {
        var startedWhilePublic = false;
        var result = await Locked(storyId, async () =>
        {
            var story = await AuthorizeCreator(userId, storyId, ct);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            if (story.Status == StoryStatus.Rejected) throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
            await EnsureNoOpenReview(storyId, ct);
            var versions = await uow.Repository<StoryVersion>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct);
            var current = versions.FirstOrDefault(x => x.IsCurrent) ?? throw new NotFoundException("StoryVersion");
            var storyItems = await uow.Repository<ModerationItem>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct);
            startedWhilePublic = IsKeptPublicForRevision(story, current, storyItems.ToList());
            if (story.IsPublished && !startedWhilePublic) throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
            // Bản gốc có thể là version bất kỳ của truyện; các kiểm trạng thái xét bản hiện tại (bản đang bị báo cáo/khóa).
            var source = versions.FirstOrDefault(x => x.Id == input.SourceVersionId) ?? throw new NotFoundException("StoryVersion");
            var isTargetRevisionFromModeration = story.ModerationOutcome == StoryModerationOutcome.RequestEditAndResubmit
                && story.ModerationTargetVersionId == current.Id;
            if (current.Moderation.ReviewStatus == VersionReviewStatus.Approved && !isTargetRevisionFromModeration && !await uow.Repository<ModerationItem>().ExistsAsync(x =>
                x.ItemType == ModerationItemType.PublicStoryRemoval && x.StoryId == storyId && x.StoryVersionId == current.Id &&
                x.Status == ModerationItemStatus.Approved && x.RemovedAt != null, ct))
                throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
            var submitted = isTargetRevisionFromModeration || await uow.Repository<ModerationItem>().ExistsAsync(x =>
                x.ItemType == ModerationItemType.PublicStoryReview && x.StoryVersionId == current.Id, ct);
            if (!submitted && current.Moderation.ReviewStatus == VersionReviewStatus.None && story.Status != StoryStatus.Ready)
                throw new ConflictException("REVISION_NOT_REQUIRED");
            var allVersions = await uow.Repository<StoryVersion>().FindAsync(x => x.StoryId == storyId, cancellationToken: ct);
            var revision = new StoryVersion
            {
                StoryId = storyId,
                VersionNo = allVersions.Max(x => x.VersionNo) + 1,
                BaseVersionId = source.Id,
                EditorUserId = userId,
                EditType = VersionEditType.HumanEdited,
                IsCurrent = true,
                Title = source.Title,
                Content = source.Content,
                Lesson = source.Lesson,
                LessonMessage = source.LessonMessage,
                OutlineOpening = source.OutlineOpening,
                OutlineDevelopment = source.OutlineDevelopment,
                OutlineEnding = source.OutlineEnding,
                ReadabilityFkgl = source.ReadabilityFkgl,
                ReadabilityFre = source.ReadabilityFre,
                SafetyScore = source.SafetyScore,
                OutlineApprovedAt = source.OutlineApprovedAt,
                OutlineApprovedByUserId = source.OutlineApprovedByUserId,
                AudienceRevision = story.AudienceRevision
,
                AuthoringMetadata = new StoryVersionAuthoringMetadata
                {
                    AuthoringOrigin = source.AuthoringMetadata.AuthoringOrigin,
                    AssistanceProvenanceJson = JsonSerializer.Serialize(new StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceProvenance(1, [], source.Id, null), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                    ImportFileName = source.AuthoringMetadata.ImportFileName,
                    ImportSourceHash = source.AuthoringMetadata.ImportSourceHash,
                    SourceDeclaration = source.AuthoringMetadata.SourceDeclaration,
                    RightsDeclaration = source.AuthoringMetadata.RightsDeclaration
                }
            };
            current.IsCurrent = false;
            uow.Repository<StoryVersion>().Update(current);
            await uow.SaveChangesAsync(ct); // unique current-version index
            await uow.Repository<StoryVersion>().AddAsync(revision, ct);
            await uow.SaveChangesAsync(ct);
            foreach (var x in await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == source.Id, cancellationToken: ct))
                await uow.Repository<StoryVocabulary>().AddAsync(new() { StoryVersionId = revision.Id, Term = x.Term, Definition = x.Definition,
                    SourceQuote = x.SourceQuote, SourceStart = x.SourceStart, SourceEnd = x.SourceEnd, Example = x.Example }, ct);
            foreach (var x in await uow.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == source.Id, cancellationToken: ct))
                await uow.Repository<QuizItem>().AddAsync(new() { StoryVersionId = revision.Id, Type = x.Type, Question = x.Question, CorrectAnswer = x.CorrectAnswer, Choices = x.Choices,
                    SourceQuote = x.SourceQuote, SourceStart = x.SourceStart, SourceEnd = x.SourceEnd, Explanation = x.Explanation,
                    Hint = x.Hint, LearningGoal = x.LearningGoal, OptionFeedbackJson = x.OptionFeedbackJson }, ct);
            await CopyListeningInteractionsAsync(storyId, source.Id, revision.Id, userId, ct);

            // Media remain bound to the historical version; the new version must prepare its own media.
            if (startedWhilePublic)
            {
                // Bản nháp chưa duyệt không được lộ tới bé: gỡ khỏi thư viện từ lúc Creator bắt đầu sửa (không chạy archive handler).
                story.IsPublished = false;
                story.UnpublishedAt = _clock.GetUtcNow().UtcDateTime;
                story.ChildVisibleAt = null;
                await audit.LogAsync(userId, "CreatorRevisionStartedWhilePublic", nameof(Story), storyId, null,
                    new { storyId, versionId = revision.Id, unpublishedAt = story.UnpublishedAt }, ct);
            }
            story.Title = revision.Title;
            story.Content = revision.Content;
            story.MoralLesson = revision.Lesson;
            story.Status = story.Source == StorySource.Ai ? StoryStatus.ContentReview : StoryStatus.Draft;
            story.AuthoringLastVersionNo = revision.VersionNo;
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            uow.Repository<Story>().Update(story);
            await audit.LogAsync(userId, "CreatorRevisionCreated", nameof(StoryVersion), revision.Id, null,
                new { storyId, baseVersionId = source.Id, versionId = revision.Id }, ct);
            return Result(story, revision.Id, null, story.Status.ToString());
        }, ct);
        if (startedWhilePublic && activityPublisher != null)
            await activityPublisher.PublishToAuthenticatedAsync(
                new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", storyId, storyId, null, userId), ct);
        return result;
    }


    /// <summary>
    /// Revision giữ nguyên nội dung nên neo và câu trích vẫn đúng. Chép theo Id để giữ thứ tự vùng;
    /// Không chép liên kết scene hoặc hotspot có asset ID vì chúng thuộc media của version cũ.
    /// </summary>
    private async Task CopyListeningInteractionsAsync(int storyId, int sourceVersionId, int revisionId, int userId, CancellationToken ct)
    {
        // Loại người duyệt đang bỏ cũng được chép (vẫn ẩn) để revision khôi phục được.
        var skips = await ListeningSkips.LoadReviewAsync(uow, sourceVersionId, ct);
        var hidden = await ListeningSkips.LoadHiddenAsync(uow, skips, ct);
        var newIds = new Dictionary<int, int>();
        var interactions = (await uow.Repository<ListeningInteraction>().FindAsync(
            x => x.StoryVersionId == sourceVersionId && x.ParentStoryPackageId == null && !x.IsDeleted,
            cancellationToken: ct)).Concat(hidden.Rows).OrderBy(x => x.Id).ToArray();
        var ids = interactions.Select(x => x.Id).ToList(); // List: int[].Contains thành ReadOnlySpan, EF không dịch được
        var options = (await uow.Repository<ListeningInteractionOption>().FindAsync(
            x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct)).Concat(hidden.Options).ToLookup(x => x.ListeningInteractionId);
        foreach (var x in interactions)
        {
            var copy = await uow.Repository<ListeningInteraction>().AddAsync(new()
            {
                StoryVersionId = revisionId, Type = x.Type, TargetAge = x.TargetAge, AnchorOffset = x.AnchorOffset, Kind = x.Kind, Prompt = x.Prompt,
                SourceQuote = x.SourceQuote, SourceStart = x.SourceStart, SourceEnd = x.SourceEnd, CharacterName = x.CharacterName,
                HiddenWord = x.HiddenWord, Hint = x.Hint, RevealOffset = x.RevealOffset, Explanation = x.Explanation,
                MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.NoMatchFeedback, WaitFeedback = x.WaitFeedback,
                BlankIndex = x.BlankIndex, TargetLabel = x.TargetLabel, AcceptedOrdersJson = x.AcceptedOrdersJson,
                RelationsJson = x.RelationsJson, LayoutJson = x.LayoutJson, IsDeleted = x.IsDeleted
            }, ct);
            await uow.SaveChangesAsync(ct); // option cần Id của bản chép
            newIds[x.Id] = copy.Id;
            foreach (var o in options[x.Id].OrderBy(o => o.SortOrder))
                await uow.Repository<ListeningInteractionOption>().AddAsync(new()
                {
                    ListeningInteractionId = copy.Id, SortOrder = o.SortOrder, Role = o.Role, Text = o.Text,
                    Feedback = o.Feedback, Counterpoint = o.Counterpoint, IsMatch = o.IsMatch,
                    CorrectOrder = o.CorrectOrder, SourceQuote = o.SourceQuote, SourceStart = o.SourceStart, SourceEnd = o.SourceEnd,
                    ImageDescription = o.ImageDescription, Speaker = o.Speaker, Emotion = o.Emotion, IsDeleted = o.IsDeleted
                }, ct);
        }
        await ListeningSkips.CopyReviewAsync(uow, skips, storyId, revisionId, userId, newIds, ct);
    }

    private async Task<Story> AuthorizeCreator(int userId, int storyId, CancellationToken ct)
    {
        var user = await uow.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (!StoryPlatform.Application.Common.CommunityAuthorAccess.IsActiveAuthor(user, DateTime.UtcNow))
            throw new ForbiddenException();
        // Tracked load keeps the original AuthoringRevisionToken as the concurrency value when it is rotated below.
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story == null || story.IsDeleted || story.WorkspaceRemovedAt != null || story.Scope != StoryScope.Creator || story.AuthorUserId != userId)
            throw new NotFoundException("Story", storyId);
        return story;
    }
    private async Task EnsureNoOpenReview(int storyId, CancellationToken ct)
    {
        if (await uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == storyId && !x.IsDeleted &&
            (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval) &&
            (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct))
            throw new ConflictException("OPEN_MODERATION_REQUEST");
        if (await uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == storyId && !x.IsDeleted &&
            x.ItemType == ModerationItemType.ContentReport &&
            (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed || x.Status == ModerationItemStatus.Escalated), ct))
            throw new ConflictException("CONTENT_REPORT_UNDER_REVIEW", "CONTENT_REPORT_UNDER_REVIEW");
    }

    /// <summary>
    /// Truyện bị job gỡ vì quá hạn sửa: đang gỡ sau hạn, chưa bắt đầu bản sửa nào kể từ quyết định (bản hiện tại vẫn là bản bị yêu cầu sửa),
    /// không bị gỡ &amp; khóa, và không có lần gỡ công khai nào được duyệt từ sau hạn.
    /// </summary>
    private static bool IsRevisionExpiredUnpublished(
        Story story, DateTime? dueAt, int? currentVersionId, IEnumerable<ModerationItem> storyItems) =>
        dueAt is { } due && !story.IsPublished && story.UnpublishedAt >= due
        && currentVersionId.HasValue && story.ModerationTargetVersionId == currentVersionId
        && !StoryModerationPolicy.IsRemovedAndLocked(story)
        && !storyItems.Any(x => x.ItemType == ModerationItemType.PublicStoryRemoval && x.Status == ModerationItemStatus.Approved
            && !x.IsDeleted && x.RemovedAt >= due);

    private static bool IsOpenContentReport(ModerationItem x) =>
        x.ItemType == ModerationItemType.ContentReport && !x.IsDeleted &&
        x.Status is ModerationItemStatus.Pending or ModerationItemStatus.Claimed or ModerationItemStatus.Escalated;

    public async Task<List<CreatorContentReportDto>> ListContentReportsAsync(int userId, CancellationToken ct = default)
    {
        var user = await uow.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (!StoryPlatform.Application.Common.CommunityAuthorAccess.IsActiveAuthor(user, DateTime.UtcNow))
            throw new ForbiddenException();

        var stories = (await uow.Repository<Story>().FindAsync(x => x.AuthorUserId == userId && x.Scope == StoryScope.Creator &&
            !x.IsDeleted && x.WorkspaceRemovedAt == null, cancellationToken: ct)).ToDictionary(x => x.Id);
        if (stories.Count == 0) return [];
        var storyIds = stories.Keys.ToList();

        var reports = (await uow.Repository<ContentReport>().FindAsync(x => storyIds.Contains(x.StoryId) && !x.IsDeleted, cancellationToken: ct))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ToList();
        if (reports.Count == 0) return [];
        var reportIds = reports.Select(x => (int?)x.Id).ToList();
        var decisions = await uow.Repository<ModerationItem>().FindAsync(x => !x.IsDeleted &&
            x.StoryId.HasValue && storyIds.Contains(x.StoryId.Value) &&
            (x.ItemType == ModerationItemType.ContentReport || x.ItemType == ModerationItemType.PublicStoryReview), cancellationToken: ct);
        var effectiveIds = decisions.GroupBy(x => x.StoryId).Select(g => LatestMinorRequest(g)?.Id).ToHashSet();
        var items = decisions.Where(x => x.ItemType == ModerationItemType.ContentReport &&
                x.ContentReportId != null && reportIds.Contains(x.ContentReportId))
            .GroupBy(x => x.ContentReportId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());
        var versionIds = reports.Select(x => x.StoryVersionId)
            .Concat(items.Values.Select(x => x.TargetVersionId ?? x.StoryVersionId))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var versionNos = versionIds.Count == 0
            ? new Dictionary<int, int>()
            : (await PublicVersionNumbers.LoadAsync(uow, storyIds, ct)).Where(x => versionIds.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value);
        var itemIds = items.Values.Select(x => x.Id).ToList();
        var findingsByItem = itemIds.Count == 0
            ? new Dictionary<int, List<ModerationReviewFinding>>()
            : (await uow.Repository<ModerationReviewFinding>().FindAsync(
                    x => itemIds.Contains(x.ModerationItemId) && !x.IsDeleted, cancellationToken: ct))
                .GroupBy(x => x.ModerationItemId).ToDictionary(g => g.Key, g => g.ToList());

        // Chỉ truyện đang gỡ mà mục hiệu lực còn hạn sửa mới cần kiểm tra "quá hạn": tải bản hiện tại và các lần gỡ đã duyệt của chúng.
        var expiryStoryIds = items.Values.Where(x => x.RevisionDueAt != null && effectiveIds.Contains(x.Id)
                && x.StoryId.HasValue && stories.TryGetValue(x.StoryId.Value, out var s) && !s.IsPublished)
            .Select(x => x.StoryId!.Value).Distinct().ToList();
        var currentVersionByStory = expiryStoryIds.Count == 0
            ? new Dictionary<int, int>()
            : (await uow.Repository<StoryVersion>().FindAsync(
                    x => expiryStoryIds.Contains(x.StoryId) && x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
                .GroupBy(x => x.StoryId).ToDictionary(g => g.Key, g => g.First().Id);
        var removalsByStory = expiryStoryIds.Count == 0
            ? new Dictionary<int, List<ModerationItem>>()
            : (await uow.Repository<ModerationItem>().FindAsync(
                    x => x.StoryId.HasValue && expiryStoryIds.Contains(x.StoryId.Value) && !x.IsDeleted
                         && x.ItemType == ModerationItemType.PublicStoryRemoval && x.Status == ModerationItemStatus.Approved,
                    cancellationToken: ct))
                .GroupBy(x => x.StoryId!.Value).ToDictionary(g => g.Key, g => g.ToList());

        return reports.Select(r =>
        {
            var story = stories[r.StoryId];
            items.TryGetValue(r.Id, out var item);
            var state = ResolveReportState(r, item);
            var decided = state != "UnderReview";
            var versionId = item?.TargetVersionId ?? r.StoryVersionId ?? item?.StoryVersionId;
            int? versionNo = versionId.HasValue && versionNos.TryGetValue(versionId.Value, out var no) ? no : null;
            var itemFindings = decided && item != null && findingsByItem.TryGetValue(item.Id, out var found) ? found : [];
            var dueAt = item != null && effectiveIds.Contains(item.Id) ? item.RevisionDueAt : null;
            return new CreatorContentReportDto(
                r.Id,
                story.Id,
                story.Title,
                versionId,
                versionNo,
                r.Reason.ToString(),
                r.IsReviewItem,
                state,
                r.CreatedAt,
                decided ? item?.DecidedAt ?? r.ReviewedAt : null,
                decided ? ExtractDecisionReason(item) : null,
                decided && item != null ? ResolveItemViolatedParts(item) : [],
                state == "RemovedAndLocked" ? story.ArchivedReason?.ToString() : null,
                StoryModerationPolicy.IsRemovedAndLocked(story))
            {
                RejectionReasons = decided && item != null ? ResolveRejectionReasons(item) : [],
                IsPublished = story.IsPublished,
                RevisionDueAt = dueAt,
                RevisionExpiredUnpublished = IsRevisionExpiredUnpublished(
                    story, dueAt, currentVersionByStory.GetValueOrDefault(story.Id), removalsByStory.GetValueOrDefault(story.Id) ?? []),
                FindingCount = itemFindings.Count,
                AnsweredFindingCount = itemFindings.Count(x => x.CreatorResponse != null)
            };
        }).ToList();
    }

    public async Task<List<ModerationFindingDto>> ListFindingsAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await AuthorizeCreator(userId, storyId, ct);
        var service = new ModerationFindingService(uow);
        var findings = await ModerationFindingService.ToViewerDtosAsync(
            await service.ListLatestRoundAsync(storyId, ct), mediaStorage, FindingMediaUrlLifetime, logger, covers, ct);
        await service.FillListeningContentAsync(findings, ct);
        return findings;
    }

    public Task<ModerationFindingDto> RespondToFindingAsync(int userId, int storyId, int findingId, FindingResponseRequest input, CancellationToken ct = default) =>
        Locked(storyId, async () =>
        {
            await AuthorizeCreator(userId, storyId, ct);
            var service = new ModerationFindingService(uow);
            var finding = await service.RespondAsync(storyId, findingId, input, ct);
            var viewed = await ModerationFindingService.ToViewerDtosAsync([finding], mediaStorage, FindingMediaUrlLifetime, logger, covers, ct);
            await service.FillListeningContentAsync(viewed, ct);
            return viewed[0];
        }, ct);

    private static List<string> ResolveRejectionReasons(ModerationItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Feedback)) return [];
        try
        {
            using var doc = JsonDocument.Parse(item.Feedback);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("rejectionReasons", out var el)
                && el.ValueKind == JsonValueKind.Array)
            {
                return el.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()!)
                    .Where(StoryRejectionReasons.Labels.ContainsKey)
                    .ToList();
            }
        }
        catch (JsonException) { }
        return [];
    }

    private static string ResolveReportState(ContentReport report, ModerationItem? item)
    {
        if (item != null)
        {
            return item.Status switch
            {
                ModerationItemStatus.Pending or ModerationItemStatus.Claimed or ModerationItemStatus.Escalated => "UnderReview",
                ModerationItemStatus.Dismissed => "Dismissed",
                ModerationItemStatus.ChangesRequested => "ChangesRequested",
                ModerationItemStatus.Archived => "RemovedAndLocked",
                _ => "Closed"
            };
        }
        return report.Status switch
        {
            ContentReportStatus.Pending or ContentReportStatus.Escalated => "UnderReview",
            ContentReportStatus.ReviewedDismissed => "Dismissed",
            ContentReportStatus.ReviewedChangesRequested => "ChangesRequested",
            ContentReportStatus.ReviewedArchived => "RemovedAndLocked",
            _ => "Closed"
        };
    }
    private async Task<StoryVersion> Current(int storyId, CancellationToken ct) =>
        await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException("StoryVersion");
    private static CreatorPublicationResult Result(Story story, int versionId, int? itemId, string status) =>
        new(story.Id, versionId, itemId, status, story.AuthoringRevisionToken);
    private async Task<T> Locked<T>(int storyId, Func<Task<T>> action, CancellationToken ct)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var result = await action(); await uow.SaveChangesAsync(ct); await uow.CommitTransactionAsync(ct); return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    /// <summary>
    /// Truyện đang công khai theo yêu cầu sửa NHẸ: kết quả RequestEditAndResubmit nhắm đúng bản hiện tại và yêu cầu sửa
    /// gần nhất là báo cáo nội dung có hạn sửa. Chỉ trường hợp này mới được tạo bản sửa khi còn công khai.
    /// </summary>
    private static bool IsKeptPublicForRevision(Story story, StoryVersion current, IReadOnlyList<ModerationItem> allItems)
    {
        if (!story.IsPublished || story.ModerationOutcome != StoryModerationOutcome.RequestEditAndResubmit
            || story.ModerationTargetVersionId != current.Id)
            return false;
        return LatestMinorRequest(allItems) != null;
    }

    private static ModerationItem? LatestMinorRequest(IEnumerable<ModerationItem> allItems)
    {
        var latest = allItems
            .Where(x => x.DecidedAt != null && !x.IsDeleted && ModerationFindingService.IsReviewDecision(x))
            .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        return latest is { ItemType: ModerationItemType.ContentReport, Status: ModerationItemStatus.ChangesRequested, RevisionDueAt: not null } ? latest : null;
    }
}
