namespace StoryPlatform.Application.Features.ReadingSessions;

public class QuizDto
{
    public int SessionId { get; set; }
    public int TotalQuestions { get; set; }
    /// <summary>Phần trăm của lần làm tốt nhất; null nếu chưa làm lần nào.</summary>
    public decimal? BestPercent { get; set; }
    public List<QuizQuestionDto> Questions { get; set; } = new();
}

public class QuizQuestionDto
{
    public int QuizItemId { get; set; }
    /// <summary>"MultipleChoice", "TrueFalse" hoặc "ShortAnswer".</summary>
    public string Type { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    /// <summary>Rỗng với tự luận ngắn.</summary>
    public List<string> Choices { get; set; } = new();
    /// <summary>Giọng đọc câu hỏi; null khi chưa tạo xong (ẩn nút nghe).</summary>
    public string? QuestionAudioUrl { get; set; }
    /// <summary>Mốc thời gian từng chữ của câu hỏi, cùng định dạng WordTimingsJson của đoạn truyện; null nếu không có.</summary>
    public string? QuestionWordTimings { get; set; }
    /// <summary>Giọng đọc từng đáp án. Chỉ có phần tử cho đáp án đã có audio; Index là vị trí trong Choices.</summary>
    public List<QuizChoiceAudioDto> ChoiceAudios { get; set; } = new();
}

public class QuizChoiceAudioDto
{
    public int Index { get; set; }
    public string AudioUrl { get; set; } = string.Empty;
    public string? WordTimings { get; set; }
}

public class SubmitQuizAnswerRequestDto
{
    public int QuizItemId { get; set; }
    public string? Answer { get; set; }
    /// <summary>Bé thử lại câu vừa trả lời sau khi xem gợi ý: chỉ chấm để khen, không tính phần trăm, EXP hay lịch sử.</summary>
    public bool IsRetry { get; set; }
}

/// <summary>Lời bé nói đã chuyển thành chữ để điền vào ô trả lời; bé đọc lại, sửa rồi mới gửi. Rỗng khi nghe chưa rõ.</summary>
public class QuizTranscriptDto
{
    public string Text { get; set; } = string.Empty;
}

public class QuizAnswerResultDto
{
    /// <summary>EXP vừa nhận cho câu này (0 nếu câu đã từng đúng hoặc chưa khớp).</summary>
    public int ExpGained { get; set; }
    public List<string> NewBadges { get; set; } = new();

    public int QuizItemId { get; set; }
    public bool IsCorrect { get; set; }
    /// <summary>Lời khen hoặc gợi ý nhẹ nhàng; không bao giờ nêu đáp án.</summary>
    public string Feedback { get; set; } = string.Empty;
    /// <summary>Gợi ý của câu khi bé trả lời chưa khớp; null khi chưa được người lớn duyệt, để trống hoặc lộ đáp án.</summary>
    public string? Hint { get; set; }
    /// <summary>Giọng đọc gợi ý; null khi không có gợi ý hoặc chưa tạo xong.</summary>
    public string? HintAudioUrl { get; set; }
    /// <summary>Giọng đọc lời phản hồi; null khi chưa tạo xong.</summary>
    public string? FeedbackAudioUrl { get; set; }
    public string? FeedbackWordTimings { get; set; }
    /// <summary>Lần làm hiện tại đã trả lời hết các câu.</summary>
    public bool RunCompleted { get; set; }
    public decimal CurrentPercent { get; set; }
    public decimal? BestPercent { get; set; }
}

public class QuizResultDto
{
    public int SessionId { get; set; }
    public int TotalQuestions { get; set; }
    /// <summary>Số câu đã trả lời / số câu đúng trong lần làm hiện tại (lần gần nhất).</summary>
    public int Answered { get; set; }
    public int Correct { get; set; }
    public decimal CurrentPercent { get; set; }
    public decimal? BestPercent { get; set; }
    public bool RunCompleted { get; set; }
}
