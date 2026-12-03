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

    public static async Task EnsureCanContinueAsync(IUnitOfWork uow, Story story, StoryVersion version, CancellationToken ct)
    {
        if (await IsBlockedAsync(uow, story, version, ct))
            throw new ConflictException("SAFETY_MODERATION_REQUIRED");
    }
}
