using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>Truyện đang được dùng ở đâu (lộ trình của bé). Chỉ đọc, chỉ trả con số.</summary>
public class StoryUsageImpactReader : IStoryUsageImpactReader
{
    private readonly IUnitOfWork _unitOfWork;

    public StoryUsageImpactReader(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<StoryImpactDto?> ReadAsync(int storyId, CancellationToken cancellationToken = default)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
        if (story == null || story.IsDeleted)
        {
            return null;
        }

        return new StoryImpactDto
        {
            ActiveRoadmapItemCount = await _unitOfWork.Repository<ChildRoadmapItem>().CountAsync(
                item => item.StoryId == storyId && !item.IsDeleted
                        && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open),
                cancellationToken),
        };
    }

}
