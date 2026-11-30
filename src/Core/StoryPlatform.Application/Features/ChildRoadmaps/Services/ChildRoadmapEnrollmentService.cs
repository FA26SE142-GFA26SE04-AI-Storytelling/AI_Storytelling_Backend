using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public class ChildRoadmapEnrollmentService : IChildRoadmapEnrollmentService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;
    private readonly IChildRoadmapAdvancer _advancer;
    private readonly IChildRoadmapNotifier _notifier;
    private readonly IAuditLogWriter _auditLogWriter;

    public ChildRoadmapEnrollmentService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard guard,
        IChildRoadmapAdvancer advancer,
        IChildRoadmapNotifier notifier,
        IAuditLogWriter auditLogWriter)
    {
        _unitOfWork = unitOfWork;
        _guard = guard;
        _advancer = advancer;
        _notifier = notifier;
        _auditLogWriter = auditLogWriter;
    }

    public async Task<List<ChildRoadmapEnrollmentDto>> ListAsync(
        int actorUserId, int childProfileId, string? status, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        ChildRoadmapEnrollmentStatus? wanted = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            var name = Enum.GetNames<ChildRoadmapEnrollmentStatus>().FirstOrDefault(candidate =>
                string.Equals(candidate, status.Trim(), StringComparison.OrdinalIgnoreCase));
            if (name == null)
            {
                throw new BadRequestException("Trạng thái không hợp lệ.");
            }

            wanted = Enum.Parse<ChildRoadmapEnrollmentStatus>(name);
        }

        var enrollments = await _unitOfWork.Repository<ChildRoadmapEnrollment>().FindAsync(
            enrollment => enrollment.ChildProfileId == childProfileId && !enrollment.IsDeleted
                          && (wanted == null || enrollment.Status == wanted),
            cancellationToken: cancellationToken);
        var ordered = enrollments.OrderByDescending(enrollment => enrollment.EnrolledAt)
            .ThenByDescending(enrollment => enrollment.Id).ToList();
        var result = new List<ChildRoadmapEnrollmentDto>();
        foreach (var enrollment in ordered)
        {
            result.Add(await BuildAsync(enrollment, includeStories: false, cancellationToken));
        }

        return result;
    }

    public async Task<ChildRoadmapEnrollmentDetailDto> GetAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var enrollment = await LoadAsync(childProfileId, enrollmentId, cancellationToken);
        return (ChildRoadmapEnrollmentDetailDto)await BuildAsync(enrollment, includeStories: true, cancellationToken);
    }

    public async Task<ChildRoadmapEnrollmentDetailDto> CancelAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var itemRepository = _unitOfWork.Repository<ChildRoadmapItem>();
        var enrollmentRepository = _unitOfWork.Repository<ChildRoadmapEnrollment>();
        var removedCount = 0;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(-childProfileId, cancellationToken);
            var enrollment = await LoadAsync(childProfileId, enrollmentId, cancellationToken);
            if (enrollment.Status is not (ChildRoadmapEnrollmentStatus.NotStarted or ChildRoadmapEnrollmentStatus.InProgress))
            {
                throw new ConflictException("Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa.");
            }
            var before = enrollment.Status;
            var unread = await itemRepository.FindAsync(
                item => item.ChildProfileId == childProfileId && item.EnrollmentId == enrollmentId
                        && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open),
                cancellationToken: cancellationToken);
            var now = DateTime.UtcNow;
            foreach (var candidate in unread)
            {
                // FindAsync trả bản không theo dõi: lấy bản đang theo dõi trước khi sửa.
                var tracked = await itemRepository.GetByIdAsync(candidate.Id, cancellationToken);
                tracked!.Status = ChildRoadmapItemStatus.Removed;
                tracked.RemovedAt = now;
                tracked.RemovedByUserId = actorUserId;
                itemRepository.Update(tracked);
                removedCount++;
            }

            var trackedEnrollment = await enrollmentRepository.GetByIdAsync(enrollmentId, cancellationToken);
            trackedEnrollment!.Status = ChildRoadmapEnrollmentStatus.Cancelled;
            trackedEnrollment.CancelledAt = now;
            trackedEnrollment.CancelledByUserId = actorUserId;
            enrollmentRepository.Update(trackedEnrollment);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await RoadmapStages.RenumberWaitingAsync(_unitOfWork, childProfileId, cancellationToken);
            await _advancer.AdvanceAsync(childProfileId, cancellationToken);

            await _auditLogWriter.LogAsync(
                actorUserId, "ChildRoadmapEnrollmentCancelled", nameof(ChildRoadmapEnrollment), enrollmentId,
                beforeState: new { status = before.ToString() },
                afterState: new
                {
                    status = ChildRoadmapEnrollmentStatus.Cancelled.ToString(),
                    childProfileId,
                    roadmapId = enrollment.ReadingRoadmapId,
                    removedItems = removedCount
                },
                cancellationToken: cancellationToken);
            await _notifier.NotifyOtherSupervisorsAsync(
                childProfileId, actorUserId, NotificationType.RoadmapStoryRemoved,
                new { childProfileId, enrollmentId, cancelled = true, count = removedCount }, cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        var after = await LoadAsync(childProfileId, enrollmentId, cancellationToken);
        return (ChildRoadmapEnrollmentDetailDto)await BuildAsync(after, includeStories: true, cancellationToken);
    }

    private async Task<ChildRoadmapEnrollment> LoadAsync(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var enrollment = await _unitOfWork.Repository<ChildRoadmapEnrollment>().GetByIdAsync(enrollmentId, cancellationToken);
        if (enrollment == null || enrollment.IsDeleted || enrollment.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Đăng ký lộ trình", enrollmentId);
        }

        return enrollment;
    }

    private async Task<ChildRoadmapEnrollmentDto> BuildAsync(
        ChildRoadmapEnrollment enrollment, bool includeStories, CancellationToken cancellationToken)
    {
        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>()
            .GetByIdAsync(enrollment.ReadingRoadmapId, cancellationToken);
        var skillCodes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => skill.ReadingRoadmapId == enrollment.ReadingRoadmapId && !skill.IsDeleted,
                cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode);
        var items = (await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
                item => item.EnrollmentId == enrollment.Id && !item.IsDeleted, cancellationToken: cancellationToken))
            .OrderBy(item => item.Position).ThenBy(item => item.Id).ToList();

        var dto = includeStories ? new ChildRoadmapEnrollmentDetailDto() : new ChildRoadmapEnrollmentDto();
        dto.Id = enrollment.Id;
        dto.ChildProfileId = enrollment.ChildProfileId;
        dto.RoadmapId = enrollment.ReadingRoadmapId;
        dto.RoadmapName = roadmap?.Name ?? string.Empty;
        dto.TargetAge = roadmap?.TargetAge;
        dto.Domain = RoadmapSkillDtos.DomainOrNull(roadmap?.Domain);
        dto.Skills = RoadmapSkillDtos.ForCodes(skillCodes);
        dto.OutcomeGoal = roadmap?.OutcomeGoal;
        dto.Status = enrollment.Status.ToString();
        dto.EnrolledAt = enrollment.EnrolledAt;
        dto.StartedAt = enrollment.StartedAt;
        dto.CompletedAt = enrollment.CompletedAt;
        dto.CancelledAt = enrollment.CancelledAt;
        dto.SkippedCount = items.Count(item => item.Status == ChildRoadmapItemStatus.Skipped);
        dto.RemovedCount = items.Count(item => item.Status == ChildRoadmapItemStatus.Removed);
        dto.TotalCount = items.Count - dto.SkippedCount - dto.RemovedCount;
        dto.CompletedCount = items.Count(item => item.Status == ChildRoadmapItemStatus.Completed);

        if (dto is ChildRoadmapEnrollmentDetailDto detail)
        {
            var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
            var stories = (await _unitOfWork.Repository<Story>().FindAsync(
                story => storyIds.Contains(story.Id), cancellationToken: cancellationToken)).ToDictionary(story => story.Id);
            detail.Stories = items.Select(item => new ChildRoadmapEnrollmentStoryDto
            {
                ItemId = item.Id,
                StoryId = item.StoryId,
                Title = stories.GetValueOrDefault(item.StoryId)?.Title,
                Status = item.Status.ToString(),
                Position = item.Position,
                Phase = item.Phase?.ToString(),
                FocusInteractionType = item.FocusInteractionType?.ToString(),
                OpenedAt = item.OpenedAt,
                CompletedAt = item.CompletedAt
            }).ToList();
        }

        return dto;
    }
}
