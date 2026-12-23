using System.Threading;
using System.Threading.Tasks;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Stories.DTOs;

namespace StoryPlatform.Application.Features.Stories.Interfaces;

public interface IStoryService
{
    /// <summary>Truyện phụ huynh của chính <paramref name="currentUserId"/>; danh sách không trả nội dung (Content = null).</summary>
    Task<PagedResult<StoryDto>> GetStoriesAsync(int currentUserId, StoryFilterRequestDto filter, CancellationToken cancellationToken = default);
    /// <summary>Đếm đúng tập truyện của <see cref="GetStoriesAsync"/> khi không lọc, gộp theo trạng thái, công khai và nguồn.</summary>
    Task<StorySummaryDto> GetStorySummaryAsync(int currentUserId, CancellationToken cancellationToken = default);
    Task<PagedResult<CommunityStoryDto>> GetPublishedCreatorStoriesAsync(StoryFilterRequestDto filter, CancellationToken cancellationToken = default);
    Task<PagedResult<CommunityStoryDto>> GetMyPublishedCreatorStoriesAsync(int creatorUserId, StoryFilterRequestDto filter, CancellationToken cancellationToken = default);
    Task<ChildRecommendedStoriesDto> GetRecommendedForChildAsync(int parentUserId, int childProfileId, PageRequest page, CancellationToken cancellationToken = default);
    /// <summary>Chi tiết truyện phụ huynh của chính <paramref name="currentUserId"/>; truyện của người khác coi như không tồn tại.</summary>
    Task<StoryDto> GetStoryByIdAsync(int id, int currentUserId, CancellationToken cancellationToken = default);
    Task<StoryDto> CreateStoryAsync(int authorUserId, CreateStoryRequestDto request, CancellationToken cancellationToken = default);
    Task<StoryDto> UpdateStoryAsync(int id, int currentUserId, UpdateStoryRequestDto request, CancellationToken cancellationToken = default);
    Task<bool> DeleteStoryAsync(int id, int currentUserId, CancellationToken cancellationToken = default);
    Task<bool> PublishStoryAsync(int id, int currentUserId, CancellationToken cancellationToken = default);
}
