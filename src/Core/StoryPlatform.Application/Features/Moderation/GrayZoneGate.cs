using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

public static class GrayZoneGate
{
    public static async Task<bool> IsBlockedAsync(IUnitOfWork uow, Story story, StoryVersion version, CancellationToken ct) =>
        version.Moderation.ModerationZone == ModerationZone.HardBlock
        || await HasModeratorBlockAsync(uow, story, version, ct);

    internal static Task<bool> HasModeratorBlockAsync(IUnitOfWork uow, Story story, StoryVersion version, CancellationToken ct) =>
        story.Scope == StoryScope.Parent
            ? uow.Repository<ModerationItem>().ExistsAsync(x => x.StoryId == story.Id && x.StoryVersionId == version.Id
                && x.ParentStoryPackageId == null && !x.IsDeleted
                && x.ItemType == ModerationItemType.GrayZoneStory && x.Status == ModerationItemStatus.Blocked, ct)
            : Task.FromResult(false);

    /// <summary>Same rule as <see cref="HasModeratorBlockAsync"/> for many parent stories: the versions a moderator has blocked.</summary>
    internal static async Task<IReadOnlySet<(int StoryId, int VersionId)>> FindModeratorBlockedAsync(
        IUnitOfWork uow, IReadOnlyCollection<int> parentStoryIds, CancellationToken ct)
    {
        if (parentStoryIds.Count == 0) return new HashSet<(int, int)>();
        var ids = parentStoryIds.Distinct().ToList();
        var items = await uow.Repository<ModerationItem>().FindAsync(x => x.StoryId != null && ids.Contains(x.StoryId.Value)
            && x.ParentStoryPackageId == null && !x.IsDeleted
            && x.ItemType == ModerationItemType.GrayZoneStory && x.Status == ModerationItemStatus.Blocked, cancellationToken: ct);
        return items.Where(x => x.StoryVersionId.HasValue).Select(x => (x.StoryId!.Value, x.StoryVersionId!.Value)).ToHashSet();
    }

    public static async Task EnsureCanContinueAsync(IUnitOfWork uow, Story story, StoryVersion version, CancellationToken ct)
    {
        if (await IsBlockedAsync(uow, story, version, ct))
            throw new ConflictException("SAFETY_MODERATION_REQUIRED");
    }
}
