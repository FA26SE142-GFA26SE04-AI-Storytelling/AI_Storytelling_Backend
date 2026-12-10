namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public interface IChildReadAloudService
{
    Task<ReadAloudResultDto> CheckAsync(
        int childProfileId, int sessionId, int segmentId, ReadAloudRequest request, CancellationToken ct = default);
    /// <summary>Chấm giọng bé theo đoạn luyện đọc to (ListeningInteraction loại ReadAloud) của phiên.</summary>
    Task<ReadAloudResultDto> CheckPracticeAsync(
        int childProfileId, int sessionId, int interactionId, ReadAloudRequest request, CancellationToken ct = default);
    /// <summary>Chuyển lời bé nói thành chữ cho câu đố tự luận sau khi đọc; không lưu bản ghi, không chấm.</summary>
    Task<QuizTranscriptDto> TranscribeQuizAnswerAsync(
        int childProfileId, int sessionId, ReadAloudRequest request, CancellationToken ct = default);
}
