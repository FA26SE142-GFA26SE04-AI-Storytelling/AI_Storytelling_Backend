using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

namespace StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;

public interface IRoadmapTemplateService
{
    Task<RoadmapDetailDto> CreateAsync(
        int actorUserId, SaveRoadmapRequestDto request, CancellationToken cancellationToken = default);

    Task<RoadmapDetailDto> UpdateAsync(
        int actorUserId, int roadmapId, SaveRoadmapRequestDto request,
        CancellationToken cancellationToken = default);

    Task<RoadmapDetailDto> GetAsync(
        int actorUserId, int roadmapId, CancellationToken cancellationToken = default);

    /// <summary>Lĩnh vực và kỹ năng của một tuổi (6–10) cho màn soạn lộ trình.</summary>
    Task<RoadmapSkillCatalogDto> GetSkillsAsync(
        int actorUserId, int age, CancellationToken cancellationToken = default);

    Task<RoadmapCloneResultDto> CloneAsync(
        int actorUserId, int roadmapId, CancellationToken cancellationToken = default);

    Task<RoadmapDetailDto> ArchiveAsync(
        int actorUserId, int roadmapId, ArchiveRoadmapRequestDto request,
        CancellationToken cancellationToken = default);

    Task<PagedResult<CandidateStoryDto>> ListCandidatesAsync(
        int actorUserId, CandidateQueryDto query, CancellationToken cancellationToken = default);

    Task<RoadmapDetailDto> SetItemsAsync(
        int actorUserId, int roadmapId, SetRoadmapItemsRequestDto request,
        CancellationToken cancellationToken = default);

    Task<RoadmapSubmitResultDto> SubmitAsync(
        int actorUserId, int roadmapId, CancellationToken cancellationToken = default);

    Task<RoadmapSubmitResultDto> WithdrawAsync(
        int actorUserId, int roadmapId, CancellationToken cancellationToken = default);

    Task<PagedResult<RoadmapListItemDto>> ListAsync(
        int actorUserId, RoadmapListQueryDto query, CancellationToken cancellationToken = default);
}
