using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

internal static class RoadmapStoryLoader
{
    public static async Task<List<RoadmapStoryDto>> LoadAsync(
        IUnitOfWork unitOfWork,
        IReadOnlyList<ReadingRoadmapItem> items,
        int? targetAge,
        CancellationToken cancellationToken)
    {
        var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
        var stories = await unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var byId = stories.ToDictionary(story => story.Id);
        var ready = targetAge is int age
            ? await RoadmapInteractionReadiness.LoadAsync(unitOfWork, storyIds, age, cancellationToken)
            : null;

        return items.OrderBy(item => item.Position).Select(item =>
        {
            byId.TryGetValue(item.StoryId, out var story);
            return new RoadmapStoryDto
            {
                StoryId = item.StoryId,
                Position = item.Position,
                Days = item.Days,
                Title = story?.Title,
                AgeBand = story?.AgeBand ?? string.Empty,
                ReadingLevel = story?.ReadingLevel,
                IsEligible = RoadmapEligibility.IsEligible(story),
                Phase = item.Phase?.ToString(),
                FocusInteractionType = item.FocusInteractionType?.ToString(),
                FocusReady = ready != null && item.FocusInteractionType is { } focus
                             && ready[item.StoryId].Contains(focus)
            };
        }).ToList();
    }
}

internal static class RoadmapCheckMapping
{
    public static RoadmapCheckDto ToDto(RoadmapCheck check) => new()
    {
        Code = check.Code,
        Passed = check.Passed,
        Message = check.Message,
        RelatedRoadmapId = check.RelatedRoadmapId,
        IsWarning = check.IsWarning
    };

    /// <summary>Cảnh báo không chặn gửi duyệt.</summary>
    public static bool AllBlockingPassed(IEnumerable<RoadmapCheck> checks) =>
        checks.All(check => check.Passed || check.IsWarning);
}
