namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public interface IStorytellingAiConsent
{
    Task<bool> IsGrantedAsync(int childProfileId, int ownerUserId, CancellationToken ct);
}
