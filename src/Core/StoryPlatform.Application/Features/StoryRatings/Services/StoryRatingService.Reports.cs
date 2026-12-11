using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryRatings.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryRatings.Services;

public partial class StoryRatingService
{
    /// <summary>Creator xem đánh giá đang hiện của truyện mình (kể cả khi truyện đã thôi công khai).</summary>
    public async Task<StoryRatingListDto> GetForCreatorAsync(
        int creatorUserId, int storyId, StoryRatingQueryDto query, CancellationToken cancellationToken = default)
    {
        var creator = await RequireActorAsync(creatorUserId, UserRole.ContentCreator, cancellationToken);
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
        if (story == null || story.IsDeleted || story.Scope != StoryScope.Creator || story.AuthorUserId != creator.Id)
        {
            throw new NotFoundException("Truyện", storyId);
        }

        return await BuildListAsync(story.Id, query, cancellationToken);
    }
}
