using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>
/// Trạng thái đăng ký lộ trình của bé (spec 2026-11-29 mục 4). Gọi trong giao dịch đã khóa theo bé, sau khi đổi trạng thái truyện.
/// Hoàn thành không đòi điểm tối thiểu; truyện bỏ qua hoặc gỡ không làm giảm tiến độ.
/// </summary>
public static class ChildRoadmapEnrollments
{
    public static async Task RecomputeAsync(
        IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)
    {
        var enrollmentRepository = unitOfWork.Repository<ChildRoadmapEnrollment>();
        var active = await enrollmentRepository.FindAsync(
            enrollment => enrollment.ChildProfileId == childProfileId
                          && (enrollment.Status == ChildRoadmapEnrollmentStatus.NotStarted
                              || enrollment.Status == ChildRoadmapEnrollmentStatus.InProgress),
            cancellationToken: cancellationToken);
        if (active.Count == 0)
        {
            return;
        }

        var enrollmentIds = active.Select(enrollment => enrollment.Id).ToList();
        var items = await unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
            item => item.ChildProfileId == childProfileId
                    && item.EnrollmentId != null && enrollmentIds.Contains(item.EnrollmentId.Value),
            cancellationToken: cancellationToken);

        var now = DateTime.UtcNow;
        var changed = false;
        foreach (var candidate in active)
        {
            var mine = items.Where(item => item.EnrollmentId == candidate.Id).ToList();
            var hasOpen = mine.Any(item => item.Status == ChildRoadmapItemStatus.Open);
            var hasWaiting = mine.Any(item => item.Status == ChildRoadmapItemStatus.Waiting);
            var hasCompleted = mine.Any(item => item.Status == ChildRoadmapItemStatus.Completed);

            // FindAsync trả bản không theo dõi: lấy bản đang theo dõi trước khi sửa.
            var enrollment = await enrollmentRepository.GetByIdAsync(candidate.Id, cancellationToken);
            if (enrollment == null || enrollment.IsDeleted)
            {
                continue;
            }

            var before = enrollment.Status;
            var startedBefore = enrollment.StartedAt;
            if (hasOpen || (hasWaiting && (enrollment.StartedAt.HasValue || hasCompleted)))
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.InProgress;
                enrollment.StartedAt ??= now;
            }
            else if (hasWaiting)
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.NotStarted;
            }
            else if (hasCompleted)
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.Completed;
                enrollment.StartedAt ??= now;
                enrollment.CompletedAt = now;
            }
            else
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.Cancelled;
                enrollment.CancelledAt = now;
                enrollment.CancelledByUserId = null;
            }

            if (enrollment.Status != before || enrollment.StartedAt != startedBefore)
            {
                enrollmentRepository.Update(enrollment);
                changed = true;
            }
        }

        if (changed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
