namespace StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion;

public interface IOutlineExpansionService
{
    Task<OutlineExpansionDto> CreateAsync(int userId, int storyId, CreateOutlineExpansionRequest request, CancellationToken ct = default);
    Task<OutlineExpansionDto> DraftAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct = default);
    Task<OutlineExpansionDto> GetAsync(int userId, int storyId, int expansionId, CancellationToken ct = default);
    Task<OutlineExpansionDto> CancelAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct = default);
    Task<OutlineExpansionDto> CloseAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct = default);
}
