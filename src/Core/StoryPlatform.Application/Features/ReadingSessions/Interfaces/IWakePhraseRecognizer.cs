namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

/// <summary>
/// Chuyển một đoạn nói ngắn thành chữ để tìm tên gọi "Tale ơi". Khác <see cref="ISpeechRecognizer"/> ở chỗ nhận gợi ý từ;
/// không trả độ tin cậy nên chỉ dùng thêm cho lệnh phát (nghe lại, kể chậm…), không dùng để hiểu câu hỏi. Không lưu âm thanh hay chữ.
/// </summary>
public interface IWakePhraseRecognizer
{
    /// <summary>Đang dùng chung model với bộ nghe câu hỏi: nghe lại lần hai chỉ ra đúng chữ cũ mà mất độ tin cậy.</summary>
    bool SharesQuestionModel { get; }

    /// <summary>Các cách nghe được, cách chắc nhất đứng đầu; không nghe ra chữ nào thì rỗng.</summary>
    Task<IReadOnlyList<string>> TranscribeAsync(byte[] audio, IReadOnlyList<string> phraseHints, CancellationToken cancellationToken = default);
}
