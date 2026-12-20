using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

/// <summary>
/// Tổng hợp audio trực tiếp cho câu trả lời hội thoại căn cứ dữ kiện (không chạy STT căn mốc từng chữ).
/// </summary>
public interface IStorytellingSpeechSynthesizer
{
    Task<GeneratedMedia> SynthesizeAsync(string text, CancellationToken ct = default);
}

public sealed record GroundedFactInput(
    string FactId,
    string Category,
    string Title,
    string Statement);

public sealed record GroundedSentenceInput(
    string SentenceId,
    int SceneIndex,
    string Text);

public sealed record GroundedConversationTurn(
    string ChildUtterance,
    string NarratorReply);

/// <param name="AnswerFocus">Điều bé hỏi (<see cref="StorytellingAnswerFocus"/>); HYPOTHETICAL là câu "nếu… thì sao".</param>
/// <param name="CurrentSceneIndex">Cảnh bé đang nghe: "đang làm gì" là hỏi về cảnh này trước.</param>
/// <param name="AvoidRepeating">Câu vừa trả lời cho một câu hỏi khác; chỉ có khi soạn lại vì lần đầu bị lặp.</param>
public sealed record GroundedAnswerRequest(
    string Utterance,
    IReadOnlyList<GroundedFactInput> Facts,
    IReadOnlyList<GroundedSentenceInput>? HeardSentences = null,
    IReadOnlyList<GroundedConversationTurn>? RecentTurns = null,
    IReadOnlyList<string>? AnswerFocus = null,
    string? AvoidRepeating = null,
    int? CurrentSceneIndex = null);

public sealed record GroundedAnswerClaim(
    string Text,
    IReadOnlyList<string> FactIds);

public sealed record GroundedAnswerDraft(
    string Status,
    IReadOnlyList<GroundedAnswerClaim> Claims);

public static class GroundedAnswerStatuses
{
    public const string Answered = "ANSWERED";
    public const string InsufficientEvidence = "INSUFFICIENT_EVIDENCE";
    public const string OutOfStory = "OUT_OF_STORY";
}

/// <summary>
/// Gemini soạn lời đáp ngắn có dẫn mã dữ kiện căn cứ cho câu hỏi mới của trẻ, chỉ từ tập dữ kiện Core chọn.
/// </summary>
public interface IStorytellingGroundedAnswerComposer
{
    bool CanDispatch(GroundedAnswerRequest request);
    Task<GroundedAnswerDraft?> ComposeAsync(GroundedAnswerRequest request, CancellationToken ct = default);
}

/// <param name="ImaginedFor">Câu "nếu… thì sao" của bé: lời đáp là tưởng tượng nên kiểm tra an toàn và bám nhân vật, không kiểm tra có trong truyện.</param>
public sealed record ClaimVerificationRequest(
    IReadOnlyList<GroundedAnswerClaim> Claims,
    IReadOnlyList<GroundedFactInput> Facts,
    IReadOnlyList<GroundedSentenceInput>? HeardSentences = null,
    string? ImaginedFor = null);

public sealed record ClaimVerificationResult(
    bool Supported,
    string? Reason);

/// <summary>
/// Kiểm tra độc lập xem mọi chi tiết (nhân vật, sự kiện, nguyên nhân, kết quả, bài học) trong từng ý
/// có thực sự được hỗ trợ đầy đủ bởi các dữ kiện đã dẫn hay không. Không chắc chắn thì trả Supported = false.
/// </summary>
public interface IStorytellingClaimVerifier
{
    bool CanDispatch(ClaimVerificationRequest request);
    Task<ClaimVerificationResult?> VerifyAsync(ClaimVerificationRequest request, CancellationToken ct = default);
}
