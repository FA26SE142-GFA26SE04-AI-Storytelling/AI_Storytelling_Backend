using System.Threading;
using System.Threading.Tasks;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Stories.DTOs;

namespace StoryPlatform.Application.Features.Stories.Interfaces;

public interface IStoryService
{
    Task<PagedResult<StoryDto>> GetStoriesAsync(StoryFilterRequestDto filter, CancellationToken cancellationToken = default);
    Task<PagedResult<CommunityStoryDto>> GetPublishedCreatorStoriesAsync(StoryFilterRequestDto filter, CancellationToken cancellationToken = default);
    Task<PagedResult<CommunityStoryDto>> GetMyPublishedCreatorStoriesAsync(int creatorUserId, StoryFilterRequestDto filter, CancellationToken cancellationToken = default);
    Task<ChildRecommendedStoriesDto> GetRecommendedForChildAsync(int parentUserId, int childProfileId, PageRequest page, CancellationToken cancellationToken = default);
    Task<StoryDto> GetStoryByIdAsync(int id, CancellationToken cancellationToken = default);
    Task<StoryDto> CreateStoryAsync(int authorUserId, CreateStoryRequestDto request, CancellationToken cancellationToken = default);
    Task<StoryDto> UpdateStoryAsync(int id, int currentUserId, UpdateStoryRequestDto request, CancellationToken cancellationToken = default);
    Task<bool> DeleteStoryAsync(int id, int currentUserId, CancellationToken cancellationToken = default);
    Task<bool> PublishStoryAsync(int id, int currentUserId, CancellationToken cancellationToken = default);
}
