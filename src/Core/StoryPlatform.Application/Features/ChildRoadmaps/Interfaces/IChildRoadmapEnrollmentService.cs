using StoryPlatform.Application.Features.ChildRoadmaps;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;

public interface IChildRoadmapEnrollmentService
{
    Task<List<ChildRoadmapEnrollmentDto>> ListAsync(
        int actorUserId, int childProfileId, string? status, CancellationToken cancellationToken = default);

    Task<ChildRoadmapEnrollmentDetailDto> GetAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default);

    Task<ChildRoadmapEnrollmentDetailDto> CancelAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default);
}
