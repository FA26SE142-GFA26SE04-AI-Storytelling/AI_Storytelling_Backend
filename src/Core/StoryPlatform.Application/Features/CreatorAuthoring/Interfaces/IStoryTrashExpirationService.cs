namespace StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;

public interface IStoryTrashExpirationService
{
    Task<int> PurgeExpiredAsync(DateTime utcNow, int batchSize = 50, CancellationToken ct = default);
}
