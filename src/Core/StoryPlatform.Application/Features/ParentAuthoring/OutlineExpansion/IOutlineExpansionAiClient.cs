using StoryPlatform.Contracts.AI.OutlineExpansion;

namespace StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion;

public interface IOutlineExpansionAiClient
{
    Task<OutlineExpansionAiResult> GenerateAsync(OutlineExpansionAiRequest request, CancellationToken ct = default);
}
