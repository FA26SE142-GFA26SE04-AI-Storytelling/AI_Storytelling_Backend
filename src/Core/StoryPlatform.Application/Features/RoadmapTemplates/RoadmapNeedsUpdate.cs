using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

internal static class RoadmapNeedsUpdate
{
    // Truyện mất hẳn: admin cần thay trong lộ trình mẫu. Tạm thời chưa đọc được thì không tính.
    public static bool IsRetired(Story? story) =>
        story == null
        || story.IsDeleted
        || story.Status == StoryStatus.Rejected
        || story.ArchivedAt != null
        || (story.Scope == StoryScope.Creator && story.ModerationOutcome == StoryModerationOutcome.RemoveAndLock);

    // Bé nhận được truyện này ngay lúc này không (cùng điều kiện với bước thêm truyện cho bé).
    public static bool IsReadableNow(Story? story) =>
        story != null
        && !story.IsDeleted
        && story.Status == StoryStatus.Ready
        && story.ArchivedAt == null
        && (story.Scope != StoryScope.Creator || story.IsPublished);

    public static async Task<Dictionary<int, List<int>>> RetiredStoriesByRoadmapAsync(
        IUnitOfWork unitOfWork,
        IReadOnlyCollection<ReadingRoadmapItem> items,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, List<int>>();
        if (items.Count == 0)
        {
            return result;
        }

        var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
        var stories = await unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var byId = stories.ToDictionary(story => story.Id);

        foreach (var item in items
                     .OrderBy(candidate => candidate.ReadingRoadmapId)
                     .ThenBy(candidate => candidate.Position))
        {
            byId.TryGetValue(item.StoryId, out var story);
            if (!IsRetired(story))
            {
                continue;
            }

            if (!result.TryGetValue(item.ReadingRoadmapId, out var retired))
            {
                retired = new List<int>();
                result[item.ReadingRoadmapId] = retired;
            }

            retired.Add(item.StoryId);
        }

        return result;
    }
}
