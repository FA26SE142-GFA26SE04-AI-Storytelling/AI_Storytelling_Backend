namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public interface IChildListeningService
{
    Task SaveStepsAsync(int childProfileId, int sessionId, int interactionId,
        ListeningStepsRequestDto request, CancellationToken ct = default);
    /// <summary>Bé nghe lại cảnh: các lượt làm hiện có của tương tác thành vòng cũ để làm lại; lịch sử vẫn giữ, lượt mới không tính điểm.</summary>
    Task ReplayAsync(int childProfileId, int sessionId, int interactionId, CancellationToken ct = default);
    Task<ListeningAttemptResultDto> SubmitAttemptAsync(int childProfileId, int sessionId, int interactionId,
        SubmitListeningAttemptRequestDto request, CancellationToken ct = default);
}
