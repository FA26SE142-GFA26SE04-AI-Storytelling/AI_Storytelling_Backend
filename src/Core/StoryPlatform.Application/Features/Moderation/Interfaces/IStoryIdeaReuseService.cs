using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Moderation.DTOs;

namespace StoryPlatform.Application.Features.Moderation.Interfaces;

public interface IStoryIdeaReuseService
{
    Task<PagedResult<RemovalRecordSummaryDto>> ListRemovalRecordsAsync(
        int actorUserId,
        int pageIndex = 1,
        int pageSize = 20,
        bool? hasSavedInput = null,
        bool? ideaReuseAllowed = null,
        CancellationToken cancellationToken = default);

    Task<SavedInputReviewDetailDto> GetSavedInputReviewAsync(
        int actorUserId,
        int storyId,
        CancellationToken cancellationToken = default);

    Task<IdeaReuseReviewDto> ReviewSavedInputAsync(
        int actorUserId,
        int storyId,
        ReviewSavedInputRequestDto request,
        CancellationToken cancellationToken = default);
}
