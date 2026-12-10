using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorAuthoring.Services;

public sealed record CreatorTrashEligibilityResult(
    bool Eligible,
    StoryTrashKind? TrashKind,
    string? RejectionCode);

/// <summary>
/// Quy tắc duy nhất quyết định truyện Creator có được chuyển vào thùng rác 15 ngày hay không.
/// </summary>
public static class CreatorStoryTrashPolicy
{
    public sealed record StoryTrashFacts(
        bool HasActiveWork,
        bool HasOpenRecords,
        bool HasModerationHistory,
        bool HasSubmittedOrReviewedVersion);

    public static async Task<CreatorTrashEligibilityResult> EvaluateAsync(
        IUnitOfWork uow, Story story, CancellationToken ct)
    {
        var map = await EvaluateBatchAsync(uow, [story], ct);
        return map.TryGetValue(story.Id, out var result)
            ? result
            : new CreatorTrashEligibilityResult(false, null, "TRASH_NOT_ELIGIBLE");
    }

    public static async Task<Dictionary<int, CreatorTrashEligibilityResult>> EvaluateBatchAsync(
        IUnitOfWork uow, IReadOnlyList<Story> stories, CancellationToken ct)
    {
        var result = new Dictionary<int, CreatorTrashEligibilityResult>();
        if (stories.Count == 0)
        {
            return result;
        }

        var candidateIds = stories
            .Where(s => s.Scope == StoryScope.Creator && !s.IsDeleted && s.WorkspaceRemovedAt == null && s.TrashedAt == null && !s.IsPublished)
            .Select(s => s.Id)
            .Distinct()
            .ToList();

        if (candidateIds.Count == 0)
        {
            foreach (var story in stories)
            {
                result[story.Id] = Evaluate(story, EmptyFacts);
            }
            return result;
        }

        var activeWorkStoryIds = await LoadActiveWorkStoryIdsAsync(uow, candidateIds, ct);
        var openRecordStoryIds = await LoadOpenRecordStoryIdsAsync(uow, candidateIds, ct);

        var modRepo = uow.Repository<ModerationItem>();
        var moderationHistoryIds = modRepo is null
            ? []
            : (await modRepo.FindAsync(
                    // A withdrawn request was never reviewed, so it does not count as moderation history.
                    m => m.StoryId.HasValue && candidateIds.Contains(m.StoryId.Value) && !m.IsDeleted
                         && m.Status != ModerationItemStatus.Withdrawn
                         && (m.ItemType == ModerationItemType.PublicStoryReview
                             || m.ItemType == ModerationItemType.PublicStoryRemoval
                             || m.ItemType == ModerationItemType.CommunitySubmission
                             || m.ItemType == ModerationItemType.GrayZoneStory),
                    cancellationToken: ct))
                .Select(m => m.StoryId!.Value)
                .ToHashSet();

        var versionRepo = uow.Repository<StoryVersion>();
        var submittedVersionStoryIds = versionRepo is null
            ? []
            : (await versionRepo.FindAsync(
                    v => candidateIds.Contains(v.StoryId) && !v.IsDeleted
                         && (v.Moderation.ReviewSubmittedAt != null || v.Moderation.ReviewStatus != VersionReviewStatus.None),
                    cancellationToken: ct))
                .Select(v => v.StoryId)
                .ToHashSet();

        foreach (var story in stories)
        {
            var facts = new StoryTrashFacts(
                activeWorkStoryIds.Contains(story.Id),
                openRecordStoryIds.Contains(story.Id),
                moderationHistoryIds.Contains(story.Id),
                submittedVersionStoryIds.Contains(story.Id));
            result[story.Id] = Evaluate(story, facts);
        }

        return result;
    }

    public static CreatorTrashEligibilityResult Evaluate(Story story, StoryTrashFacts facts)
    {
        if (story.Scope != StoryScope.Creator || story.IsDeleted || story.WorkspaceRemovedAt != null)
        {
            return new CreatorTrashEligibilityResult(false, null, "TRASH_NOT_ELIGIBLE");
        }

        if (story.TrashedAt != null)
        {
            return new CreatorTrashEligibilityResult(false, null, "STORY_IN_TRASH");
        }

        if (story.IsPublished || facts.HasActiveWork)
        {
            return new CreatorTrashEligibilityResult(false, null, "TRASH_NOT_ELIGIBLE");
        }

        if (facts.HasOpenRecords)
        {
            return new CreatorTrashEligibilityResult(false, null, "TRASH_OPEN_RECORDS");
        }

        if (StoryModerationPolicy.IsRemovedAndLocked(story))
        {
            return new CreatorTrashEligibilityResult(true, StoryTrashKind.RemovedAndLocked, null);
        }

        if (story.ModerationOutcome != StoryModerationOutcome.None || facts.HasModerationHistory || facts.HasSubmittedOrReviewedVersion)
        {
            return new CreatorTrashEligibilityResult(false, null, "TRASH_NOT_ELIGIBLE");
        }

        return new CreatorTrashEligibilityResult(true, StoryTrashKind.UnsentDraft, null);
    }

    private static readonly StoryTrashFacts EmptyFacts = new(false, false, false, false);

    internal static async Task<bool> HasActiveWorkOrOpenRecordsAsync(IUnitOfWork uow, int storyId, CancellationToken ct)
    {
        List<int> storyIds = [storyId];
        return (await LoadActiveWorkStoryIdsAsync(uow, storyIds, ct)).Contains(storyId)
            || (await LoadOpenRecordStoryIdsAsync(uow, storyIds, ct)).Contains(storyId);
    }

    private static async Task<HashSet<int>> LoadActiveWorkStoryIdsAsync(
        IUnitOfWork uow, List<int> storyIds, CancellationToken ct)
    {
        var active = new HashSet<int>();

        var reqRepo = uow.Repository<StoryGenerationRequest>();
        if (reqRepo is not null)
        {
            var rows = await reqRepo.FindAsync(
                r => storyIds.Contains(r.StoryId) && !r.IsDeleted
                     && (r.Status == GenerationInputStatus.PendingInput || r.Status == GenerationInputStatus.CheckingInput),
                cancellationToken: ct);
            foreach (var r in rows) active.Add(r.StoryId);
        }

        var jobRepo = uow.Repository<StoryGenerationJob>();
        if (jobRepo is not null)
        {
            var rows = await jobRepo.FindAsync(
                j => storyIds.Contains(j.StoryId) && !j.IsDeleted
                     && (j.Status == GenerationJobStatus.Pending
                         || j.Status == GenerationJobStatus.Processing
                         || j.Status == GenerationJobStatus.WaitingForModeration),
                cancellationToken: ct);
            foreach (var j in rows) active.Add(j.StoryId);
        }

        var mediaTaskRepo = uow.Repository<MediaAssetGenerationTask>();
        if (mediaTaskRepo is not null)
        {
            var rows = await mediaTaskRepo.FindAsync(
                t => storyIds.Contains(t.StoryId) && !t.IsDeleted
                     && (t.Status == GenerationJobStatus.Pending || t.Status == GenerationJobStatus.Processing),
                cancellationToken: ct);
            foreach (var t in rows) active.Add(t.StoryId);
        }

        var batchRepo = uow.Repository<LearningArtifactGenerationBatch>();
        if (batchRepo is not null)
        {
            var rows = await batchRepo.FindAsync(
                b => storyIds.Contains(b.StoryId) && !b.IsDeleted
                     && (b.Status == GenerationJobStatus.Pending || b.Status == GenerationJobStatus.Processing),
                cancellationToken: ct);
            foreach (var b in rows) active.Add(b.StoryId);
        }

        var assistRepo = uow.Repository<StoryAssistanceTask>();
        if (assistRepo is not null)
        {
            var rows = await assistRepo.FindAsync(
                t => storyIds.Contains(t.StoryId) && !t.IsDeleted && t.ActiveOperationId != null,
                cancellationToken: ct);
            foreach (var t in rows) active.Add(t.StoryId);
        }

        return active;
    }

    private static async Task<HashSet<int>> LoadOpenRecordStoryIdsAsync(
        IUnitOfWork uow, List<int> storyIds, CancellationToken ct)
    {
        var open = new HashSet<int>();

        var modRepo = uow.Repository<ModerationItem>();
        if (modRepo is not null)
        {
            var rows = await modRepo.FindAsync(
                m => m.StoryId.HasValue && storyIds.Contains(m.StoryId.Value) && !m.IsDeleted
                     && (m.Status == ModerationItemStatus.Pending
                         || m.Status == ModerationItemStatus.Claimed
                         || m.Status == ModerationItemStatus.Escalated),
                cancellationToken: ct);
            foreach (var m in rows) open.Add(m.StoryId!.Value);
        }

        var reportRepo = uow.Repository<ContentReport>();
        if (reportRepo is not null)
        {
            var rows = await reportRepo.FindAsync(
                r => storyIds.Contains(r.StoryId) && !r.IsDeleted
                     && (r.Status == ContentReportStatus.Pending || r.Status == ContentReportStatus.Escalated),
                cancellationToken: ct);
            foreach (var r in rows) open.Add(r.StoryId);
        }

        var eventSubRepo = uow.Repository<EventSubmission>();
        var submissions = eventSubRepo is not null
            ? (await eventSubRepo.FindAsync(s => storyIds.Contains(s.StoryId) && !s.IsDeleted, cancellationToken: ct)).ToList()
            : [];
        foreach (var sub in submissions.Where(s => s.Status == EventSubmissionStatus.PendingReview))
        {
            open.Add(sub.StoryId);
        }

        var eventStoryRepo = uow.Repository<EventStory>();
        if (eventStoryRepo is not null)
        {
            var activeEventStories = (await eventStoryRepo.FindAsync(
                    es => storyIds.Contains(es.StoryId) && !es.IsDeleted && es.IsActive,
                    cancellationToken: ct))
                .ToList();
            if (activeEventStories.Count > 0)
            {
                var eventIds = activeEventStories.Select(es => es.EventId).Distinct().ToList();
                var eventRepo = uow.Repository<Event>();
                var openEventIds = eventRepo is null
                    ? eventIds.ToHashSet()
                    : (await eventRepo.FindAsync(
                            e => eventIds.Contains(e.Id) && !e.IsDeleted
                                 && e.Status != EventStatus.Closed
                                 && e.Status != EventStatus.Archived
                                 && e.ResultsFinalizedAt == null,
                            cancellationToken: ct))
                        .Select(e => e.Id)
                        .ToHashSet();
                foreach (var es in activeEventStories.Where(es => openEventIds.Contains(es.EventId)))
                {
                    open.Add(es.StoryId);
                }
            }
        }

        if (submissions.Count > 0)
        {
            var appealRepo = uow.Repository<EventAppeal>();
            if (appealRepo is not null)
            {
                var participationToStory = submissions
                    .GroupBy(s => s.ParticipationId)
                    .ToDictionary(g => g.Key, g => g.Select(s => s.StoryId).Distinct().ToList());
                var participationIds = participationToStory.Keys.ToList();
                var openAppeals = await appealRepo.FindAsync(
                    a => participationIds.Contains(a.ParticipationId) && !a.IsDeleted
                         && (a.Status == EventAppealStatus.Open
                             || a.Status == EventAppealStatus.UnderReview
                             || a.Status == EventAppealStatus.Escalated),
                    cancellationToken: ct);
                foreach (var appeal in openAppeals)
                {
                    if (participationToStory.TryGetValue(appeal.ParticipationId, out var linkedStories))
                    {
                        foreach (var sid in linkedStories) open.Add(sid);
                    }
                }
            }
        }

        var ratingRepo = uow.Repository<StoryRating>();
        if (ratingRepo is not null)
        {
            var ratings = (await ratingRepo.FindAsync(
                    r => storyIds.Contains(r.StoryId) && !r.IsDeleted,
                    cancellationToken: ct))
                .ToList();
            if (ratings.Count > 0)
            {
                var ratingToStory = ratings.ToDictionary(r => r.Id, r => r.StoryId);
                var ratingIds = ratingToStory.Keys.ToList();

                var ratingReportRepo = uow.Repository<StoryRatingReport>();
                if (ratingReportRepo is not null)
                {
                    var openRatingReports = await ratingReportRepo.FindAsync(
                        rr => ratingIds.Contains(rr.StoryRatingId) && !rr.IsDeleted && rr.Status == StoryRatingReportStatus.Open,
                        cancellationToken: ct);
                    foreach (var rr in openRatingReports)
                    {
                        if (ratingToStory.TryGetValue(rr.StoryRatingId, out var sid)) open.Add(sid);
                    }
                }

                if (modRepo is not null)
                {
                    var openRatingMods = await modRepo.FindAsync(
                        m => !m.IsDeleted && m.ItemType == ModerationItemType.StoryRating
                             && m.StoryRatingId.HasValue && ratingIds.Contains(m.StoryRatingId.Value)
                             && (m.Status == ModerationItemStatus.Pending
                                 || m.Status == ModerationItemStatus.Claimed
                                 || m.Status == ModerationItemStatus.Escalated),
                        cancellationToken: ct);
                    foreach (var m in openRatingMods)
                    {
                        if (m.StoryRatingId.HasValue && ratingToStory.TryGetValue(m.StoryRatingId.Value, out var sid))
                        {
                            open.Add(sid);
                        }
                    }
                }
            }
        }

        return open;
    }
}
