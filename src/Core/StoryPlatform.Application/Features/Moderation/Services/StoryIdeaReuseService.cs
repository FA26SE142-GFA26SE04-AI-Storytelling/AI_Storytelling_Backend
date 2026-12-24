using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

public sealed class StoryIdeaReuseService(
    IUnitOfWork unitOfWork,
    IAuditLogWriter auditLogWriter,
    IAccessPolicy? accessPolicy = null) : IStoryIdeaReuseService
{
    private const int MaxReasonLength = 1000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IAccessPolicy _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);

    public async Task<PagedResult<RemovalRecordSummaryDto>> ListRemovalRecordsAsync(
        int actorUserId,
        int pageIndex = 1,
        int pageSize = 20,
        bool? hasSavedInput = null,
        bool? ideaReuseAllowed = null,
        CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(
            actorUserId,
            Permissions.Moderation.ReportReview,
            mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới xem được hồ sơ gỡ truyện.",
            cancellationToken: cancellationToken);

        if (pageIndex < 1 || pageSize is < 1 or > 100)
        {
            throw new BadRequestException("PAGINATION_INVALID");
        }

        var lockedStories = (await unitOfWork.Repository<Story>().FindAsync(
                s => s.Scope == StoryScope.Creator && !s.IsDeleted && s.WorkspaceRemovedAt == null
                     && (s.ModerationOutcome == StoryModerationOutcome.RemoveAndLock
                         || s.ArchivedAt != null
                         || (s.Status == StoryStatus.Rejected && s.ArchivedReason != null)),
                cancellationToken: cancellationToken))
            .Where(StoryModerationPolicy.IsRemovedAndLocked)
            .OrderByDescending(s => s.ArchivedAt ?? s.UpdatedAt ?? s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .ToList();

        if (ideaReuseAllowed.HasValue)
        {
            lockedStories = lockedStories.Where(s => s.IdeaReuseAllowed == ideaReuseAllowed.Value).ToList();
        }

        if (lockedStories.Count == 0)
        {
            return new PagedResult<RemovalRecordSummaryDto>([], 0, pageIndex, pageSize);
        }

        var storyIds = lockedStories.Select(s => s.Id).ToList();
        var acceptedRequests = await LoadAcceptedRequestsByStoryAsync(storyIds, cancellationToken);

        if (hasSavedInput.HasValue)
        {
            lockedStories = lockedStories
                .Where(s => acceptedRequests.ContainsKey(s.Id) == hasSavedInput.Value)
                .ToList();
        }

        var totalCount = lockedStories.Count;
        if (totalCount == 0)
        {
            return new PagedResult<RemovalRecordSummaryDto>([], 0, pageIndex, pageSize);
        }

        var pageStories = lockedStories
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToList();
        var pageStoryIds = pageStories.Select(s => s.Id).ToList();

        var versions = (await unitOfWork.Repository<StoryVersion>().FindAsync(
                v => pageStoryIds.Contains(v.StoryId) && !v.IsDeleted,
                cancellationToken: cancellationToken))
            .ToDictionary(v => v.Id);

        var modItems = (await unitOfWork.Repository<ModerationItem>().FindAsync(
                m => m.StoryId.HasValue && pageStoryIds.Contains(m.StoryId.Value) && !m.IsDeleted
                     && ((m.ItemType == ModerationItemType.ContentReport && m.Status == ModerationItemStatus.Archived)
                         || (m.ItemType == ModerationItemType.PublicStoryReview && m.Status == ModerationItemStatus.Rejected)),
                cancellationToken: cancellationToken))
            .GroupBy(m => m.StoryId!.Value)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(m => m.DecidedAt ?? m.CreatedAt).ThenByDescending(m => m.Id).First());

        var reviewRepo = unitOfWork.Repository<StoryIdeaReuseReview>();
        var reviewsByStory = reviewRepo is null
            ? new Dictionary<int, StoryIdeaReuseReview>()
            : (await reviewRepo.FindAsync(
                    r => pageStoryIds.Contains(r.StoryId) && !r.IsDeleted,
                    cancellationToken: cancellationToken))
                .GroupBy(r => r.StoryId)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderByDescending(r => r.ReviewedAt).ThenByDescending(r => r.Id).First());

        var userIds = pageStories.Select(s => s.AuthorUserId)
            .Concat(reviewsByStory.Values.Select(r => r.ReviewerUserId))
            .Distinct()
            .ToList();
        var users = userIds.Count > 0
            ? (await unitOfWork.Repository<UserAccount>().FindAsync(
                    u => userIds.Contains(u.Id), cancellationToken: cancellationToken))
                .ToDictionary(u => u.Id)
            : new Dictionary<int, UserAccount>();

        var numbers = await PublicVersionNumbers.LoadAsync(unitOfWork, pageStoryIds, cancellationToken);

        var items = pageStories.Select(s =>
        {
            modItems.TryGetValue(s.Id, out var decisionItem);
            reviewsByStory.TryGetValue(s.Id, out var currentReview);
            var violatedParts = ResolveViolatedParts(s, decisionItem);
            var targetVersionId = s.ModerationTargetVersionId ?? decisionItem?.TargetVersionId ?? decisionItem?.StoryVersionId;
            int? targetVersionNo = targetVersionId.HasValue && versions.TryGetValue(targetVersionId.Value, out var tv)
                ? numbers.GetValueOrDefault(tv.Id, tv.VersionNo)
                : null;
            var authorName = users.TryGetValue(s.AuthorUserId, out var author)
                ? ModerationQueuePolicy.DisplayName(author)
                : null;
            var reviewDto = currentReview is null
                ? null
                : ToReviewDto(currentReview, users.TryGetValue(currentReview.ReviewerUserId, out var reviewer)
                    ? ModerationQueuePolicy.DisplayName(reviewer)
                    : null);

            return new RemovalRecordSummaryDto(
                s.Id,
                s.Title,
                s.AuthorUserId,
                authorName,
                s.ArchivedAt,
                s.ArchivedReason?.ToString(),
                s.ModerationOutcome != StoryModerationOutcome.None
                    ? s.ModerationOutcome.ToString()
                    : StoryModerationOutcome.RemoveAndLock.ToString(),
                violatedParts,
                targetVersionId,
                targetVersionNo,
                ExtractDecisionReason(decisionItem),
                acceptedRequests.ContainsKey(s.Id),
                reviewDto);
        }).ToList();

        return new PagedResult<RemovalRecordSummaryDto>(items, totalCount, pageIndex, pageSize);
    }

    public async Task<SavedInputReviewDetailDto> GetSavedInputReviewAsync(
        int actorUserId,
        int storyId,
        CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(
            actorUserId,
            Permissions.Moderation.ReportReview,
            mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới xem được kiểm duyệt ý tưởng đầu vào.",
            cancellationToken: cancellationToken);

        var story = await LoadLockedCreatorStoryAsync(storyId, cancellationToken);
        var saved = await LoadLatestSavedInputAsync(story, cancellationToken);
        var decisionItem = await LoadLatestRemovalItemAsync(storyId, cancellationToken);
        var violatedParts = ResolveViolatedParts(story, decisionItem);

        var reviewRepo = unitOfWork.Repository<StoryIdeaReuseReview>();
        var reviews = reviewRepo is null
            ? []
            : (await reviewRepo.FindAsync(
                    r => r.StoryId == storyId && !r.IsDeleted,
                    cancellationToken: cancellationToken))
                .OrderByDescending(r => r.ReviewedAt)
                .ThenByDescending(r => r.Id)
                .ToList();

        var reviewerIds = reviews.Select(r => r.ReviewerUserId).Distinct().ToList();
        var reviewers = reviewerIds.Count > 0
            ? (await unitOfWork.Repository<UserAccount>().FindAsync(
                    u => reviewerIds.Contains(u.Id), cancellationToken: cancellationToken))
                .ToDictionary(u => u.Id)
            : new Dictionary<int, UserAccount>();

        var history = reviews.Select(r =>
        {
            reviewers.TryGetValue(r.ReviewerUserId, out var reviewer);
            return ToReviewDto(r, ModerationQueuePolicy.DisplayName(reviewer));
        }).ToList();

        var current = story.LatestIdeaReuseReviewId.HasValue
            ? history.FirstOrDefault(h => h.ReviewId == story.LatestIdeaReuseReviewId.Value) ?? history.FirstOrDefault()
            : history.FirstOrDefault();

        return new SavedInputReviewDetailDto(
            story.Id,
            story.Title,
            StoryModerationPolicy.IsRemovedAndLocked(story),
            saved != null,
            saved?.Dto,
            violatedParts,
            current,
            history);
    }

    public async Task<IdeaReuseReviewDto> ReviewSavedInputAsync(
        int actorUserId,
        int storyId,
        ReviewSavedInputRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var actor = await _accessPolicy.EnsureAsync(
            actorUserId,
            Permissions.Moderation.ReportReview,
            mode: AccessMode.Write,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới quyết định quyền dùng lại ý tưởng.",
            cancellationToken: cancellationToken);

        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0 || reason.Length > MaxReasonLength)
        {
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var story = await LoadLockedCreatorStoryAsync(storyId, cancellationToken);
            if (story.AuthorUserId == actor.Id)
            {
                throw new ForbiddenException("Bạn không thể tự duyệt quyền dùng lại ý tưởng cho truyện của chính mình.");
            }

            var saved = await LoadLatestSavedInputAsync(story, cancellationToken)
                ?? throw new ConflictException("SAVED_INPUT_MISSING", "SAVED_INPUT_MISSING");
            var decisionItem = await LoadLatestRemovalItemAsync(storyId, cancellationToken);
            var violatedParts = ResolveViolatedParts(story, decisionItem);

            if (request.AllowReuse)
            {
                if (violatedParts.Contains(StoryModerationParts.Input, StringComparer.OrdinalIgnoreCase))
                {
                    throw new ConflictException("IDEA_REUSE_INPUT_VIOLATED", "IDEA_REUSE_INPUT_VIOLATED");
                }
                if (!request.NoCopyrightInfringement || !request.NoBlockedSensitiveContent)
                {
                    throw new BadRequestException("IDEA_REUSE_CHECK_REQUIRED");
                }
            }

            var now = DateTime.UtcNow;
            var review = new StoryIdeaReuseReview
            {
                StoryId = story.Id,
                StoryGenerationRequestId = saved.Request.Id,
                ReviewedInputSnapshotJson = saved.Request.AcceptedInputJson!,
                NoCopyrightInfringement = request.NoCopyrightInfringement,
                NoBlockedSensitiveContent = request.NoBlockedSensitiveContent,
                IsAllowed = request.AllowReuse,
                ReviewerUserId = actor.Id,
                ReviewedAt = now,
                Reason = reason
            };

            var reviewRepo = unitOfWork.Repository<StoryIdeaReuseReview>();
            await reviewRepo.AddAsync(review, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            var beforeAllowed = story.IdeaReuseAllowed;
            var beforeReviewId = story.LatestIdeaReuseReviewId;
            story.IdeaReuseAllowed = request.AllowReuse;
            story.LatestIdeaReuseReviewId = review.Id;
            unitOfWork.Repository<Story>().Update(story);

            await auditLogWriter.LogAsync(
                actor.Id,
                "StoryIdeaReuseReviewed",
                nameof(StoryIdeaReuseReview),
                review.Id,
                beforeState: new { ideaReuseAllowed = beforeAllowed, latestIdeaReuseReviewId = beforeReviewId },
                afterState: new
                {
                    storyId = story.Id,
                    storyGenerationRequestId = saved.Request.Id,
                    noCopyrightInfringement = review.NoCopyrightInfringement,
                    noBlockedSensitiveContent = review.NoBlockedSensitiveContent,
                    isAllowed = review.IsAllowed,
                    reason = review.Reason
                },
                cancellationToken: cancellationToken);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);

            return ToReviewDto(review, ModerationQueuePolicy.DisplayName(actor));
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<Story> LoadLockedCreatorStoryAsync(int storyId, CancellationToken cancellationToken)
    {
        var story = await unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
        if (story is null || story.IsDeleted || story.Scope != StoryScope.Creator)
        {
            throw new NotFoundException("Story", storyId);
        }
        if (!StoryModerationPolicy.IsRemovedAndLocked(story))
        {
            throw new BadRequestException("IDEA_REUSE_STORY_NOT_LOCKED", "IDEA_REUSE_STORY_NOT_LOCKED");
        }
        return story;
    }

    private async Task<ModerationItem?> LoadLatestRemovalItemAsync(int storyId, CancellationToken cancellationToken)
    {
        var items = await unitOfWork.Repository<ModerationItem>().FindAsync(
            m => m.StoryId == storyId && !m.IsDeleted
                 && ((m.ItemType == ModerationItemType.ContentReport && m.Status == ModerationItemStatus.Archived)
                     || (m.ItemType == ModerationItemType.PublicStoryReview && m.Status == ModerationItemStatus.Rejected)),
            cancellationToken: cancellationToken);
        return items.OrderByDescending(m => m.DecidedAt ?? m.CreatedAt).ThenByDescending(m => m.Id).FirstOrDefault();
    }

    private sealed record SavedInputRecord(StoryGenerationRequest Request, CreatorSavedStoryInputDto Dto);

    private async Task<SavedInputRecord?> LoadLatestSavedInputAsync(Story story, CancellationToken cancellationToken)
    {
        if (story.Source != StorySource.Ai) return null;
        var repo = unitOfWork.Repository<StoryGenerationRequest>();
        if (repo is null) return null;
        var requests = await repo.FindAsync(
            r => r.StoryId == story.Id && !r.IsDeleted
                 && r.Status == GenerationInputStatus.InputAccepted && r.AcceptedInputJson != null,
            cancellationToken: cancellationToken);
        foreach (var req in requests.OrderByDescending(r => r.Id))
        {
            var dto = TryParseSavedInput(req.AcceptedInputJson);
            if (dto != null)
            {
                return new SavedInputRecord(req, dto);
            }
        }
        return null;
    }

    private async Task<Dictionary<int, SavedInputRecord>> LoadAcceptedRequestsByStoryAsync(
        IReadOnlyCollection<int> storyIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, SavedInputRecord>();
        var repo = unitOfWork.Repository<StoryGenerationRequest>();
        if (repo is null || storyIds.Count == 0) return result;
        var requests = await repo.FindAsync(
            r => storyIds.Contains(r.StoryId) && !r.IsDeleted
                 && r.Status == GenerationInputStatus.InputAccepted && r.AcceptedInputJson != null,
            cancellationToken: cancellationToken);
        foreach (var group in requests.GroupBy(r => r.StoryId))
        {
            foreach (var req in group.OrderByDescending(r => r.Id))
            {
                var dto = TryParseSavedInput(req.AcceptedInputJson);
                if (dto != null)
                {
                    result[group.Key] = new SavedInputRecord(req, dto);
                    break;
                }
            }
        }
        return result;
    }

    private static CreatorSavedStoryInputDto? TryParseSavedInput(string? acceptedInputJson)
    {
        if (string.IsNullOrWhiteSpace(acceptedInputJson)) return null;
        try
        {
            var snapshot = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(acceptedInputJson, JsonOptions);
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Topic)) return null;
            return new CreatorSavedStoryInputDto(
                snapshot.Topic,
                snapshot.Lesson ?? string.Empty,
                snapshot.Genre,
                snapshot.Characters ?? [],
                snapshot.Setting);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string> ResolveViolatedParts(Story story, ModerationItem? item)
    {
        var parts = StoryModerationParts.Parse(story.ViolatedPartsJson);
        if (parts.Count > 0) return parts;
        return item is null ? [] : StoryModerationParts.Parse(item.ViolatedPartsJson);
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

    private static IdeaReuseReviewDto ToReviewDto(StoryIdeaReuseReview review, string? reviewerName) => new(
        review.Id,
        review.StoryId,
        review.StoryGenerationRequestId,
        review.NoCopyrightInfringement,
        review.NoBlockedSensitiveContent,
        review.IsAllowed,
        review.ReviewerUserId,
        reviewerName,
        review.ReviewedAt,
        review.Reason);
}
