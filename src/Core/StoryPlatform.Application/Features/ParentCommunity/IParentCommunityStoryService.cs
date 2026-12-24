using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Moderation.DTOs;

namespace StoryPlatform.Application.Features.ParentCommunity;

/// <summary>Bản chia sẻ của phụ huynh: bản sao riêng của truyện gia đình, chỉ công khai sau khi moderator duyệt.</summary>
public interface IParentCommunityStoryService
{
    Task<CommunityShareDto> CreateAsync(int userId, CreateCommunityShareRequest request, CancellationToken ct = default);
    Task<PagedResult<CommunityShareDto>> ListAsync(int userId, int? sourceStoryId, int pageIndex, int pageSize, CancellationToken ct = default);
    Task<PublicStorySubmissionResultDto> SubmitAsync(int userId, int storyId, SubmitCommunityShareRequest request, CancellationToken ct = default);
    Task<CommunityShareDto> UpdateDescriptionAsync(int userId, int storyId, UpdateCommunityShareDescriptionRequest request, CancellationToken ct = default);
    Task<PersonalInfoReportDto> GetPersonalInfoAsync(int userId, int storyId, CancellationToken ct = default);
}
