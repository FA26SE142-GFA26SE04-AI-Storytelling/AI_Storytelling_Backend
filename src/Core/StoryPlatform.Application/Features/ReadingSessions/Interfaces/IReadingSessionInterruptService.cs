using StoryPlatform.Application.Features.ReadingSessions;

namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public interface IReadingSessionInterruptService
{
    Task<int> RequestStoryInterruptAsync(
        int storyId, CancellationToken cancellationToken = default);

    /// <summary>Như RequestStoryInterruptAsync nhưng trả mã hồ sơ các bé có phiên bị ngắt, để báo cho đúng bé.</summary>
    Task<IReadOnlyList<int>> InterruptStoryForChildrenAsync(
        int storyId, CancellationToken cancellationToken = default);

    Task<ForceExitSignalDto> CheckAsync(
        int childProfileId, int sessionId, CancellationToken cancellationToken = default);
}
