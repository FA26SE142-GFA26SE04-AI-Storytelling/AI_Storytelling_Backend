using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>A manual roadmap assignment records an authorized supervisor's story selection.</summary>
public static class ParentStorySelection
{
    public static Task<bool> ExistsAsync(IUnitOfWork unitOfWork, int childId, int storyId, CancellationToken ct) =>
        unitOfWork.Repository<ChildRoadmapItem>().ExistsAsync(item => !item.IsDeleted
            && item.ChildProfileId == childId && item.StoryId == storyId
            && item.Source == ChildRoadmapItemSource.Manual
            && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open
                || item.Status == ChildRoadmapItemStatus.Completed), ct);

    /// <summary>Same rule as <see cref="ExistsAsync"/> for many stories in one query; keep both conditions identical.</summary>
    public static async Task<HashSet<int>> FindStoryIdsAsync(
        IUnitOfWork unitOfWork, int childId, IReadOnlyCollection<int> storyIds, CancellationToken ct)
    {
        // List, not an array: EF Core on .NET 10 cannot translate int[].Contains.
        var ids = storyIds.ToList();
        var items = await unitOfWork.Repository<ChildRoadmapItem>().FindAsync(item => !item.IsDeleted
            && item.ChildProfileId == childId && ids.Contains(item.StoryId)
            && item.Source == ChildRoadmapItemSource.Manual
            && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open
                || item.Status == ChildRoadmapItemStatus.Completed), cancellationToken: ct);
        return items.Select(item => item.StoryId).ToHashSet();
    }
}
