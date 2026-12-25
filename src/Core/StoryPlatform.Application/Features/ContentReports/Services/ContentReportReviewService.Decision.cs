using System.Text.Json;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentReports.DTOs;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ContentReports.Services;

// Các quyết định của Moderator trên mục report: Dismiss, Archive, Decision (RequestEditAndResubmit / RemoveAndLock).
public partial class ContentReportReviewService
{
    private const int MaxReasonLength = 1000;

    public async Task<ContentReportDecisionResultDto> DismissAsync(
        int actorUserId,
        int itemId,
        DismissReportRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var reason = RequireReason(request.Reason);

        return await DecideDismissAsync(context, reason, cancellationToken);
    }

    public Task<ContentReportDecisionResultDto> ArchiveAsync(
        int actorUserId,
        int itemId,
        ArchiveReportRequestDto request,
        CancellationToken cancellationToken = default)
    {
        List<string> parts = request.ViolatedParts != null && request.ViolatedParts.Count > 0
            ? request.ViolatedParts
            : [StoryModerationParts.Content];

        return DecideStoryAsync(
            actorUserId,
            itemId,
            new ContentReportStoryDecisionDto
            {
                Outcome = StoryModerationOutcome.RemoveAndLock,
                ViolatedParts = parts,
                TargetVersionId = request.TargetVersionId,
                ArchiveReason = request.ArchiveReason,
                ReadingMediaOnlyVerified = request.ReadingMediaOnlyVerified,
                Reason = request.Reason
            },
            cancellationToken);
    }

    public async Task<ContentReportDecisionResultDto> DecideStoryAsync(
        int actorUserId,
        int itemId,
        ContentReportStoryDecisionDto request,
        CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);

        if (request.Outcome is not (StoryModerationOutcome.RequestEditAndResubmit or StoryModerationOutcome.RemoveAndLock))
        {
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        }

        // Gỡ & khóa theo danh sách lý do (giống Từ chối & khóa ở Duyệt truyện): phân loại tự suy ra nếu không gửi.
        var useRejectionReasons = request.Outcome == StoryModerationOutcome.RemoveAndLock
            && request.RejectionReasons is { Count: > 0 };
        var rejectionReasons = useRejectionReasons
            ? StoryRejectionReasons.NormalizeAndValidate(request.RejectionReasons)
            : new List<string>();
        var archiveReason = request.ArchiveReason
            ?? (useRejectionReasons ? StoryRejectionReasons.ArchiveReasonFor(rejectionReasons) : (ArchivedReason?)null);
        if (request.Outcome == StoryModerationOutcome.RemoveAndLock
            && archiveReason is not (ArchivedReason.SafetyConcern or ArchivedReason.Copyright or ArchivedReason.Inappropriate))
        {
            throw new BadRequestException("Lý do gỡ phải là SafetyConcern, Copyright hoặc Inappropriate.");
        }

        var reason = RequireReason(request.Reason);
        StoryModerationPolicy.VerifyReadingMediaOnlyDecision(context.Story, request.ReadingMediaOnlyVerified);
        var targetVersion = await ResolveTargetVersionAsync(context, request.TargetVersionId, cancellationToken);
        var isRequestEdit = request.Outcome == StoryModerationOutcome.RequestEditAndResubmit;
        // Truyện đã gỡ & khóa trả 409 trước mọi kiểm tra phần cần sửa (không để lỗi 400 thiếu mục lỗi che mất).
        if (isRequestEdit && StoryModerationPolicy.IsRemovedAndLocked(context.Story))
        {
            throw new ConflictException("STORY_REMOVED_AND_LOCKED", "STORY_REMOVED_AND_LOCKED");
        }
        FindingDraftSet drafts;
        if (targetVersion == null)
        {
            if (isRequestEdit || request.Parts is { Count: > 0 })
                throw new BadRequestException("MODERATION_DECISION_INVALID");
            drafts = new FindingDraftSet([], [], []);
        }
        else
        {
            drafts = await new ModerationFindingService(_unitOfWork)
                .PrepareAsync(context.Story, targetVersion, request.Parts, required: isRequestEdit, cancellationToken);
        }
        var violatedParts = isRequestEdit
            ? drafts.ViolatedParts
            : StoryModerationParts.NormalizeAndValidate(request.ViolatedParts, required: !useRejectionReasons);

        if (request.Outcome == StoryModerationOutcome.RequestEditAndResubmit)
        {
            return await DecideRequestEditAsync(context, reason, violatedParts, targetVersion, drafts, cancellationToken);
        }

        return await DecideRemoveAndLockAsync(
            context,
            reason,
            violatedParts,
            targetVersion,
            archiveReason!.Value,
            rejectionReasons,
            drafts,
            cancellationToken);
    }

    private async Task<StoryVersion?> ResolveTargetVersionAsync(
        ReportContext context, int? requestedTargetVersionId, CancellationToken cancellationToken)
    {
        var versionRepo = _unitOfWork.Repository<StoryVersion>();
        if (requestedTargetVersionId.HasValue)
        {
            var explicitVersion = await versionRepo.GetByIdAsync(requestedTargetVersionId.Value, cancellationToken);
            if (explicitVersion == null || explicitVersion.IsDeleted || explicitVersion.StoryId != context.Story.Id)
            {
                throw new BadRequestException("MODERATION_DECISION_INVALID");
            }
            return explicitVersion;
        }

        if (context.Report.StoryVersionId.HasValue)
        {
            var reportVersion = await versionRepo.GetByIdAsync(context.Report.StoryVersionId.Value, cancellationToken);
            if (reportVersion != null && !reportVersion.IsDeleted && reportVersion.StoryId == context.Story.Id)
            {
                return reportVersion;
            }
        }

        var versions = await versionRepo.FindAsync(
            x => x.StoryId == context.Story.Id && !x.IsDeleted,
            cancellationToken: cancellationToken);
        return versions
            .OrderByDescending(x => x.IsCurrent)
            .ThenByDescending(x => x.VersionNo)
            .FirstOrDefault();
    }

    private static string RequireReason(string? reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new BadRequestException("Phải ghi lý do khi quyết định xử lý báo cáo.");
        }

        if (trimmed.Length > MaxReasonLength)
        {
            throw new BadRequestException($"Lý do tối đa {MaxReasonLength} ký tự.");
        }

        return trimmed;
    }

    private async Task<ContentReportDecisionResultDto> DecideDismissAsync(
        ReportContext context,
        string reason,
        CancellationToken cancellationToken)
    {
        var item = context.Item;
        var report = context.Report;
        var story = context.Story;
        var previousStatus = item.Status;
        var now = DateTime.UtcNow;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            item.Status = ModerationItemStatus.Dismissed;
            item.DecidedByUserId = context.Actor.Id;
            item.DecidedAt = now;
            item.DecisionReason = reason;
            item.RowVersion += 1;
            _unitOfWork.Repository<ModerationItem>().Update(item);

            report.Status = ContentReportStatus.ReviewedDismissed;
            report.ReviewedByUserId = context.Actor.Id;
            report.ReviewedAt = now;
            report.ResolvedAt = now;
            _unitOfWork.Repository<ContentReport>().Update(report);

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                context.Actor.Id,
                "ContentReportDismissed",
                nameof(ModerationItem),
                item.Id,
                beforeState: new { status = previousStatus.ToString() },
                afterState: new
                {
                    status = ModerationItemStatus.Dismissed.ToString(),
                    reportId = report.Id,
                    storyId = story.Id,
                    reason
                },
                cancellationToken: cancellationToken);

            await NotifyReporterAsync(context, ContentReportStatus.ReviewedDismissed, cancellationToken);
            await NotifyStoryCreatorDismissedAsync(context, cancellationToken);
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
                    RealtimeTopics.ModerationQueue, "dismissed", item.Id, story.Id,
                    nameof(ModerationItemType.ContentReport), context.Actor.Id),
                cancellationToken);
        }

        return new ContentReportDecisionResultDto
        {
            ItemId = item.Id,
            ReportId = report.Id,
            StoryId = story.Id,
            Decision = ModerationItemStatus.Dismissed.ToString(),
            StoryArchived = story.ArchivedAt != null,
            StoryPublished = story.IsPublished,
            DecidedAt = now
        };
    }

    private async Task<ContentReportDecisionResultDto> DecideRequestEditAsync(
        ReportContext context,
        string reason,
        List<string> violatedParts,
        StoryVersion? targetVersion,
        FindingDraftSet drafts,
        CancellationToken cancellationToken)
    {
        var item = context.Item;
        var report = context.Report;
        var story = context.Story;
        var previousStatus = item.Status;
        var now = DateTime.UtcNow;
        var serializedParts = StoryModerationParts.Serialize(violatedParts);
        // Có ít nhất một mục lỗi An toàn → gỡ ngay (như trước). Chỉ giữ công khai + hạn sửa khi toàn lỗi Nhẹ, bản bị yêu cầu sửa là
        // bản hiện tại (Creator mới tạo được bản sửa) và không còn mục kiểm duyệt đang mở nào khác (nếu không Creator không thể gửi lại kịp hạn).
        var hasSafety = drafts.Findings.Any(f => f.Severity == FindingSeverity.Safety);
        var keptPublic = story.IsPublished && !hasSafety && targetVersion is { IsCurrent: true }
            && !await HasOtherOpenModerationItemAsync(story.Id, item.Id, cancellationToken);
        var unpublishedNow = story.IsPublished && !keptPublic;
        DateTime? revisionDueAt = keptPublic
            ? now.AddDays(await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionDeadlineDays, cancellationToken))
            : null;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            item.Status = ModerationItemStatus.ChangesRequested;
            item.RevisionDueAt = revisionDueAt;
            item.RevisionReminderSentAt = null;
            item.DecidedByUserId = context.Actor.Id;
            item.DecidedAt = now;
            item.DecisionReason = reason;
            item.DecisionOutcome = StoryModerationOutcome.RequestEditAndResubmit.ToString();
            item.ViolatedPartsJson = serializedParts;
            item.TargetVersionId = targetVersion?.Id;
            item.Feedback = JsonSerializer.Serialize(new
            {
                generalNote = reason,
                outcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
                violatedParts,
                parts = drafts.Parts.Select(part => new { partType = part.PartType, partId = part.PartId, quote = part.Quote, note = part.Note, severity = part.Severity, safetyReasons = part.SafetyReasons })
            });
            item.RowVersion += 1;
            _unitOfWork.Repository<ModerationItem>().Update(item);
            await new ModerationFindingService(_unitOfWork).SaveAsync(item, context.Actor.Id, drafts.Findings, cancellationToken);

            report.Status = ContentReportStatus.ReviewedChangesRequested;
            report.ReviewedByUserId = context.Actor.Id;
            report.ReviewedAt = now;
            report.ResolvedAt = now;
            _unitOfWork.Repository<ContentReport>().Update(report);

            if (unpublishedNow)
            {
                story.IsPublished = false;
                story.UnpublishedAt = now;
                story.ChildVisibleAt = null;
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            }
            story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
            story.ViolatedPartsJson = serializedParts;
            story.ModerationTargetVersionId = targetVersion?.Id;
            _unitOfWork.Repository<Story>().Update(story);

            if (targetVersion != null)
            {
                targetVersion.Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
                targetVersion.Moderation.ReviewedByUserId = context.Actor.Id;
                targetVersion.Moderation.ReviewedAt = now;
                targetVersion.Moderation.ReviewFeedback = JsonSerializer.Serialize(new
                {
                    generalNote = reason,
                    outcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
                    violatedParts,
                    parts = drafts.Parts.Select(part => new { partType = part.PartType, partId = part.PartId, quote = part.Quote, note = part.Note, severity = part.Severity, safetyReasons = part.SafetyReasons }),
                    targetVersionId = targetVersion.Id
                });
                _unitOfWork.Repository<StoryVersion>().Update(targetVersion);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                context.Actor.Id,
                "ContentReportChangesRequested",
                nameof(ModerationItem),
                item.Id,
                beforeState: new { status = previousStatus.ToString() },
                afterState: new
                {
                    status = ModerationItemStatus.ChangesRequested.ToString(),
                    outcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
                    violatedParts,
                    targetVersionId = targetVersion?.Id,
                    reportId = report.Id,
                    storyId = story.Id,
                    unpublishedNow,
                    keptPublic,
                    revisionDueAt,
                    readingMediaOnlyVerified = StoryModerationPolicy.IsReadingMediaOnly(story),
                    reason
                },
                cancellationToken: cancellationToken);

            if (unpublishedNow && report.Reason == ContentReportReason.SafetyConcern)
            {
                var archiveContext = new StoryArchiveContext(
                    story, ArchivedReason.SafetyConcern, context.Actor.Id, now, report.ReporterUserId);
                foreach (var handler in _archiveHandlers.Where(h => h is ReadingSessionArchiveHandler or ChildRoadmapArchiveHandler))
                {
                    await handler.HandleAsync(archiveContext, cancellationToken);
                }
            }
            else if (unpublishedNow)
            {
                var archiveContext = new StoryArchiveContext(
                    story, ArchivedReason.Inappropriate, context.Actor.Id, now, report.ReporterUserId);
                foreach (var handler in _archiveHandlers.Where(h => h is ChildRoadmapArchiveHandler))
                {
                    await handler.HandleAsync(archiveContext, cancellationToken);
                }
            }

            await NotifyReporterAsync(context, ContentReportStatus.ReviewedChangesRequested, cancellationToken);
            await NotifyStoryCreatorChangesRequestedAsync(context, violatedParts, targetVersion?.Id, reason, drafts.Findings.Count, cancellationToken);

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
                    RealtimeTopics.ModerationQueue, "changes_requested", item.Id, story.Id,
                    nameof(ModerationItemType.ContentReport), context.Actor.Id),
                cancellationToken);
            if (unpublishedNow)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", story.Id, story.Id, null, context.Actor.Id),
                    cancellationToken);
            }
            if (story.Scope == StoryScope.Creator)
            {
                await _activityPublisher.PublishToUserAsync(
                    story.AuthorUserId,
                    new RealtimeActivityEvent(RealtimeTopics.CreatorStories, "changes_requested", item.Id, story.Id, nameof(ModerationItemType.ContentReport), context.Actor.Id),
                    cancellationToken);
            }
        }

        return new ContentReportDecisionResultDto
        {
            ItemId = item.Id,
            ReportId = report.Id,
            StoryId = story.Id,
            Decision = ModerationItemStatus.ChangesRequested.ToString(),
            StoryArchived = story.ArchivedAt != null,
            StoryPublished = story.IsPublished,
            KeptPublic = keptPublic,
            RevisionDueAt = revisionDueAt,
            DecidedAt = now,
            ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
            ViolatedParts = violatedParts,
            TargetVersionId = targetVersion?.Id
        };
    }

    /// <summary>Cùng tiêu chí với CreatorPublicationService.EnsureNoOpenReview, loại trừ mục đang quyết định.</summary>
    private async Task<bool> HasOtherOpenModerationItemAsync(int storyId, int decidingItemId, CancellationToken cancellationToken)
    {
        var items = _unitOfWork.Repository<ModerationItem>();
        return await items.ExistsAsync(x => x.StoryId == storyId && x.Id != decidingItemId && !x.IsDeleted
                   && (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.PublicStoryRemoval)
                   && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), cancellationToken)
               || await items.ExistsAsync(x => x.StoryId == storyId && x.Id != decidingItemId && !x.IsDeleted
                   && x.ItemType == ModerationItemType.ContentReport
                   && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed
                       || x.Status == ModerationItemStatus.Escalated), cancellationToken);
    }

    private async Task<ContentReportDecisionResultDto> DecideRemoveAndLockAsync(
        ReportContext context,
        string reason,
        List<string> violatedParts,
        StoryVersion? targetVersion,
        ArchivedReason archiveReason,
        List<string> rejectionReasons,
        FindingDraftSet drafts,
        CancellationToken cancellationToken)
    {
        var item = context.Item;
        var report = context.Report;
        var story = context.Story;
        var previousStatus = item.Status;
        var now = DateTime.UtcNow;
        var storyAlreadyArchived = story.ArchivedAt != null;
        var archiveNow = !storyAlreadyArchived;
        var serializedParts = StoryModerationParts.Serialize(violatedParts);

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            item.Status = ModerationItemStatus.Archived;
            item.DecidedByUserId = context.Actor.Id;
            item.DecidedAt = now;
            item.DecisionReason = reason;
            item.DecisionOutcome = StoryModerationOutcome.RemoveAndLock.ToString();
            item.ViolatedPartsJson = serializedParts;
            item.TargetVersionId = targetVersion?.Id;
            if (rejectionReasons.Count > 0)
            {
                item.Feedback = JsonSerializer.Serialize(new
                {
                    generalNote = reason,
                    outcome = StoryModerationOutcome.RemoveAndLock.ToString(),
                    rejectionReasons,
                    violatedParts,
                    archiveReason = archiveReason.ToString()
                });
            }
            item.RowVersion += 1;
            _unitOfWork.Repository<ModerationItem>().Update(item);
            if (drafts.Findings.Count > 0)
            {
                await new ModerationFindingService(_unitOfWork).SaveAsync(item, context.Actor.Id, drafts.Findings, cancellationToken);
            }

            report.Status = ContentReportStatus.ReviewedArchived;
            report.ReviewedByUserId = context.Actor.Id;
            report.ReviewedAt = now;
            report.ResolvedAt = now;
            _unitOfWork.Repository<ContentReport>().Update(report);

            if (archiveNow)
            {
                // Không xóa cứng; bộ lọc hiển thị chặn trạng thái Rejected và dừng công khai ngay.
                story.Status = StoryStatus.Rejected;
                story.IsPublished = false;
                story.ChildVisibleAt = null;
                story.ArchivedReason = archiveReason;
                story.ArchivedAt = now;
                story.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
                story.ViolatedPartsJson = serializedParts;
                story.ModerationTargetVersionId = targetVersion?.Id;
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
                _unitOfWork.Repository<Story>().Update(story);
            }
            else if (story.IsPublished || story.ChildVisibleAt != null || story.ModerationOutcome != StoryModerationOutcome.RemoveAndLock)
            {
                story.IsPublished = false;
                story.ChildVisibleAt = null;
                story.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
                _unitOfWork.Repository<Story>().Update(story);
            }

            if (archiveNow)
            {
                if (_aiActivity != null)
                {
                    await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, cancellationToken);
                }
                else if (story.AiActivityMode != AiActivityMode.None)
                {
                    story.AiActivityMode = AiActivityMode.None;
                    story.AiActivityStartedAt = null;
                    _unitOfWork.Repository<Story>().Update(story);
                }
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                context.Actor.Id,
                "ContentReportArchived",
                nameof(ModerationItem),
                item.Id,
                beforeState: new { status = previousStatus.ToString() },
                afterState: new
                {
                    status = ModerationItemStatus.Archived.ToString(),
                    outcome = StoryModerationOutcome.RemoveAndLock.ToString(),
                    violatedParts,
                    targetVersionId = targetVersion?.Id,
                    reportId = report.Id,
                    storyId = story.Id,
                    reason,
                    archiveReason = archiveReason.ToString(),
                    rejectionReasons,
                    storyArchivedNow = archiveNow,
                    readingMediaOnlyVerified = StoryModerationPolicy.IsReadingMediaOnly(story)
                },
                cancellationToken: cancellationToken);

            if (archiveNow)
            {
                await _archiveConsequences.ApplyAsync(
                    new StoryArchiveContext(
                        story, archiveReason, context.Actor.Id, now, report.ReporterUserId),
                    cancellationToken);
            }

            await NotifyReporterAsync(context, ContentReportStatus.ReviewedArchived, cancellationToken);
            if (archiveNow)
            {
                await NotifyStoryCreatorAsync(context, archiveReason, reason, cancellationToken);
            }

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
                    RealtimeTopics.ModerationQueue, "archived", item.Id, story.Id,
                    nameof(ModerationItemType.ContentReport), context.Actor.Id),
                cancellationToken);
            if (archiveNow)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_archived", story.Id, story.Id, null, context.Actor.Id),
                    cancellationToken);
                if (story.Scope == StoryScope.Creator)
                {
                    await _activityPublisher.PublishToUserAsync(
                        story.AuthorUserId,
                        new RealtimeActivityEvent(RealtimeTopics.CreatorStories, "story_archived", item.Id, story.Id, nameof(ModerationItemType.ContentReport), context.Actor.Id),
                        cancellationToken);
                }
            }
        }

        return new ContentReportDecisionResultDto
        {
            ItemId = item.Id,
            ReportId = report.Id,
            StoryId = story.Id,
            Decision = ModerationItemStatus.Archived.ToString(),
            StoryArchived = story.ArchivedAt != null,
            StoryPublished = story.IsPublished,
            DecidedAt = now,
            ModerationOutcome = StoryModerationOutcome.RemoveAndLock.ToString(),
            ViolatedParts = violatedParts,
            TargetVersionId = targetVersion?.Id
        };
    }

    private async Task NotifyReporterAsync(
        ReportContext context,
        ContentReportStatus reportStatus,
        CancellationToken cancellationToken)
    {
        var reporter = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(context.Report.ReporterUserId, cancellationToken);
        if (reporter == null || reporter.IsDeleted || reporter.Status != AccountStatus.Active)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            contentReportId = context.Report.Id,
            storyId = context.Story.Id,
            storyTitle = context.Story.Title,
            resolution = reportStatus.ToString()
        });
        await _notificationService.CreateAsync(
            reporter.Id, NotificationType.ContentReportResolved, payload, cancellationToken);
    }

    private async Task NotifyStoryCreatorAsync(
        ReportContext context,
        ArchivedReason archiveReason,
        string? decisionReason,
        CancellationToken cancellationToken)
    {
        var creator = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(context.Story.AuthorUserId, cancellationToken);
        if (creator == null
            || creator.IsDeleted
            || creator.Status != AccountStatus.Active
            || creator.Id == context.Report.ReporterUserId)
        {
            return;
        }

        var type = context.Story.Scope == StoryScope.Creator
            ? NotificationType.CreatorContentFlagged
            : NotificationType.StoryArchivedByModeration;
        var payload = JsonSerializer.Serialize(new
        {
            contentReportId = context.Report.Id,
            storyId = context.Story.Id,
            storyTitle = context.Story.Title,
            reason = archiveReason.ToString(),
            detailReason = string.IsNullOrWhiteSpace(decisionReason) ? null : decisionReason.Trim()
        });
        await _notificationService.CreateAsync(creator.Id, type, payload, cancellationToken);
    }

    /// <summary>Báo Creator rằng báo cáo đã được xem xét và truyện không vi phạm (không cần thao tác).</summary>
    private async Task NotifyStoryCreatorDismissedAsync(ReportContext context, CancellationToken cancellationToken)
    {
        if (context.Story.Scope != StoryScope.Creator)
        {
            return;
        }

        var creator = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(context.Story.AuthorUserId, cancellationToken);
        if (creator == null
            || creator.IsDeleted
            || creator.Status != AccountStatus.Active
            || creator.Id == context.Report.ReporterUserId)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            itemId = context.Item.Id,
            itemType = ModerationItemType.ContentReport.ToString(),
            contentReportId = context.Report.Id,
            storyId = context.Story.Id,
            storyTitle = context.Story.Title,
            decision = "dismissed"
        });
        await _notificationService.CreateAsync(
            creator.Id, NotificationType.ContentModerationResult, payload, cancellationToken);
    }

    private async Task NotifyStoryCreatorChangesRequestedAsync(
        ReportContext context,
        List<string> violatedParts,
        int? targetVersionId,
        string reason,
        int findingCount,
        CancellationToken cancellationToken)
    {
        if (context.Story.Scope != StoryScope.Creator)
        {
            return;
        }

        var creator = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(context.Story.AuthorUserId, cancellationToken);
        if (creator == null
            || creator.IsDeleted
            || creator.Status != AccountStatus.Active
            || creator.Id == context.Report.ReporterUserId)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            itemId = context.Item.Id,
            itemType = ModerationItemType.ContentReport.ToString(),
            contentReportId = context.Report.Id,
            storyId = context.Story.Id,
            storyVersionId = targetVersionId,
            targetVersionId,
            storyTitle = context.Story.Title,
            decision = "changes_requested",
            outcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
            violatedParts,
            reason,
            keptPublic = context.Item.RevisionDueAt.HasValue,
            revisionDueAt = context.Item.RevisionDueAt,
            findingCount
        });
        await _notificationService.CreateAsync(
            creator.Id, NotificationType.ContentModerationResult, payload, cancellationToken);
    }
}
