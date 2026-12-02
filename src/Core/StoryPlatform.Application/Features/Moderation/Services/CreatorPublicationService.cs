using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Events.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.Moderation.Services;

public sealed class CreatorPublicationService(IUnitOfWork uow, IModerationQueueService queue, IAuditLogWriter audit,
    IGrayZoneEvaluator? moderation = null, INotificationService? notifications = null,
    INotificationRealtimePublisher? publisher = null, ILogger<CreatorPublicationService>? logger = null,
    IEventIntegrationHooks? eventHooks = null, IAccessPolicy? accessPolicy = null,
    IRealtimeActivityPublisher? activityPublisher = null) : ICreatorPublicationService
{
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];
    public async Task<CreatorPublicationStatus> GetStatusAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var story = await AuthorizeCreator(userId, storyId, ct);
        var version = await Current(storyId, ct);
        var moderationItems = await uow.Repository<ModerationItem>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted &&
            (x.ItemType == ModerationItemType.PublicStoryReview ||
             x.ItemType == ModerationItemType.PublicStoryRemoval ||
             x.ItemType == ModerationItemType.ContentReport), cancellationToken: ct);
        var open = moderationItems.Where(x =>
            (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval) &&
            (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed)).OrderByDescending(x => x.Id).FirstOrDefault();
        var reviews = moderationItems.Where(x => x.ItemType == ModerationItemType.PublicStoryReview).ToList();
        var latest = reviews.OrderByDescending(x => x.Id).FirstOrDefault();
        var decided = reviews.Where(x => x.DecidedAt != null && x.Status is ModerationItemStatus.Approved
                or ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected)
            .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        var archivedDecision = story.ArchivedAt != null
            ? moderationItems.Where(x => x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.Archived)
                .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault()
            : null;
        var latestDecision = archivedDecision ?? moderationItems.Where(x => x.DecidedAt != null &&
                ((x.ItemType == ModerationItemType.PublicStoryReview && x.Status is ModerationItemStatus.Approved or ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected) ||
                 (x.ItemType == ModerationItemType.PublicStoryRemoval && x.Status is ModerationItemStatus.Approved or ModerationItemStatus.Rejected) ||
                 (x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.Archived)))
            .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        var links = await uow.Repository<StoryCategory>().FindAsync(x => x.StoryId == storyId, cancellationToken: ct);
        var proposedIds = PublicStoryLabels.Parse(latest?.ProposedContentCategoryIds);
        var categoryIds = links.Select(x => x.ContentCategoryId).Concat(proposedIds).Distinct().ToList();
        var categories = await uow.Repository<ContentCategory>().FindAsync(x => categoryIds.Contains(x.Id), cancellationToken: ct);
        return new(storyId, version.Id, story.IsPublished, version.Moderation.ReviewStatus.ToString(), open?.Id, open?.ItemType.ToString(), open?.Status.ToString())
        {
            SafetyCheck = await new CreatorSafetyCheckService(uow, moderation).GetAsync(story, version, ct),
            CanResubmitWithdrawn = open == null && await WithdrawnPublicStorySubmission.FindReusableAsync(uow, story, version, ct) != null,
            CanResubmitLabels = !story.IsPublished && story.Status == StoryStatus.Ready && open == null
                && version.Moderation.ReviewStatus == VersionReviewStatus.ChangesRequested
                && decided?.Status == ModerationItemStatus.ChangesRequested && decided.StoryVersionId == version.Id
                && PublicStoryLabels.HasOnlyMetadataFeedback(decided.Feedback),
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
            ReviewFeedback = latestDecision?.ItemType == ModerationItemType.PublicStoryReview ? latestDecision.Feedback : null
        };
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
            if (item.Status != ModerationItemStatus.Claimed || item.ClaimedByUserId != userId ||
                item.ClaimedAt == null || item.ClaimedAt.Value.Add(ModerationQueuePolicy.ClaimTimeout) <= DateTime.UtcNow ||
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
                story.IsPublished = false;
                story.ChildVisibleAt = null;
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
                item.RemovedAt = DateTime.UtcNow;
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

    public Task<CreatorPublicationResult> CreateRevisionAsync(int userId, int storyId, CreatorRevisionRequest input, CancellationToken ct = default) =>
        Locked(storyId, async () =>
        {
            var story = await AuthorizeCreator(userId, storyId, ct);
            if (story.IsPublished || story.Status == StoryStatus.Rejected || story.ArchivedAt != null)
                throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
            await EnsureNoOpenReview(storyId, ct);
            var source = await Current(storyId, ct);
            if (source.Id != input.SourceVersionId) throw new ConflictException("STALE_STORY_VERSION");
            if (source.Moderation.ReviewStatus == VersionReviewStatus.Approved && !await uow.Repository<ModerationItem>().ExistsAsync(x =>
                x.ItemType == ModerationItemType.PublicStoryRemoval && x.StoryId == storyId && x.StoryVersionId == source.Id &&
                x.Status == ModerationItemStatus.Approved && x.RemovedAt != null, ct))
                throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
            var submitted = await uow.Repository<ModerationItem>().ExistsAsync(x =>
                x.ItemType == ModerationItemType.PublicStoryReview && x.StoryVersionId == source.Id, ct);
            if (!submitted && source.Moderation.ReviewStatus == VersionReviewStatus.None && story.Status != StoryStatus.Ready)
                throw new ConflictException("REVISION_NOT_REQUIRED");
            var versions = await uow.Repository<StoryVersion>().FindAsync(x => x.StoryId == storyId, cancellationToken: ct);
            var revision = new StoryVersion
            {
                StoryId = storyId,
                VersionNo = versions.Max(x => x.VersionNo) + 1,
                BaseVersionId = source.Id,
                EditorUserId = userId,
                EditType = VersionEditType.HumanEdited,
                IsCurrent = true,
                Title = source.Title,
                Content = source.Content,
                Lesson = source.Lesson,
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
            source.IsCurrent = false;
            uow.Repository<StoryVersion>().Update(source);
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
            await CopyListeningInteractionsAsync(source.Id, revision.Id, ct);

            // Media remain bound to the historical version; the new version must prepare its own media.
            story.Status = story.Source == StorySource.Ai ? StoryStatus.ContentReview : StoryStatus.Draft;
            story.AuthoringLastVersionNo = revision.VersionNo;
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            uow.Repository<Story>().Update(story);
            await audit.LogAsync(userId, "CreatorRevisionCreated", nameof(StoryVersion), revision.Id, null,
                new { storyId, baseVersionId = source.Id, versionId = revision.Id }, ct);
            return Result(story, revision.Id, null, story.Status.ToString());
        }, ct);

    /// <summary>
    /// Revision giữ nguyên nội dung nên neo và câu trích vẫn đúng. Chép theo Id để giữ thứ tự vùng;
    /// không chép StorySceneId vì scene thuộc version cũ, Phase 5 của revision gắn lại.
    /// </summary>
    private async Task CopyListeningInteractionsAsync(int sourceVersionId, int revisionId, CancellationToken ct)
    {
        var interactions = (await uow.Repository<ListeningInteraction>().FindAsync(
            x => x.StoryVersionId == sourceVersionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToArray();
        var ids = interactions.Select(x => x.Id).ToList(); // List: int[].Contains thành ReadOnlySpan, EF không dịch được
        var options = (await uow.Repository<ListeningInteractionOption>().FindAsync(
            x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct)).ToLookup(x => x.ListeningInteractionId);
        foreach (var x in interactions)
        {
            var copy = await uow.Repository<ListeningInteraction>().AddAsync(new()
            {
                StoryVersionId = revisionId, Type = x.Type, AnchorOffset = x.AnchorOffset, Kind = x.Kind, Prompt = x.Prompt,
                SourceQuote = x.SourceQuote, SourceStart = x.SourceStart, SourceEnd = x.SourceEnd, CharacterName = x.CharacterName,
                HiddenWord = x.HiddenWord, Hint = x.Hint, RevealOffset = x.RevealOffset, Explanation = x.Explanation,
                MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.NoMatchFeedback, WaitFeedback = x.WaitFeedback
            }, ct);
            await uow.SaveChangesAsync(ct); // option cần Id của bản chép
            foreach (var o in options[x.Id].OrderBy(o => o.SortOrder))
                await uow.Repository<ListeningInteractionOption>().AddAsync(new()
                {
                    ListeningInteractionId = copy.Id, SortOrder = o.SortOrder, Text = o.Text, Feedback = o.Feedback, IsMatch = o.IsMatch,
                    CorrectOrder = o.CorrectOrder, SourceQuote = o.SourceQuote, SourceStart = o.SourceStart, SourceEnd = o.SourceEnd,
                    ImageDescription = o.ImageDescription
                }, ct);
        }
    }

    private async Task<Story> AuthorizeCreator(int userId, int storyId, CancellationToken ct)
    {
        var user = await uow.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (user == null || user.IsDeleted || user.Role != UserRole.ContentCreator || user.Status != AccountStatus.Active || user.LockedUntil > DateTime.UtcNow)
            throw new ForbiddenException();
        // Tracked load keeps the original AuthoringRevisionToken as the concurrency value when it is rotated below.
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story == null || story.IsDeleted || story.Scope != StoryScope.Creator || story.AuthorUserId != userId) throw new NotFoundException("Story", storyId);
        return story;
    }
    private async Task EnsureNoOpenReview(int storyId, CancellationToken ct)
    {
        if (await uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == storyId && !x.IsDeleted &&
            (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval) &&
            (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct))
            throw new ConflictException("OPEN_MODERATION_REQUEST");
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
}
