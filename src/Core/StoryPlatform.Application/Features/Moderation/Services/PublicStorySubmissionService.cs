using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.ParentCommunity;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

public class PublicStorySubmissionService : IPublicStorySubmissionService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IModerationQueueService _queueService;
    private readonly IMediaReadinessService _mediaReadinessService;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IGrayZoneEvaluator? _moderation;
    private readonly ITokenQuotaService? _tokenQuotaService;
    private readonly IRealtimeActivityPublisher? _activityPublisher;
    private readonly INotificationService? _notificationService;
    private readonly INotificationRealtimePublisher? _notificationPublisher;
    private readonly IAccessPolicy _accessPolicy;
    private readonly ILogger<PublicStorySubmissionService>? _logger;
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];

    public PublicStorySubmissionService(
        IUnitOfWork unitOfWork,
        IModerationQueueService queueService,
        IMediaReadinessService mediaReadinessService,
        IAuditLogWriter auditLogWriter, IGrayZoneEvaluator? moderation = null,
        ITokenQuotaService? tokenQuotaService = null,
        IRealtimeActivityPublisher? activityPublisher = null,
        INotificationService? notificationService = null,
        INotificationRealtimePublisher? notificationPublisher = null,
        IAccessPolicy? accessPolicy = null,
        ILogger<PublicStorySubmissionService>? logger = null)
    {
        _unitOfWork = unitOfWork;
        _queueService = queueService;
        _mediaReadinessService = mediaReadinessService;
        _auditLogWriter = auditLogWriter; _moderation = moderation;
        _tokenQuotaService = tokenQuotaService;
        _activityPublisher = activityPublisher;
        _notificationService = notificationService;
        _notificationPublisher = notificationPublisher;
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _logger = logger;
    }

    public async Task<PublicStorySubmissionResultDto> SubmitAsync(int actorUserId, SubmitPublicStoryRequestDto request, CancellationToken cancellationToken = default)
    {
        var (result, notices) = await WithStoryLockAsync(request.StoryId, () => SubmitLockedAsync(actorUserId, request, waiveSubmitQuota: false, eventId: null, cancellationToken), cancellationToken);
        await PublishSubmissionActivityAsync("submitted", result, actorUserId, cancellationToken);
        await PublishNoticesAsync(notices, result.ItemId, cancellationToken);
        return result;
    }

    public async Task<PublicStorySubmissionResultDto> SubmitForEventAsync(int actorUserId, SubmitPublicStoryRequestDto request, bool waiveSubmitQuota, int eventId, CancellationToken cancellationToken = default)
    {
        var (result, notices) = await WithStoryLockAsync(request.StoryId, () => SubmitLockedAsync(actorUserId, request, waiveSubmitQuota, eventId, cancellationToken), cancellationToken);
        if (!_unitOfWork.HasActiveTransaction)
        {
            await PublishSubmissionActivityAsync("submitted", result, actorUserId, cancellationToken);
            await PublishNoticesAsync(notices, result.ItemId, cancellationToken);
        }
        return result;
    }

    public async Task<PublicStorySubmissionResultDto> SubmitForParentAsync(int parentUserId, SubmitPublicStoryRequestDto request, ParentPublishConsent consent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consent);
        var (result, notices) = await WithStoryLockAsync(request.StoryId, () => SubmitLockedAsync(parentUserId, request, waiveSubmitQuota: false, eventId: null, cancellationToken, consent), cancellationToken);
        await PublishSubmissionActivityAsync("submitted", result, parentUserId, cancellationToken);
        await PublishNoticesAsync(notices, result.ItemId, cancellationToken);
        return result;
    }

    /// <param name="consent">Chỉ có ở luồng phụ huynh; null thì tác giả phải là Content Creator.</param>
    private async Task<(PublicStorySubmissionResultDto Result, List<(int RecipientId, NotificationDto Notice)> Notices)> SubmitLockedAsync(
        int actorUserId,
        SubmitPublicStoryRequestDto request,
        bool waiveSubmitQuota,
        int? eventId,
        CancellationToken cancellationToken = default,
        ParentPublishConsent? consent = null)
    {
        var actor = await RequireAuthorAsync(actorUserId,
            consent is null ? UserRole.ContentCreator : UserRole.User, cancellationToken);
        var story = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(x => x.Id == request.StoryId, cancellationToken: cancellationToken);
        if (story == null || story.Scope != StoryScope.Creator || story.WorkspaceRemovedAt != null)
        {
            throw new NotFoundException("Truyện", request.StoryId);
        }
        if (story.AuthorUserId != actor.Id)
        {
            // Phụ huynh nhận 404 để không lộ truyện của gia đình khác là truyện có thật.
            if (consent is not null) throw new NotFoundException("Truyện", request.StoryId);
            throw new ForbiddenException("Bạn chỉ được gửi duyệt truyện do chính mình tạo.");
        }
        if (consent is { ConsentToPublish: false })
        {
            throw new BadRequestException("Bạn cần đồng ý công khai truyện trước khi gửi duyệt.");
        }
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        if (story.Status == StoryStatus.Rejected)
        {
            throw new ConflictException("CREATOR_PUBLICATION_LOCKED", "CREATOR_PUBLICATION_LOCKED");
        }
        if (story.Status != StoryStatus.Ready)
        {
            throw new BadRequestException(
                "Truyện chưa sẵn sàng (chưa tạo xong media) nên chưa thể gửi duyệt.");
        }

        // Ảnh bìa là một phần của bài đăng công khai: Creator phải chọn bìa (từ tranh trong truyện) trước khi gửi duyệt.
        if (string.IsNullOrWhiteSpace(story.CoverImageUrl))
        {
            throw new BadRequestException("Truyện cần có ảnh bìa trước khi gửi duyệt. Hãy chọn một tranh làm ảnh bìa rồi gửi lại.");
        }

        var version = await _unitOfWork.Repository<StoryVersion>()
                          .FirstOrDefaultAsync(x => x.Id == request.StoryVersionId, cancellationToken: cancellationToken)
                      ?? throw new NotFoundException("Phiên bản truyện", request.StoryVersionId);
        if (version.StoryId != story.Id)
        {
            throw new BadRequestException("Phiên bản không thuộc truyện này.");
        }

        if (!version.IsCurrent || story.IsPublished) throw new ConflictException("CURRENT_UNPUBLISHED_VERSION_REQUIRED");
        // Kiểm trong khóa truyện, trên đúng phiên bản đang gửi: sửa mô tả song song không lọt qua được.
        var personalInfoWarnings = consent is null ? 0 : await EnsurePersonalInfoHandledAsync(story, version, consent, cancellationToken);
        if (!StoryPlatform.Application.Features.MediaGeneration.Services.MediaPackageConfirmation.IsConfirmed(version))
            throw new ConflictException("MEDIA_PACKAGE_CONFIRMATION_REQUIRED");
        if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(x => x.StoryId == story.Id &&
            (x.Status == GenerationJobStatus.Pending || x.Status == GenerationJobStatus.Processing), cancellationToken))
            throw new ConflictException("GENERATION_JOB_ACTIVE");
        if (await _unitOfWork.Repository<ModerationItem>().ExistsAsync(x => x.ItemType == ModerationItemType.PublicStoryRemoval &&
            x.StoryId == story.Id && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), cancellationToken))
            throw new ConflictException("REMOVAL_REQUEST_PENDING");
        var labels = await PublicStoryLabels.NormalizeAsync(_unitOfWork, request.ContentCategoryIds, cancellationToken);
        await new ModerationFindingService(_unitOfWork).EnsureLatestRoundAnsweredAsync(story.Id, cancellationToken);
        var returned = await FindReturnedItemAsync(story.Id, cancellationToken);
        var labelsOnly = returned != null && returned.StoryVersionId == version.Id
            && returned.ItemType == ModerationItemType.PublicStoryReview
            && returned.Status == ModerationItemStatus.ChangesRequested
            && PublicStoryLabels.HasOnlyMetadataFeedback(returned.Feedback);
        if (labelsOnly && labels.SequenceEqual(PublicStoryLabels.Parse(returned!.ProposedContentCategoryIds)))
            throw new BadRequestException("Bộ nhãn chưa thay đổi so với lần bị trả về.");
        switch (version.Moderation.ReviewStatus)
        {
            case VersionReviewStatus.Pending:
                throw new ConflictException("Phiên bản này đang chờ duyệt.");
            case VersionReviewStatus.Approved:
                throw new BadRequestException("Phiên bản này đã được duyệt.");
            case VersionReviewStatus.ChangesRequested:
                if (labelsOnly) break;
                throw new BadRequestException(
                    "Phiên bản này đã bị trả về. Hãy sửa thành phiên bản mới rồi gửi lại.");
            case VersionReviewStatus.Rejected:
                throw new BadRequestException(
                    "Phiên bản này đã bị trả về. Hãy sửa thành phiên bản mới rồi gửi lại.");
        }

        var withdrawn = await WithdrawnPublicStorySubmission.FindReusableAsync(_unitOfWork, story, version, cancellationToken);
        if (!labelsOnly && withdrawn == null)
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, story.Id, version.Id, cancellationToken);
        var itemRepository = _unitOfWork.Repository<ModerationItem>();
        var openItems = await itemRepository.CountAsync(
            item => item.ItemType == ModerationItemType.PublicStoryReview
                    && item.StoryId == story.Id
                    && (item.Status == ModerationItemStatus.Pending
                        || item.Status == ModerationItemStatus.Claimed),
            cancellationToken);
        if (openItems > 0)
        {
            throw new ConflictException("Truyện đang có yêu cầu duyệt chưa xong.");
        }

        if (_moderation?.IsConfigured == true)
        {
            var safety = await new CreatorSafetyCheckService(_unitOfWork, _moderation).GetAsync(story, version, cancellationToken);
            if (safety.State != "Current") throw new ConflictException("CONTENT_MODERATION_CHECK_REQUIRED");
            if (safety.Zone == "HardBlock") throw new ConflictException("SAFETY_MODERATION_REQUIRED");
        }
        await GrayZoneGate.EnsureCanContinueAsync(_unitOfWork, story, version, cancellationToken);
        var readiness = await _mediaReadinessService.CheckAsync(version.Id, null, cancellationToken);
        if (!readiness.IsReady)
        {
            throw new BadRequestException("Media của phiên bản chưa hoàn tất nên chưa thể gửi duyệt.");
        }

        if (returned != null && !labelsOnly)
        {
            await EnsureNotIdenticalToReturnedAsync(returned, version, cancellationToken);
        }

        var now = DateTime.UtcNow;
        var previous = returned ?? withdrawn ?? await FindRemovedApprovedReviewAsync(story.Id, version, cancellationToken);
        ModerationItem item;
        item = await _queueService.EnqueueAsync(new EnqueueModerationItemCommand
        {
            ItemType = ModerationItemType.PublicStoryReview,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            CreatedByUserId = actor.Id,
            IsResubmission = previous != null,
            PreviousItemId = previous?.Id,
            IsPartnerCreator = actor is { Role: UserRole.ContentCreator, CreatorTier: CreatorTier.Partner }
        }, cancellationToken);
        item.ProposedContentCategoryIds = PublicStoryLabels.Serialize(labels);
        _unitOfWork.Repository<ModerationItem>().Update(item);

        version.Moderation.ReviewStatus = VersionReviewStatus.Pending;
        version.Moderation.ReviewSubmittedAt = now;
        _unitOfWork.Repository<StoryVersion>().Update(version);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Lượt gửi duyệt (Luồng 2, 2f): trừ 1 lượt, hết lượt thì 409 và cả yêu cầu bị huỷ cùng transaction.
        // Gửi lại sau khi bị yêu cầu sửa không trừ thêm; sự kiện V2 miễn trừ quota lượt nộp.
        // Yêu cầu sửa từ báo cáo nội dung không mang theo lượt (không có lượt gửi duyệt nào gắn với item báo cáo).
        if (!waiveSubmitQuota && _tokenQuotaService != null)
        {
            await _tokenQuotaService.ChargeSubmissionAsync(
                actor.Id, item.Id,
                returned is { ItemType: ModerationItemType.PublicStoryReview, Status: ModerationItemStatus.ChangesRequested } ? returned.Id : null,
                cancellationToken,
                eventId);
        }

        await _auditLogWriter.LogAsync(
            actor.Id,
            "PublicStorySubmitted",
            nameof(ModerationItem),
            item.Id,
            beforeState: null,
            afterState: consent is null
                ? new
                {
                    storyId = story.Id,
                    storyVersionId = version.Id,
                    isResubmission = item.IsResubmission,
                    previousItemId = item.PreviousItemId,
                    contentCategoryIds = labels
                }
                // Chỉ ghi số cảnh báo, không ghi tên bé.
                : (object)new
                {
                    storyId = story.Id,
                    storyVersionId = version.Id,
                    isResubmission = item.IsResubmission,
                    previousItemId = item.PreviousItemId,
                    contentCategoryIds = labels,
                    consentToPublish = true,
                    personalInfoWarningCount = personalInfoWarnings
                },
            cancellationToken);

        var notices = await StoreModeratorNoticesAsync(actor, story, item, cancellationToken);
        return (ToResult(item), notices);
    }

    /// <summary>
    /// Báo cho mọi Moderator đang hoạt động (có quyền duyệt truyện công khai) rằng có truyện mới chờ duyệt.
    /// Chỉ lưu thông báo trong cùng transaction với yêu cầu; realtime đẩy sau khi commit.
    /// </summary>
    private async Task<List<(int RecipientId, NotificationDto Notice)>> StoreModeratorNoticesAsync(
        UserAccount actor, Story story, ModerationItem item, CancellationToken cancellationToken)
    {
        var notices = new List<(int RecipientId, NotificationDto Notice)>();
        if (_notificationService is null
            || !await _accessPolicy.RoleHoldsAsync(RoleCodes.Moderator, Permissions.Review.PublicStory, cancellationToken))
        {
            return notices;
        }

        var now = DateTime.UtcNow;
        var recipients = await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => user.Role == UserRole.Moderator
                    && user.Status == AccountStatus.Active && !user.IsDeleted
                    && (user.LockedUntil == null || user.LockedUntil <= now),
            cancellationToken: cancellationToken);
        if (recipients.Count == 0)
        {
            return notices;
        }

        var payload = JsonSerializer.Serialize(new
        {
            itemId = item.Id,
            itemType = ModerationItemType.PublicStoryReview.ToString(),
            storyId = story.Id,
            storyTitle = story.Title,
            isResubmission = item.IsResubmission,
            submittedByUserId = actor.Id
        });
        foreach (var recipient in recipients)
        {
            var notice = await _notificationService.CreateStoredAsync(
                recipient.Id, NotificationType.PublicStoryReviewRequested, payload, cancellationToken);
            notices.Add((recipient.Id, notice));
        }

        return notices;
    }

    private async Task PublishNoticesAsync(
        List<(int RecipientId, NotificationDto Notice)> notices, int itemId, CancellationToken cancellationToken)
    {
        if (_notificationPublisher is null) return;
        foreach (var (recipientId, notice) in notices)
        {
            try
            {
                await _notificationPublisher.PublishAsync(recipientId, notice, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex,
                    "Public story review notification stored but realtime delivery failed for item {ItemId} and moderator {RecipientId}",
                    itemId, recipientId);
            }
        }
    }

    public async Task<PublicStorySubmissionResultDto> WithdrawAsync(int actorUserId, int itemId, CancellationToken cancellationToken = default)
    {
        var item = await _unitOfWork.Repository<ModerationItem>().FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("ModerationItem", itemId);
        if (!item.StoryId.HasValue) throw new BadRequestException("STORY_REQUIRED");
        var result = await WithStoryLockAsync(item.StoryId.Value, () => WithdrawLockedAsync(actorUserId, itemId, cancellationToken), cancellationToken);
        await PublishSubmissionActivityAsync("withdrawn", result, actorUserId, cancellationToken);
        return result;
    }

    private async Task PublishSubmissionActivityAsync(
        string action,
        PublicStorySubmissionResultDto result,
        int actorUserId,
        CancellationToken cancellationToken)
    {
        if (_activityPublisher == null) return;
        const string itemType = nameof(ModerationItemType.PublicStoryReview);
        await _activityPublisher.PublishToRolesAsync(
            StaffRoles,
            new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, action, result.ItemId, result.StoryId, itemType, actorUserId),
            cancellationToken);
        await _activityPublisher.PublishToUserAsync(
            actorUserId,
            new RealtimeActivityEvent(RealtimeTopics.CreatorStories, action, result.ItemId, result.StoryId, itemType, actorUserId),
            cancellationToken);
    }

    private async Task<PublicStorySubmissionResultDto> WithdrawLockedAsync(
        int actorUserId,
        int itemId,
        CancellationToken cancellationToken = default)
    {
        var actor = await RequireAuthorAsync(actorUserId, requiredRole: null, cancellationToken);
        var itemRepository = _unitOfWork.Repository<ModerationItem>();
        // Tracked load keeps the original RowVersion as the concurrency value when it is bumped below.
        var item = await itemRepository.GetByIdAsync(itemId, cancellationToken)
                   ?? throw new NotFoundException("Mục kiểm duyệt", itemId);

        if (item.ItemType != ModerationItemType.PublicStoryReview)
        {
            throw new BadRequestException("Mục này không phải yêu cầu duyệt truyện thư viện công khai.");
        }
        if (item.CreatedByUserId != actor.Id)
        {
            throw new ForbiddenException("Bạn chỉ được rút yêu cầu do chính mình gửi.");
        }
        if (item.Status != ModerationItemStatus.Pending)
        {
            throw new ConflictException("Mục đã có người nhận hoặc đã xử lý xong nên không thể rút.");
        }

        item.Status = ModerationItemStatus.Withdrawn;
        item.WithdrawnAt = DateTime.UtcNow;
        item.RowVersion += 1;
        itemRepository.Update(item);

        if (item.StoryVersionId.HasValue)
        {
            var version = await _unitOfWork.Repository<StoryVersion>()
                .GetByIdAsync(item.StoryVersionId.Value, cancellationToken);
            if (version != null && version.Moderation.ReviewStatus == VersionReviewStatus.Pending)
            {
                version.Moderation.ReviewStatus = VersionReviewStatus.None;
                version.Moderation.ReviewSubmittedAt = null;
                _unitOfWork.Repository<StoryVersion>().Update(version);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        // Creator rút yêu cầu khi còn chờ duyệt thì được hoàn lượt gửi duyệt (Luồng 2, 2f).
        if (_tokenQuotaService != null)
        {
            await _tokenQuotaService.RefundSubmissionAsync(item.Id, cancellationToken);
        }

        await _auditLogWriter.LogAsync(
            actor.Id,
            "PublicStoryWithdrawn",
            nameof(ModerationItem),
            item.Id,
            beforeState: new { status = ModerationItemStatus.Pending.ToString() },
            afterState: new
            {
                status = ModerationItemStatus.Withdrawn.ToString(),
                storyVersionId = item.StoryVersionId
            },
            cancellationToken);

        return ToResult(item);
    }

    private async Task<T> WithStoryLockAsync<T>(int storyId, Func<Task<T>> action, CancellationToken ct)
    {
        var ownsTransaction = !_unitOfWork.HasActiveTransaction;
        if (ownsTransaction) await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var result = await action();
            if (ownsTransaction) await _unitOfWork.CommitTransactionAsync(ct);
            return result;
        }
        catch { if (ownsTransaction) await _unitOfWork.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    private async Task<int> EnsurePersonalInfoHandledAsync(
        Story story, StoryVersion version, ParentPublishConsent consent, CancellationToken cancellationToken)
    {
        var report = await CommunitySharePrivacy.ScanAsync(_unitOfWork, story, version, cancellationToken);
        if (report.HasContactInfo)
            throw new ConflictException(CommunitySharePrivacy.BlockedMessage, CommunitySharePrivacy.BlockedCode);
        if (report.Warnings.Count > 0 && !consent.AcknowledgePersonalInfo)
            throw new ConflictException(
                "Truyện có tên người trong gia đình bạn. Hãy xem lại và xác nhận trước khi gửi duyệt.",
                CommunitySharePrivacy.AcknowledgementCode);
        return report.Warnings.Count;
    }

    /// <param name="requiredRole">Vai trò bắt buộc của lối gửi; null khi mọi tác giả đều được (rút yêu cầu của chính mình).</param>
    private async Task<UserAccount> RequireAuthorAsync(
        int actorUserId, UserRole? requiredRole, CancellationToken cancellationToken)
    {
        var actor = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(actorUserId, cancellationToken);
        if (!CommunityAuthorAccess.IsActiveAuthor(actor, DateTime.UtcNow)
            || (requiredRole.HasValue && actor.Role != requiredRole))
        {
            throw new ForbiddenException(requiredRole == UserRole.User
                ? "Chỉ tài khoản phụ huynh đang hoạt động mới chia sẻ được truyện của gia đình."
                : "Chỉ nhà sáng tạo nội dung đang hoạt động mới gửi duyệt truyện thư viện công khai.");
        }

        return actor;
    }

    private async Task<ModerationItem?> FindReturnedItemAsync(
        int storyId, CancellationToken cancellationToken)
    {
        var decided = await _unitOfWork.Repository<ModerationItem>().FindAsync(
            item => (item.ItemType == ModerationItemType.PublicStoryReview || item.ItemType == ModerationItemType.ContentReport)
                    && item.StoryId == storyId
                    && item.DecidedAt != null,
            cancellationToken: cancellationToken);

        // Cùng tập quyết định với ModerationFindingService.FindLatestChangesRequestedAsync (một predicate dùng chung).
        var latest = decided.Where(ModerationFindingService.IsReviewDecision)
            .OrderByDescending(item => item.DecidedAt)
            .ThenByDescending(item => item.Id).FirstOrDefault();
        return latest != null
               && latest.Status is ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected
            ? latest
            : null;
    }

    private async Task<ModerationItem?> FindRemovedApprovedReviewAsync(int storyId, StoryVersion version, CancellationToken ct)
    {
        if (!version.BaseVersionId.HasValue) return null;
        var versions = await _unitOfWork.Repository<StoryVersion>().FindAsync(v => v.StoryId == storyId && !v.IsDeleted, cancellationToken: ct);
        var byId = versions.ToDictionary(v => v.Id);
        var ancestors = new HashSet<int>();
        var parent = version.BaseVersionId;
        while (parent.HasValue && parent != version.Id && ancestors.Add(parent.Value))
            parent = byId.TryGetValue(parent.Value, out var source) ? source.BaseVersionId : null;
        var reviews = await _unitOfWork.Repository<ModerationItem>().FindAsync(m => m.StoryId == storyId && !m.IsDeleted
            && m.ItemType == ModerationItemType.PublicStoryReview && m.Status == ModerationItemStatus.Approved
            && m.StoryVersionId.HasValue && ancestors.Contains(m.StoryVersionId.Value), cancellationToken: ct);
        foreach (var review in reviews.OrderByDescending(m => m.DecidedAt).ThenByDescending(m => m.Id))
            if (await _unitOfWork.Repository<ModerationItem>().ExistsAsync(m => m.StoryId == storyId && !m.IsDeleted
                && m.ItemType == ModerationItemType.PublicStoryRemoval && m.Status == ModerationItemStatus.Approved
                && m.RemovedAt != null && m.StoryVersionId == review.StoryVersionId, ct)) return review;
        return null;
    }

    private async Task EnsureNotIdenticalToReturnedAsync(
        ModerationItem returned,
        StoryVersion version,
        CancellationToken cancellationToken)
    {
        // Báo cáo nội dung gắn mục lỗi với TargetVersionId; StoryVersionId của mục báo cáo chỉ là phiên bản đang hiển thị.
        var returnedVersionId = returned.TargetVersionId ?? returned.StoryVersionId;
        if (!returnedVersionId.HasValue)
        {
            return;
        }

        var returnedVersion = await _unitOfWork.Repository<StoryVersion>()
            .GetByIdAsync(returnedVersionId.Value, cancellationToken);
        if (returnedVersion == null)
        {
            return;
        }

        var current = await PublicVersionSnapshot.LoadAsync(_unitOfWork, version, cancellationToken);
        var before = await PublicVersionSnapshot.LoadAsync(_unitOfWork, returnedVersion, cancellationToken);
        if (current.Fingerprint() == before.Fingerprint())
        {
            throw new BadRequestException(
                "Không thể gửi lại bản y nguyên. Hãy sửa nội dung, artifact hoặc media rồi tạo phiên bản mới.");
        }
    }

    private static PublicStorySubmissionResultDto ToResult(ModerationItem item) => new()
    {
        ItemId = item.Id,
        StoryId = item.StoryId ?? 0,
        StoryVersionId = item.StoryVersionId ?? 0,
        Status = item.Status.ToString(),
        IsResubmission = item.IsResubmission,
        PreviousItemId = item.PreviousItemId
    };
}
