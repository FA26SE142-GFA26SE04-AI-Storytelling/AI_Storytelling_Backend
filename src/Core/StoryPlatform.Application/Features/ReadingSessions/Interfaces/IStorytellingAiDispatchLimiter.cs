namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public enum StorytellingAiReservation
{
    Unavailable,
    Reserved,
    Duplicate,
    Capped
}

public interface IStorytellingAiDispatchLimiter
{
    Task<StorytellingAiReservation> TryReserveAsync(int readingSessionId, string normalizedTurnId, CancellationToken ct);

    /// <summary>Trả lại chỗ đã giữ khi lượt thất bại, để bé gửi lại đúng lượt đó vẫn dùng được AI hiểu ý.</summary>
    Task ReleaseAsync(int readingSessionId, string normalizedTurnId, CancellationToken ct);
}
