namespace StoryPlatform.Application.Features.Moderation.Interfaces;

public interface IMinorRevisionSweepService
{
    Task<int> SendRemindersAsync(DateTime utcNow, CancellationToken ct = default);
    Task<int> UnpublishExpiredAsync(DateTime utcNow, CancellationToken ct = default);
}
