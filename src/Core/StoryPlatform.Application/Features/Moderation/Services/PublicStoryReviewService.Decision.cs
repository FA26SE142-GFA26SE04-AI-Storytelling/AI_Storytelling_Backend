using System.Text.Json;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

public partial class PublicStoryReviewService
{
    private static List<ApproveBlockerDto> EvaluateApproveBlockers(
        ReviewContext context, ReviewContent content)
    {
        var blockers = new List<ApproveBlockerDto>();
        var story = context.Story;
        var item = context.Item;
        var proposedIds = PublicStoryLabels.Parse(item.ProposedContentCategoryIds);
        if (proposedIds.Count == 0)
            blockers.Add(Blocker(ApproveBlockerCodes.NoLabels, "Truyện phải có ít nhất một nhãn nội dung đề xuất."));
        else if (proposedIds.Any(id => !content.ProposedCategories.Any(category => category.Id == id && category.IsActive)))
            blockers.Add(Blocker(ApproveBlockerCodes.InactiveLabels, "Nhãn đề xuất không tồn tại hoặc không còn hoạt động."));

        if (StoryModerationPolicy.IsRemovedAndLocked(story) || story.Status == StoryStatus.Rejected)
        {
            blockers.Add(Blocker(
                ApproveBlockerCodes.StoryArchived,
                "Truyện đã bị Archive, không thể Approve."));
        }
        else if (story.Status != StoryStatus.Ready)
        {
            blockers.Add(Blocker(
                ApproveBlockerCodes.StoryNotReady,
                "Truyện chưa sẵn sàng (media chưa hoàn tất) nên chưa thể Approve."));
        }

        if (item.CreatedByUserId == context.Actor.Id || story.AuthorUserId == context.Actor.Id)
        {
            blockers.Add(Blocker(
                ApproveBlockerCodes.OwnContent,
                "Bạn không thể duyệt nội dung do chính mình tạo hoặc nộp."));
        }

        var viewsMessage = DescribeMissingViews(BuildProgress(item, content));
        if (viewsMessage != null)
        {
            blockers.Add(Blocker(ApproveBlockerCodes.ViewsIncomplete, viewsMessage));
        }

        var unresolvedFlags = BuildFlags(context.Version, item).Count(flag => !flag.Resolved);
        if (unresolvedFlags > 0)
        {
            blockers.Add(Blocker(
                ApproveBlockerCodes.FlagsUnresolved,
                $"Còn {unresolvedFlags} cờ vùng xám chưa xử lý."));
        }

        var saved = PublicReviewState.GetChecklist(item.Checklist);
        var checklistKeys = PublicReviewRequirements.ChecklistKeys
            .Where(key => key != PublicReviewRequirements.Interaction || !StoryModerationPolicy.IsReadingMediaOnly(story)).ToList();
        var ungraded = checklistKeys
            .Where(key => !saved.ContainsKey(key)).ToList();
        var failed = checklistKeys
            .Where(key => saved.TryGetValue(key, out var passed) && !passed).ToList();
        if (ungraded.Count > 0 || failed.Count > 0)
        {
            var details = new List<string>();
            if (ungraded.Count > 0)
            {
                details.Add("chưa chấm: " + string.Join(", ",
                    ungraded.Select(key => PublicReviewRequirements.ChecklistLabels[key])));
            }
            if (failed.Count > 0)
            {
                details.Add("không đạt: " + string.Join(", ",
                    failed.Select(key => PublicReviewRequirements.ChecklistLabels[key])));
            }

            blockers.Add(Blocker(
                ApproveBlockerCodes.ChecklistIncomplete,
                $"Checklist chưa đạt đủ {checklistKeys.Count} tiêu chí ({string.Join("; ", details)})."));
        }

        return blockers;
    }

    private static string? DescribeMissingViews(PublicReviewProgressDto progress)
    {
        if (progress.RequiredViewsComplete)
        {
            return null;
        }

        var parts = new List<string>();
        if (progress.MissingSceneIds.Count > 0)
        {
            parts.Add($"còn {progress.MissingSceneIds.Count} scene chưa xem");
        }
        if (progress.MissingWarningSegmentIds.Count > 0)
        {
            parts.Add($"còn {progress.MissingWarningSegmentIds.Count} đoạn audio có cảnh báo chưa nghe");
        }
        if (progress.NeedsAtLeastOneAudio)
        {
            parts.Add("chưa nghe thử đoạn audio nào");
        }

        return $"Chưa xem đủ phần bắt buộc ({string.Join("; ", parts)}).";
    }

    private static void EnsureRequiredViewsComplete(ReviewContext context, ReviewContent content, string action)
    {
        var message = DescribeMissingViews(BuildProgress(context.Item, content));
        if (message != null)
        {
            throw new BadRequestException($"Chưa thể {action}: {message}");
        }
    }

    private static ApproveBlockerDto Blocker(string code, string message) =>
        new() { Code = code, Message = message };

    public async Task<PublicReviewDecisionResultDto> ApproveAsync(
        int actorUserId, int itemId, ApproveRequestDto? request = null, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var content = await LoadContentAsync(context.Version.Id, cancellationToken);
        content = await WithProposedCategoriesAsync(content, context.Item, cancellationToken);
        var blockers = EvaluateApproveBlockers(context, content);

        var ownContent = blockers.FirstOrDefault(blocker => blocker.Code == ApproveBlockerCodes.OwnContent);
        if (ownContent != null)
        {
            throw new ForbiddenException(ownContent.Message);
        }
        // Yêu cầu còn sót của phụ huynh (tính năng chia sẻ đã gỡ) không được lên thư viện, kể cả khi đủ điều kiện duyệt.
        var author = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(context.Story.AuthorUserId, cancellationToken);
        if (author?.Role != UserRole.ContentCreator)
        {
            throw new ConflictException("Tác giả của truyện này không còn được đăng truyện lên thư viện.", "AUTHOR_CANNOT_PUBLISH");
        }
        if (StoryModerationPolicy.IsRemovedAndLocked(context.Story))
        {
            throw new ConflictException("STORY_REMOVED_AND_LOCKED", "STORY_REMOVED_AND_LOCKED");
        }
        if (blockers.Count > 0)
        {
            throw new BadRequestException(
                "Chưa thể Approve: " + string.Join(" ", blockers.Select(blocker => blocker.Message)));
        }

        var findingService = new ModerationFindingService(_unitOfWork);
        var verdictPlan = await findingService.PlanVerdictsAsync(context.Item, context.Version,
            request?.FindingVerdicts, FindingVerdictMode.Approve, cancellationToken);

        var result = await DecideAsync(
            context,
            ModerationItemStatus.Approved,
            VersionReviewStatus.Approved,
            StoryModerationOutcome.Approved,
            violatedParts: [],
            targetVersion: context.Version,
            archiveReason: null,
            decisionKey: "approved",
            reason: null,
            feedbackJson: null,
            publish: true,
            auditAction: "PublicStoryReviewApproved",
            findings: null,
            verdictPlan,
            cancellationToken);

        return result;
    }

    public async Task<PublicReviewDecisionResultDto> RequestChangesAsync(
        int actorUserId,
        int itemId,
        RequestChangesDto request,
        CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var generalNote = request.GeneralNote?.Trim() ?? string.Empty;
        if (generalNote.Length == 0)
        {
            throw new BadRequestException("Phải ghi chú chung khi Yêu cầu sửa.");
        }
        if (generalNote.Length > PublicReviewRequirements.MaxGeneralNoteLength)
        {
            throw new BadRequestException(
                $"Ghi chú chung tối đa {PublicReviewRequirements.MaxGeneralNoteLength} ký tự.");
        }

        var requested = request.Parts ?? new List<ChangeRequestPartDto>();
        StoryModerationPolicy.VerifyReadingMediaOnlyDecision(context.Story, request.ReadingMediaOnlyVerified, requested);

        var content = await LoadContentAsync(context.Version.Id, cancellationToken);
        EnsureRequiredViewsComplete(context, content, "Yêu cầu sửa");
        var findingService = new ModerationFindingService(_unitOfWork);
        var verdictPlan = await findingService.PlanVerdictsAsync(context.Item, context.Version,
            request.FindingVerdicts, FindingVerdictMode.RequestChanges, cancellationToken);
        var carried = verdictPlan.Carried;
        var drafts = await findingService.PrepareAsync(context.Story, context.Version, requested,
            required: carried.Count == 0, cancellationToken);
        if (carried.Count + drafts.Findings.Count > PublicReviewRequirements.MaxChangeParts)
            throw new BadRequestException($"Tối đa {PublicReviewRequirements.MaxChangeParts} phần cần sửa trong một lần.");
        var allFindings = carried.Concat(drafts.Findings).ToList();
        var parts = drafts.Parts
            .Concat(carried.Select(f => new ChangeRequestPartDto
            {
                PartType = f.PartType, Quote = f.Quote, Note = f.Note,
                Severity = f.Severity.ToString(),
                SafetyReasons = ModerationFindingService.ReadSafetyReasons(f.SafetyReasonsJson).ToList()
            }))
            .ToList();
        var violatedParts = StoryModerationParts.FromChangeParts(parts);
        if (violatedParts.Count == 0)
        {
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        }

        var targetVersion = await ResolveTargetVersionAsync(context, request.TargetVersionId, cancellationToken);
        var feedbackJson = JsonSerializer.Serialize(new
        {
            generalNote,
            readingMediaOnlyVerified = StoryModerationPolicy.IsReadingMediaOnly(context.Story),
            outcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
            violatedParts,
            targetVersionId = targetVersion.Id,
            parts = parts.Select(part => new
            {
                partType = part.PartType,
                partId = part.PartId,
                quote = part.Quote,
                note = part.Note,
                severity = part.Severity ?? "Minor",
                safetyReasons = part.SafetyReasons ?? new List<string>()
            })
        });

        return await DecideAsync(
            context,
            ModerationItemStatus.ChangesRequested,
            VersionReviewStatus.ChangesRequested,
            StoryModerationOutcome.RequestEditAndResubmit,
            violatedParts,
            targetVersion,
            archiveReason: null,
            decisionKey: "changes_requested",
            reason: generalNote,
            feedbackJson,
            publish: false,
            auditAction: "PublicStoryReviewChangesRequested",
            findings: allFindings,
            verdictPlan,
            cancellationToken);
    }

    public async Task<PublicReviewDecisionResultDto> RejectAsync(
        int actorUserId,
        int itemId,
        RejectRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
        {
            throw new BadRequestException("Phải ghi lý do khi Từ chối.");
        }
        if (reason.Length > PublicReviewRequirements.MaxDecisionReasonLength)
        {
            throw new BadRequestException(
                $"Lý do tối đa {PublicReviewRequirements.MaxDecisionReasonLength} ký tự.");
        }

        if (request.ArchiveReason.HasValue && request.ArchiveReason.Value is not (ArchivedReason.SafetyConcern
            or ArchivedReason.Copyright or ArchivedReason.Inappropriate))
        {
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        }

        var archiveReason = request.ArchiveReason ?? ArchivedReason.Inappropriate;
        StoryModerationPolicy.VerifyReadingMediaOnlyDecision(context.Story, request.ReadingMediaOnlyVerified);
        var rejectionReasons = StoryRejectionReasons.NormalizeAndValidate(request.RejectionReasons);
        var violatedParts = StoryModerationParts.NormalizeAndValidate(request.ViolatedParts, required: false);
        EnsureRequiredViewsComplete(
            context, await LoadContentAsync(context.Version.Id, cancellationToken), "Từ chối");
        var verdictPlan = await new ModerationFindingService(_unitOfWork).PlanVerdictsAsync(context.Item, context.Version,
            request.FindingVerdicts, FindingVerdictMode.Reject, cancellationToken);
        var rejectDrafts = await new ModerationFindingService(_unitOfWork)
            .PrepareAsync(context.Story, context.Version, request.Parts, required: false, cancellationToken);
        var targetVersion = await ResolveTargetVersionAsync(context, request.TargetVersionId, cancellationToken);
        var feedbackJson = JsonSerializer.Serialize(new
        {
            reason,
            readingMediaOnlyVerified = StoryModerationPolicy.IsReadingMediaOnly(context.Story),
            outcome = StoryModerationOutcome.RemoveAndLock.ToString(),
            rejectionReasons,
            violatedParts,
            targetVersionId = targetVersion.Id,
            archiveReason = archiveReason.ToString()
        });

        return await DecideAsync(
            context,
            ModerationItemStatus.Rejected,
            VersionReviewStatus.Rejected,
            StoryModerationOutcome.RemoveAndLock,
            violatedParts,
            targetVersion,
            archiveReason,
            decisionKey: "rejected",
            reason,
            feedbackJson,
            publish: false,
            auditAction: "PublicStoryReviewRejected",
            findings: rejectDrafts.Findings,
            verdictPlan,
            cancellationToken);
    }

    private async Task<StoryVersion> ResolveTargetVersionAsync(
        ReviewContext context, int? targetVersionId, CancellationToken cancellationToken)
    {
        if (!targetVersionId.HasValue || targetVersionId.Value == context.Version.Id)
        {
            return context.Version;
        }

        var target = await _unitOfWork.Repository<StoryVersion>()
            .GetByIdAsync(targetVersionId.Value, cancellationToken);
        if (target == null || target.IsDeleted || target.StoryId != context.Story.Id)
        {
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        }

        return target;
    }

    private async Task<PublicReviewDecisionResultDto> DecideAsync(
        ReviewContext context,
        ModerationItemStatus itemStatus,
        VersionReviewStatus versionStatus,
        StoryModerationOutcome outcome,
        List<string> violatedParts,
        StoryVersion targetVersion,
        ArchivedReason? archiveReason,
        string decisionKey,
        string? reason,
        string? feedbackJson,
        bool publish,
        string auditAction,
        IReadOnlyList<ModerationReviewFinding>? findings,
        FindingVerdictPlan? verdictPlan,
        CancellationToken cancellationToken)
    {
        var item = context.Item;
        var version = context.Version;
        var story = context.Story;
        var now = DateTime.UtcNow;
        var wasPublished = story.IsPublished;
        var serializedParts = StoryModerationParts.Serialize(violatedParts);
        List<int>? labelsBefore = null;
        List<int>? labelsAfter = null;
        var hasEventRepos = _unitOfWork.Repository<EventSubmission>() != null && _unitOfWork.Repository<Event>() != null;
        var releasedDueToAccessChange = false;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            if (hasEventRepos)
            {
                await EventSubmissionModerationAccess.AcquireEventAndStoryLocksAsync(
                    _unitOfWork, story.Id, version.Id, now, cancellationToken, includeExpired: true);
                var fresh = await _unitOfWork.Repository<ModerationItem>()
                    .FirstOrDefaultAsync(x => x.Id == item.Id, cancellationToken: cancellationToken)
                    ?? throw new NotFoundException("Mục kiểm duyệt", item.Id);
                if (fresh.Status != ModerationItemStatus.Claimed || fresh.ClaimedByUserId != context.Actor.Id)
                {
                    throw new ForbiddenException("Bạn chỉ được xử lý mục đang do chính mình nhận.");
                }

                var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
                if (ModerationQueuePolicy.IsClaimExpired(fresh, claimHours, now))
                {
                    throw new ConflictException(ModerationQueuePolicy.ClaimExpiredMessage(claimHours));
                }

                if (fresh.RowVersion != item.RowVersion)
                {
                    throw new ConflictException("Mục kiểm duyệt vừa thay đổi; hãy tải lại trước khi quyết định.");
                }

                var access = await EventSubmissionModerationAccess.CheckActorAccessAsync(
                    _unitOfWork, context.Actor, item, now, cancellationToken);
                if (!access.IsAllowed)
                {
                    await EventSubmissionModerationAccess.ReleaseClaimedItemToPendingAsync(
                        _unitOfWork, _auditLogWriter, context.Actor.Id, item, access.DenialReason!, cancellationToken);
                    await _unitOfWork.CommitTransactionAsync(cancellationToken);
                    releasedDueToAccessChange = true;
                    if (_activityPublisher != null)
                    {
                        await _activityPublisher.PublishToRolesAsync(
                            StaffRoles,
                            new RealtimeActivityEvent(
                                RealtimeTopics.ModerationQueue, "released", item.Id, story.Id,
                                nameof(ModerationItemType.PublicStoryReview), context.Actor.Id),
                            cancellationToken);
                    }
                    throw new ForbiddenException(access.DenialReason!);
                }
            }

            if (verdictPlan != null)
            {
                new ModerationFindingService(_unitOfWork).ApplyVerdictPlan(verdictPlan, context.Actor.Id);
            }

            item.Status = itemStatus;
            item.DecidedByUserId = context.Actor.Id;
            item.DecidedAt = now;
            item.DecisionReason = reason;
            item.DecisionOutcome = outcome.ToString();
            item.ViolatedPartsJson = serializedParts;
            item.TargetVersionId = targetVersion.Id;
            item.Feedback = feedbackJson;
            item.RowVersion += 1;
            _unitOfWork.Repository<ModerationItem>().Update(item);
            if (findings is { Count: > 0 })
            {
                await new ModerationFindingService(_unitOfWork).SaveAsync(item, context.Actor.Id, findings, cancellationToken);
            }

            version.Moderation.ReviewStatus = versionStatus;
            version.Moderation.ReviewedByUserId = context.Actor.Id;
            version.Moderation.ReviewedAt = now;
            version.Moderation.ReviewFeedback = feedbackJson;
            _unitOfWork.Repository<StoryVersion>().Update(version);

            if (targetVersion.Id != version.Id)
            {
                targetVersion.Moderation.ReviewStatus = versionStatus;
                targetVersion.Moderation.ReviewedByUserId = context.Actor.Id;
                targetVersion.Moderation.ReviewedAt = now;
                targetVersion.Moderation.ReviewFeedback = feedbackJson;
                _unitOfWork.Repository<StoryVersion>().Update(targetVersion);
            }

            if (publish)
            {
                var wanted = PublicStoryLabels.Parse(item.ProposedContentCategoryIds);
                var repository = _unitOfWork.Repository<StoryCategory>();
                var existing = await repository.FindAsync(x => x.StoryId == story.Id, cancellationToken: cancellationToken);
                labelsBefore = existing.Select(x => x.ContentCategoryId).OrderBy(id => id).ToList();
                foreach (var link in existing.Where(link => !wanted.Contains(link.ContentCategoryId))) repository.Delete(link);
                foreach (var id in wanted.Where(id => !existing.Any(link => link.ContentCategoryId == id)))
                    await repository.AddAsync(new StoryCategory
                    {
                        StoryId = story.Id, ContentCategoryId = id, Source = TagSource.Creator
                    }, cancellationToken);
                labelsAfter = wanted;
                story.IsPublished = true;
                story.UnpublishedAt = null;
                story.PublishedAt ??= now;
                story.ChildVisibleAt ??= now;
                story.ModerationOutcome = StoryModerationOutcome.Approved;
                story.ViolatedPartsJson = null;
                story.ModerationTargetVersionId = version.Id;
                _unitOfWork.Repository<Story>().Update(story);
                await LearningArtifactDetails.ApproveHintsAsync(_unitOfWork, version.Id, null, cancellationToken);
            }
            else if (outcome == StoryModerationOutcome.RequestEditAndResubmit)
            {
                story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
                story.ViolatedPartsJson = serializedParts;
                story.ModerationTargetVersionId = targetVersion.Id;
                _unitOfWork.Repository<Story>().Update(story);
            }
            else if (outcome == StoryModerationOutcome.RemoveAndLock)
            {
                story.Status = StoryStatus.Rejected;
                story.IsPublished = false;
                story.ChildVisibleAt = null;
                story.ArchivedAt ??= now;
                story.ArchivedReason = archiveReason ?? story.ArchivedReason ?? ArchivedReason.Inappropriate;
                story.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
                story.ViolatedPartsJson = serializedParts;
                story.ModerationTargetVersionId = targetVersion.Id;
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
                _unitOfWork.Repository<Story>().Update(story);

                await CloseOtherOpenPublicReviewItemsAsync(story.Id, item.Id, now, cancellationToken);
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

                if (wasPublished && _archiveConsequences != null)
                {
                    await _archiveConsequences.ApplyAsync(
                        new StoryArchiveContext(
                            story,
                            story.ArchivedReason.Value,
                            context.Actor.Id,
                            now,
                            null),
                        cancellationToken);
                }
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            if (hasEventRepos)
            {
                await EventSubmissionModerationAccess.ApplyPublicReviewDecisionInTransactionAsync(
                    _unitOfWork, story.Id, version.Id, item.Id, itemStatus, now, cancellationToken);
            }

            // Bị từ chối thì Creator được hoàn lượt gửi duyệt; yêu cầu sửa thì không (Luồng 2, 2f).
            if (itemStatus == ModerationItemStatus.Rejected && _tokenQuotaService != null)
            {
                await _tokenQuotaService.RefundSubmissionAsync(item.Id, cancellationToken);
            }
            await _auditLogWriter.LogAsync(
                context.Actor.Id,
                auditAction,
                nameof(ModerationItem),
                item.Id,
                beforeState: new { status = ModerationItemStatus.Claimed.ToString(), labelsBefore },
                afterState: new
                {
                    status = itemStatus.ToString(),
                    outcome = outcome.ToString(),
                    violatedParts,
                    targetVersionId = targetVersion.Id,
                    storyId = story.Id,
                    storyVersionId = version.Id,
                    reason,
                    labelsAfter
                },
                cancellationToken);

            await NotifySubmitterAsync(context, decisionKey, outcome, violatedParts, targetVersion.Id, reason, findings?.Count ?? 0, cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            if (!releasedDueToAccessChange)
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            }
            throw;
        }

        if (_activityPublisher != null)
        {
            const string itemType = nameof(ModerationItemType.PublicStoryReview);
            await _activityPublisher.PublishToRolesAsync(
                StaffRoles,
                new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, decisionKey, item.Id, story.Id, itemType, context.Actor.Id),
                cancellationToken);
            await _activityPublisher.PublishToUserAsync(
                story.AuthorUserId,
                new RealtimeActivityEvent(RealtimeTopics.CreatorStories, decisionKey, item.Id, story.Id, itemType, context.Actor.Id),
                cancellationToken);
            if (publish)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_published", story.Id, story.Id, null, context.Actor.Id),
                    cancellationToken);
            }
            else if (wasPublished && outcome == StoryModerationOutcome.RemoveAndLock)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_archived", story.Id, story.Id, null, context.Actor.Id),
                    cancellationToken);
            }
            if (hasEventRepos && await _unitOfWork.Repository<EventSubmission>().ExistsAsync(
                    s => !s.IsDeleted && s.StoryId == story.Id
                         && (s.LockedStoryVersionId == version.Id || s.CurrentStoryVersionId == version.Id),
                    cancellationToken))
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.Events, "submission_reviewed", item.Id, story.Id, null, context.Actor.Id),
                    cancellationToken);
            }
        }

        return new PublicReviewDecisionResultDto
        {
            ItemId = item.Id,
            Decision = itemStatus.ToString(),
            StoryId = story.Id,
            StoryVersionId = version.Id,
            StoryPublished = story.IsPublished,
            DecidedAt = now,
            ModerationOutcome = outcome.ToString(),
            ViolatedParts = violatedParts,
            TargetVersionId = targetVersion.Id
        };
    }

    private async Task CloseOtherOpenPublicReviewItemsAsync(
        int storyId, int decidedItemId, DateTime now, CancellationToken cancellationToken)
    {
        var itemRepository = _unitOfWork.Repository<ModerationItem>();
        var open = await itemRepository.FindAsync(
            x => x.ItemType == ModerationItemType.PublicStoryReview
                 && x.StoryId == storyId
                 && x.Id != decidedItemId
                 && !x.IsDeleted
                 && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed),
            cancellationToken: cancellationToken);
        foreach (var candidate in open)
        {
            var other = await itemRepository.GetByIdAsync(candidate.Id, cancellationToken);
            if (other == null || other.IsDeleted
                || other.Status is not (ModerationItemStatus.Pending or ModerationItemStatus.Claimed))
            {
                continue;
            }

            if (other.Status == ModerationItemStatus.Pending)
            {
                other.Status = ModerationItemStatus.Withdrawn;
                other.WithdrawnAt = now;
            }
            else
            {
                other.Status = ModerationItemStatus.Closed;
                other.DecidedAt = now;
                other.ClosedReason = "story_archived";
            }

            other.RowVersion += 1;
            itemRepository.Update(other);

            if (other.StoryVersionId.HasValue)
            {
                var ver = await _unitOfWork.Repository<StoryVersion>()
                    .GetByIdAsync(other.StoryVersionId.Value, cancellationToken);
                if (ver != null && ver.Moderation.ReviewStatus == VersionReviewStatus.Pending)
                {
                    ver.Moderation.ReviewStatus = VersionReviewStatus.None;
                    ver.Moderation.ReviewSubmittedAt = null;
                    _unitOfWork.Repository<StoryVersion>().Update(ver);
                }
            }
        }
    }

    private async Task NotifySubmitterAsync(
        ReviewContext context,
        string decisionKey,
        StoryModerationOutcome outcome,
        List<string> violatedParts,
        int targetVersionId,
        string? reason,
        int findingCount,
        CancellationToken cancellationToken)
    {
        var submitterId = context.Item.CreatedByUserId;
        if (!submitterId.HasValue)
        {
            return;
        }

        var submitter = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(submitterId.Value, cancellationToken);
        if (submitter == null || submitter.IsDeleted || submitter.Status != AccountStatus.Active)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            itemId = context.Item.Id,
            itemType = ModerationItemType.PublicStoryReview.ToString(),
            storyId = context.Story.Id,
            storyVersionId = context.Version.Id,
            targetVersionId,
            storyTitle = context.Story.Title,
            decision = decisionKey,
            outcome = outcome.ToString(),
            violatedParts,
            reason,
            findingCount
        });
        await _notificationService.CreateAsync(
            submitterId.Value,
            NotificationType.ContentModerationResult,
            payload,
            cancellationToken);
    }
}
