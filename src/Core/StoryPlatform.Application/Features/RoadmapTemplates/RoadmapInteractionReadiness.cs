using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

/// <summary>Loại tương tác bé đúng tuổi thực sự nhận được trên phiên bản hiện tại (cùng điều kiện ChildListeningContent).</summary>
public static class RoadmapInteractionReadiness
{
    /// <summary>Mã các truyện có ít nhất một tương tác dùng được thuộc loại này cho đúng tuổi.</summary>
    public static async Task<List<int>> StoryIdsWithTypeAsync(
        IUnitOfWork unitOfWork, int age, ListeningInteractionType type, CancellationToken ct)
    {
        var interactions = await unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.Type == type && x.ParentStoryPackageId == null && x.TargetAge == age
                 && x.StorySceneId != null && !x.IsDeleted && type != ListeningInteractionType.ReadAloud,
            cancellationToken: ct);
        var versionIds = interactions.Select(x => x.StoryVersionId).Distinct().ToList();
        if (versionIds.Count == 0) return [];
        var versions = await unitOfWork.Repository<StoryVersion>().FindAsync(
            v => versionIds.Contains(v.Id) && v.IsCurrent && !v.IsDeleted, cancellationToken: ct);
        return versions.Select(v => v.StoryId).Distinct().ToList();
    }

    public static async Task<IReadOnlyDictionary<int, IReadOnlySet<ListeningInteractionType>>> LoadAsync(
        IUnitOfWork unitOfWork, IReadOnlyCollection<int> storyIds, int age, CancellationToken ct)
    {
        var ids = storyIds.Distinct().ToList();
        var versions = await unitOfWork.Repository<StoryVersion>().FindAsync(
            v => ids.Contains(v.StoryId) && v.IsCurrent && !v.IsDeleted, cancellationToken: ct);
        var storyByVersion = versions.ToDictionary(v => v.Id, v => v.StoryId);
        var versionIds = storyByVersion.Keys.ToList();
        var interactions = versionIds.Count == 0 ? [] : await unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => versionIds.Contains(x.StoryVersionId) && x.ParentStoryPackageId == null && x.TargetAge == age
                 && x.StorySceneId != null && !x.IsDeleted && x.Type != ListeningInteractionType.ReadAloud,
            cancellationToken: ct);
        return ids.ToDictionary(id => id,
            id => (IReadOnlySet<ListeningInteractionType>)interactions
                .Where(x => storyByVersion[x.StoryVersionId] == id).Select(x => x.Type).ToHashSet());
    }
}
