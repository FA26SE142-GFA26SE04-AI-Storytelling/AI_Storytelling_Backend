using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed class StorytellingAiConsent(IUnitOfWork unitOfWork) : IStorytellingAiConsent
{
    public async Task<bool> IsGrantedAsync(int childProfileId, int ownerUserId, CancellationToken ct)
    {
        var policy = await unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId && !value.IsDeleted
                && value.ChildProfile != null && !value.ChildProfile.IsDeleted
                && value.ChildProfile.OwnerUserId == ownerUserId, cancellationToken: ct);
        return AiIntentConsentPolicy.IsGranted(policy, ownerUserId);
    }
}
