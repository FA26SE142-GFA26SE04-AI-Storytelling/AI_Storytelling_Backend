namespace StoryPlatform.Application.Abstractions.AI;

/// <summary>
/// Ghi token của một lần Core gọi AI API cho truyện. Ghi và lưu ngay trong scope riêng, để token vẫn còn khi transaction
/// của job bị rollback. Không ném lỗi: ghi thất bại chỉ log cảnh báo.
/// </summary>
public interface IStoryAiTokenRecorder
{
    Task RecordAsync(int storyId, int? generationJobId, string endpoint, int httpStatus,
        int inputTokens, int outputTokens, CancellationToken cancellationToken = default);
}
