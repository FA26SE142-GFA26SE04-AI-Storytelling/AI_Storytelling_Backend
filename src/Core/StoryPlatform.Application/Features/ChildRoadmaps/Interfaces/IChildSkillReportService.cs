namespace StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;

public interface IChildSkillReportService
{
    Task<ChildSkillProfileDto> GetSkillProfileAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default);
    Task<ChildEnrollmentReportDto> GetEnrollmentReportAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default);
    Task<ChildRoadmapRecommendationsDto> GetRecommendationsAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default);
}
