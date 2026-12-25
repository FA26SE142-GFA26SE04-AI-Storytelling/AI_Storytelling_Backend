using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.StoryRatings.DTOs;
using StoryPlatform.Application.Features.StoryRatings.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;

namespace StoryPlatform.Application.Features.StoryRatings.Services;

/// <summary>Moderator xử lý mục StoryRating đang giữ: duyệt (hiện / giữ đánh giá) hoặc ẩn đánh giá.</summary>
public class StoryRatingModerationService : IStoryRatingModerationService
{
    public const string DecisionApproved = "Approved";
    public const string DecisionHidden = "Hidden";
    public const string DecisionRemoved = "Removed";
    public const string RemovedClosedReason = "RemovedByModerator";

    private readonly IUnitOfWork _unitOfWork;
    private readonly INotificationService _notifications;
    private readonly IAuditLogWriter _audit;
    private readonly IAccessPolicy _accessPolicy;
    private readonly IRealtimeActivityPublisher? _activityPublisher;
    private readonly ISystemSettingsProvider _settings;
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];

    public StoryRatingModerationService(
        IUnitOfWork unitOfWork, INotificationService notifications, IAuditLogWriter audit,
        IAccessPolicy? accessPolicy = null,
        IRealtimeActivityPublisher? activityPublisher = null,
        ISystemSettingsProvider? settings = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _notifications = notifications;
        _audit = audit;
        _activityPublisher = activityPublisher;
        _settings = settings ?? new SystemSettingsProvider(unitOfWork);
    }

    private sealed record Context(UserAccount Actor, ModerationItem Item, StoryRating Rating, Story Story);

    public async Task<StoryRatingModerationDetailDto> GetDetailAsync(
        int actorUserId, int itemId, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedAsync(actorUserId, itemId, cancellationToken);
        var reviewer = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(context.Rating.ReviewerUserId, cancellationToken);
        var reports = await _unitOfWork.Repository<StoryRatingReport>().FindAsync(
            report => report.ModerationItemId == context.Item.Id && !report.IsDeleted,
            cancellationToken: cancellationToken);
        var (source, reasonCode) = ReadFlags(context.Item.Flags);

        await _audit.LogAsync(
            context.Actor.Id, "StoryRatingOpened", nameof(ModerationItem), context.Item.Id,
            beforeState: null, afterState: new { ratingId = context.Rating.Id },
            cancellationToken: cancellationToken);

        return new StoryRatingModerationDetailDto
        {
            ItemId = context.Item.Id,
            RatingId = context.Rating.Id,
            StoryId = context.Story.Id,
            StoryTitle = context.Story.Title,
            ReviewerName = StoryRatingRules.FormatReviewerName(reviewer),
            Rating = context.Rating.Rating,
            Comment = context.Rating.Comment,
            RatingStatus = context.Rating.Status.ToString(),
            HoldSource = source,
            ScreeningReasonCode = reasonCode,
            Reports = reports
                .OrderBy(report => report.CreatedAt)
                .Select(report => new StoryRatingReportItemDto
                {
                    Reason = report.Reason.ToString(), Note = report.Note, CreatedAt = report.CreatedAt
                })
                .ToList(),
            CreatedAt = context.Rating.CreatedAt,
            UpdatedAt = context.Rating.UpdatedAt
        };
    }

    public Task<StoryRatingDecisionResultDto> ApproveAsync(
        int actorUserId, int itemId, CancellationToken cancellationToken = default) =>
        DecideAsync(actorUserId, itemId, hide: false, reason: null, cancellationToken);

    public Task<StoryRatingDecisionResultDto> HideAsync(
        int actorUserId, int itemId, HideStoryRatingRequestDto request, CancellationToken cancellationToken = default)
    {
        var reason = request?.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            throw new BadRequestException("Lý do ẩn đánh giá là bắt buộc.");
        }

        if (reason.Length > StoryRatingRules.MaxHiddenReasonLength)
        {
            throw new BadRequestException("Lý do ẩn đánh giá tối đa 1000 ký tự.");
        }

        return DecideAsync(actorUserId, itemId, hide: true, reason, cancellationToken);
    }

    public async Task<PagedResult<ModeratorStoryRatingDto>> ListPublishedAsync(
        int actorUserId, ModeratorStoryRatingQueryDto query, CancellationToken cancellationToken = default)
    {
        await RequireModeratorAsync(actorUserId, cancellationToken);
        var stars = query.Rating;
        if (stars is < StoryRatingRules.MinRating or > StoryRatingRules.MaxRating)
        {
            throw new BadRequestException("Số sao phải từ 1 đến 5.");
        }

        var storyId = query.StoryId;
        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);
        var (rows, total) = await _unitOfWork.Repository<StoryRating>().GetPagedAsync(
            pageIndex, pageSize,
            rating => rating.Status == StoryRatingStatus.Published && !rating.IsDeleted
                      && (storyId == null || rating.StoryId == storyId)
                      && (stars == null || rating.Rating == stars),
            source => source.OrderByDescending(rating => rating.UpdatedAt ?? rating.CreatedAt).ThenByDescending(rating => rating.Id),
            cancellationToken: cancellationToken);

        var storyIds = rows.Select(rating => rating.StoryId).Distinct().ToList();
        var reviewerIds = rows.Select(rating => rating.ReviewerUserId).Distinct().ToList();
        var ratingIds = rows.Select(rating => rating.Id).ToList();
        var stories = (await _unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken)).ToDictionary(story => story.Id);
        var reviewers = (await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => reviewerIds.Contains(user.Id), cancellationToken: cancellationToken)).ToDictionary(user => user.Id);
        var openReports = await _unitOfWork.Repository<StoryRatingReport>().FindAsync(
            report => ratingIds.Contains(report.StoryRatingId) && report.Status == StoryRatingReportStatus.Open && !report.IsDeleted,
            cancellationToken: cancellationToken);

        var items = rows.Select(rating => new ModeratorStoryRatingDto
        {
            RatingId = rating.Id,
            StoryId = rating.StoryId,
            StoryTitle = stories.GetValueOrDefault(rating.StoryId)?.Title,
            ReviewerName = StoryRatingRules.FormatReviewerName(reviewers.GetValueOrDefault(rating.ReviewerUserId)),
            Rating = rating.Rating,
            Comment = rating.Comment,
            CreatedAt = rating.CreatedAt,
            UpdatedAt = rating.UpdatedAt,
            OpenReportCount = openReports.Count(report => report.StoryRatingId == rating.Id)
        }).ToList();
        return new PagedResult<ModeratorStoryRatingDto>(items, total, pageIndex, pageSize);
    }

    public async Task<StoryRatingRemovalResultDto> RemoveAsync(
        int actorUserId, int ratingId, RemoveStoryRatingRequestDto request, CancellationToken cancellationToken = default)
    {
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);
        var reason = request?.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            throw new BadRequestException("Lý do xóa đánh giá là bắt buộc.");
        }

        if (reason.Length > StoryRatingRules.MaxHiddenReasonLength)
        {
            throw new BadRequestException("Lý do xóa đánh giá tối đa 1000 ký tự.");
        }

        var rating = await _unitOfWork.Repository<StoryRating>().GetByIdAsync(ratingId, cancellationToken);
        if (rating == null || rating.IsDeleted)
        {
            throw new NotFoundException("Đánh giá", ratingId);
        }

        var now = DateTime.UtcNow;
        var before = rating.Status;
        ModerationItem? item = null;
        IReadOnlyList<StoryRatingReport> openReports = Array.Empty<StoryRatingReport>();
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            rating.IsDeleted = true;
            rating.HiddenReason = reason;
            rating.ModeratedByUserId = actor.Id;
            rating.ModeratedAt = now;
            _unitOfWork.Repository<StoryRating>().Update(rating);

            var reports = _unitOfWork.Repository<StoryRatingReport>();
            openReports = await reports.FindAsync(
                report => report.StoryRatingId == rating.Id && report.Status == StoryRatingReportStatus.Open && !report.IsDeleted,
                cancellationToken: cancellationToken);
            foreach (var report in openReports)
            {
                report.Status = StoryRatingReportStatus.Hidden;
                report.ResolvedAt = now;
                reports.Update(report);
            }

            // FirstOrDefaultAsync đọc không theo dõi; lấy lại bằng GetByIdAsync để RowVersion so đúng giá trị gốc.
            var items = _unitOfWork.Repository<ModerationItem>();
            var open = await items.FirstOrDefaultAsync(
                candidate => candidate.ItemType == ModerationItemType.StoryRating
                             && candidate.StoryRatingId == rating.Id
                             && !candidate.IsDeleted
                             && (candidate.Status == ModerationItemStatus.Pending || candidate.Status == ModerationItemStatus.Claimed),
                cancellationToken: cancellationToken);
            item = open == null ? null : await items.GetByIdAsync(open.Id, cancellationToken);
            if (item != null)
            {
                item.Status = ModerationItemStatus.Rejected;
                item.DecidedByUserId = actor.Id;
                item.DecidedAt = now;
                item.DecisionReason = reason;
                item.ClosedReason = RemovedClosedReason;
                item.RowVersion += 1;
                items.Update(item);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _notifications.CreateAsync(
                rating.ReviewerUserId,
                NotificationType.StoryRatingModerated,
                JsonSerializer.Serialize(new { storyId = rating.StoryId, ratingId = rating.Id, decision = DecisionRemoved, reason }),
                cancellationToken);
            await _audit.LogAsync(
                actor.Id, "StoryRatingRemovedByModerator", nameof(StoryRating), rating.Id,
                beforeState: new { status = before.ToString() },
                afterState: new { deleted = true, reason, closedItemId = item?.Id, reports = openReports.Count },
                cancellationToken: cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        if (_activityPublisher != null)
        {
            if (item != null)
            {
                await _activityPublisher.PublishToRolesAsync(
                    StaffRoles,
                    new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, "closed", item.Id, rating.StoryId,
                        nameof(ModerationItemType.StoryRating), actor.Id),
                    cancellationToken);
            }

            if (before == StoryRatingStatus.Published)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "rating_deleted", rating.Id, rating.StoryId, null, actor.Id),
                    cancellationToken);
            }
        }

        return new StoryRatingRemovalResultDto { RatingId = rating.Id, RemovedAt = now, ClosedReportCount = openReports.Count };
    }

    private Task<UserAccount> RequireModeratorAsync(int actorUserId, CancellationToken cancellationToken) =>
        _accessPolicy.EnsureAsync(
            actorUserId, Permissions.Moderation.RatingModerate, mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới kiểm duyệt được đánh giá.",
            cancellationToken: cancellationToken);

    private async Task<StoryRatingDecisionResultDto> DecideAsync(
        int actorUserId, int itemId, bool hide, string? reason, CancellationToken cancellationToken)
    {
        var (actor, item, rating, story) = await LoadClaimedAsync(actorUserId, itemId, cancellationToken);
        var now = DateTime.UtcNow;
        var before = rating.Status;
        var wasPending = before == StoryRatingStatus.PendingModeration;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            if (hide)
            {
                rating.Status = StoryRatingStatus.Hidden;
                rating.HiddenReason = reason;
            }
            else if (wasPending)
            {
                rating.Status = StoryRatingStatus.Published;
                rating.HiddenReason = null;
            }

            rating.ModeratedByUserId = actor.Id;
            rating.ModeratedAt = now;
            _unitOfWork.Repository<StoryRating>().Update(rating);

            var reports = _unitOfWork.Repository<StoryRatingReport>();
            var openReports = await reports.FindAsync(
                report => report.ModerationItemId == item.Id && report.Status == StoryRatingReportStatus.Open && !report.IsDeleted,
                cancellationToken: cancellationToken);
            foreach (var report in openReports)
            {
                report.Status = hide ? StoryRatingReportStatus.Hidden : StoryRatingReportStatus.Approved;
                report.ResolvedAt = now;
                reports.Update(report);
            }

            item.Status = hide ? ModerationItemStatus.Rejected : ModerationItemStatus.Approved;
            item.DecidedByUserId = actor.Id;
            item.DecidedAt = now;
            item.DecisionReason = reason;
            item.RowVersion += 1;
            _unitOfWork.Repository<ModerationItem>().Update(item);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            if (hide || wasPending)
            {
                await _notifications.CreateAsync(
                    rating.ReviewerUserId,
                    NotificationType.StoryRatingModerated,
                    JsonSerializer.Serialize(new
                    {
                        storyId = story.Id,
                        ratingId = rating.Id,
                        decision = hide ? DecisionHidden : DecisionApproved,
                        reason
                    }),
                    cancellationToken);
            }

            if (!hide && wasPending)
            {
                await _notifications.CreateAsync(
                    story.AuthorUserId,
                    NotificationType.StoryRatingPublished,
                    JsonSerializer.Serialize(new { storyId = story.Id, ratingId = rating.Id, rating = rating.Rating }),
                    cancellationToken);
            }

            await _audit.LogAsync(
                actor.Id, hide ? "StoryRatingHidden" : "StoryRatingApproved", nameof(ModerationItem), item.Id,
                beforeState: new { ratingStatus = before.ToString() },
                afterState: new { ratingStatus = rating.Status.ToString(), ratingId = rating.Id, reason, reports = openReports.Count },
                cancellationToken: cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        if (_activityPublisher != null)
        {
            await _activityPublisher.PublishToRolesAsync(
                StaffRoles,
                new RealtimeActivityEvent(
                    RealtimeTopics.ModerationQueue, hide ? "hidden" : "approved", item.Id, story.Id,
                    nameof(ModerationItemType.StoryRating), actor.Id),
                cancellationToken);
            if (hide || wasPending)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "rating_updated", rating.Id, story.Id, null, actor.Id),
                    cancellationToken);
            }
        }

        return new StoryRatingDecisionResultDto
        {
            ItemId = item.Id,
            RatingId = rating.Id,
            Decision = hide ? DecisionHidden : DecisionApproved,
            RatingStatus = rating.Status.ToString(),
            DecidedAt = now
        };
    }

    /// <summary>Cổng chung: Moderator đang hoạt động, mục StoryRating đang do chính mình giữ và còn hạn.</summary>
    private async Task<Context> LoadClaimedAsync(int actorUserId, int itemId, CancellationToken cancellationToken)
    {
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);

        var item = await _unitOfWork.Repository<ModerationItem>().GetByIdAsync(itemId, cancellationToken);
        if (item == null || item.IsDeleted)
        {
            throw new NotFoundException("Mục kiểm duyệt", itemId);
        }

        if (item.ItemType != ModerationItemType.StoryRating || item.StoryRatingId == null)
        {
            throw new BadRequestException("Mục này không phải mục kiểm duyệt đánh giá.");
        }

        if (item.Status != ModerationItemStatus.Claimed || item.ClaimedByUserId != actor.Id)
        {
            throw new ForbiddenException("Bạn chỉ được xử lý mục đang do chính mình nhận.");
        }

        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
        if (ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow))
        {
            throw new ConflictException(ModerationQueuePolicy.ClaimExpiredMessage(claimHours));
        }

        var rating = await _unitOfWork.Repository<StoryRating>().GetByIdAsync(item.StoryRatingId.Value, cancellationToken);
        if (rating == null || rating.IsDeleted)
        {
            throw new ConflictException("Đánh giá đã bị người viết xóa.");
        }

        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(rating.StoryId, cancellationToken)
                    ?? throw new NotFoundException("Truyện", rating.StoryId);
        return new Context(actor, item, rating, story);
    }

    private static (string Source, string? ReasonCode) ReadFlags(string? flags)
    {
        if (string.IsNullOrWhiteSpace(flags))
        {
            return (StoryRatingService.SourceReport, null);
        }

        using var json = JsonDocument.Parse(flags);
        var root = json.RootElement;
        var source = root.TryGetProperty("source", out var sourceValue) && sourceValue.ValueKind == JsonValueKind.String
            ? sourceValue.GetString()!
            : StoryRatingService.SourceReport;
        var reasonCode = root.TryGetProperty("reasonCode", out var codeValue) && codeValue.ValueKind == JsonValueKind.String
            ? codeValue.GetString()
            : null;
        return (source, reasonCode);
    }
}
