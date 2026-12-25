using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ContentReports.DTOs;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Application.Features.ContentReports;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;

namespace StoryPlatform.Application.Features.ContentReports.Services;

public partial class ContentReportReviewService : IContentReportReviewService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly INotificationService _notificationService;
    private readonly IStoryArchiveConsequences _archiveConsequences;
    private readonly IAccessPolicy _accessPolicy;
    private readonly IRealtimeActivityPublisher? _activityPublisher;
    private readonly IMediaStorage? _mediaStorage;
    private readonly ILogger<ContentReportReviewService>? _logger;
    private readonly IReadOnlyList<IStoryArchiveHandler> _archiveHandlers;
    private readonly IAccountAiActivityService? _aiActivity;
    private readonly IStoryCoverResolver? _coverResolver;
    private readonly ISystemSettingsProvider _settings;
    private static readonly TimeSpan ReviewMediaUrlLifetime = TimeSpan.FromHours(1);
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];

    public ContentReportReviewService(
        IUnitOfWork unitOfWork,
        IAuditLogWriter auditLogWriter,
        INotificationService notificationService,
        IStoryArchiveConsequences archiveConsequences,
        IAccessPolicy? accessPolicy = null,
        IRealtimeActivityPublisher? activityPublisher = null,
        IMediaStorage? mediaStorage = null,
        ILogger<ContentReportReviewService>? logger = null,
        IEnumerable<IStoryArchiveHandler>? archiveHandlers = null,
        IAccountAiActivityService? aiActivity = null,
        IStoryCoverResolver? coverResolver = null,
        ISystemSettingsProvider? settings = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _auditLogWriter = auditLogWriter;
        _notificationService = notificationService;
        _archiveConsequences = archiveConsequences;
        _activityPublisher = activityPublisher;
        _mediaStorage = mediaStorage;
        _logger = logger;
        _archiveHandlers = archiveHandlers?.ToList() ?? [];
        _aiActivity = aiActivity;
        _coverResolver = coverResolver;
        _settings = settings ?? new SystemSettingsProvider(unitOfWork);
    }

    private sealed record ReportContext(
        UserAccount Actor, ModerationItem Item, ContentReport Report, Story Story);

    public async Task<ContentReportDetailDto> GetDetailAsync(
        int actorUserId, int itemId, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var story = context.Story;
        var report = context.Report;

        string? nickname = null;
        if (story.ChildProfileId.HasValue)
        {
            var child = await _unitOfWork.Repository<ChildProfile>()
                .GetByIdAsync(story.ChildProfileId.Value, cancellationToken);
            nickname = child?.Nickname;
        }

        string? Mask(string? text) => ModeratorTextMasker.Mask(text, nickname);

        StoryVersion? version = null;
        if (report.StoryVersionId.HasValue)
        {
            var candidate = await _unitOfWork.Repository<StoryVersion>()
                .GetByIdAsync(report.StoryVersionId.Value, cancellationToken);
            if (candidate != null && !candidate.IsDeleted && candidate.StoryId == story.Id)
            {
                version = candidate;
            }
        }

        var snapshot = version == null
            ? null
            : await PublicVersionSnapshot.LoadAsync(_unitOfWork, version, cancellationToken);

        var detail = new ContentReportDetailDto
        {
            MinorRevisionDeadlineDays = await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionDeadlineDays, cancellationToken),
            ReadingMediaOnly = StoryModerationPolicy.IsReadingMediaOnly(story),
            ItemId = context.Item.Id,
            ReportId = report.Id,
            Reason = report.Reason.ToString(),
            Description = Mask(report.Description),
            AttachmentUrl = report.AttachmentUrl,
            IsReviewItem = report.IsReviewItem,
            ItemStatus = context.Item.Status.ToString(),
            CreatedAt = report.CreatedAt,
            Story = ReportedContentBuilder.BuildStory(
                story,
                await ReportedContentBuilder.LoadLabelsAsync(_unitOfWork, story.Id, cancellationToken),
                Mask)
        };

        await FillSubmitterIdentitiesAsync(detail, report, story, cancellationToken);

        if (version != null && snapshot != null)
        {
            detail.Version = ReportedContentBuilder.BuildVersion(version, Mask,
                await PublicVersionNumbers.LoadAsync(_unitOfWork, [story.Id], cancellationToken));
            detail.Scenes = ReportedContentBuilder.BuildScenes(snapshot, Mask);
            detail.Vocabulary = ReportedContentBuilder.BuildVocabulary(snapshot, Mask);
            detail.Quizzes = ReportedContentBuilder.BuildQuizzes(snapshot, Mask);
            detail.Listening = ReportedContentBuilder.BuildListening(snapshot, Mask);
            await ReportedContentBuilder.SignMediaUrlsAsync(
                _mediaStorage, _logger, detail.Scenes, detail.Listening, ReviewMediaUrlLifetime, cancellationToken);
        }

        detail.Findings = await ModerationFindingService.ToViewerDtosAsync(
            await new ModerationFindingService(_unitOfWork).ListForItemAsync(context.Item.Id, cancellationToken),
            _mediaStorage, ReviewMediaUrlLifetime, _logger, _coverResolver, cancellationToken);

        await _auditLogWriter.LogAsync(
            context.Actor.Id,
            "ContentReportOpened",
            nameof(ModerationItem),
            context.Item.Id,
            beforeState: null,
            afterState: new { reportId = report.Id, storyId = story.Id, storyVersionId = version?.Id },
            cancellationToken: cancellationToken);

        return detail;
    }

    /// <summary>
    /// Chỉ lộ danh tính không phải phụ huynh: Moderator tạo yêu cầu rà soát và Creator tác giả truyện công khai.
    /// Phụ huynh báo cáo và tác giả truyện riêng của gia đình luôn ẩn.
    /// </summary>
    private async Task FillSubmitterIdentitiesAsync(
        ContentReportDetailDto detail, ContentReport report, Story story, CancellationToken cancellationToken)
    {
        var users = _unitOfWork.Repository<UserAccount>();
        if (report.IsReviewItem)
        {
            var requester = await users.GetByIdAsync(report.ReporterUserId, cancellationToken);
            detail.RequestedByUserId = report.ReporterUserId;
            detail.RequestedByName = ModerationQueuePolicy.DisplayName(requester);
        }

        if (story.Scope == StoryScope.Creator)
        {
            var author = await users.GetByIdAsync(story.AuthorUserId, cancellationToken);
            detail.Story.AuthorUserId = story.AuthorUserId;
            detail.Story.AuthorName = ModerationQueuePolicy.DisplayName(author);
        }
    }

    /// <summary>Cổng chung: chỉ Moderator đang hoạt động, với mục đang do chính mình nhận và còn hạn.</summary>
    private async Task<ReportContext> LoadClaimedContextAsync(
        int actorUserId, int itemId, CancellationToken cancellationToken)
    {
        var actor = await _accessPolicy.EnsureAsync(
            actorUserId, Permissions.Moderation.ReportReview, mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới xử lý được báo cáo.",
            cancellationToken: cancellationToken);

        var item = await _unitOfWork.Repository<ModerationItem>()
            .GetByIdAsync(itemId, cancellationToken);
        if (item == null || item.IsDeleted)
        {
            throw new NotFoundException("Mục kiểm duyệt", itemId);
        }

        if (item.ItemType != ModerationItemType.ContentReport)
        {
            throw new BadRequestException("Mục này không phải mục xử lý báo cáo.");
        }

        if (item.Status != ModerationItemStatus.Claimed || item.ClaimedByUserId != actor.Id)
        {
            throw new ForbiddenException("Bạn chỉ được đọc mục đang do chính mình nhận.");
        }

        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
        if (ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow))
        {
            throw new ConflictException(ModerationQueuePolicy.ClaimExpiredMessage(claimHours));
        }

        return await BuildContextAsync(actor, item, ContentReportStatus.Pending, cancellationToken);
    }

    private async Task<ReportContext> BuildContextAsync(
        UserAccount actor, ModerationItem item, ContentReportStatus expectedReportStatus,
        CancellationToken cancellationToken)
    {
        if (item.ContentReportId == null)
        {
            throw new BadRequestException("Mục chưa gắn báo cáo để xử lý.");
        }

        var report = await _unitOfWork.Repository<ContentReport>()
            .GetByIdAsync(item.ContentReportId.Value, cancellationToken);
        if (report == null || report.IsDeleted)
        {
            throw new NotFoundException("Report", item.ContentReportId.Value);
        }

        if (report.Status != expectedReportStatus)
        {
            throw new ConflictException("Report này đã được xử lý.");
        }

        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(report.StoryId, cancellationToken);
        if (story == null || story.IsDeleted)
        {
            throw new NotFoundException("Truyện", report.StoryId);
        }

        return new ReportContext(actor, item, report, story);
    }
}
