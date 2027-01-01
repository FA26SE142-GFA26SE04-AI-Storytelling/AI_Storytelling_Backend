using System.Text.Json.Serialization;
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
/// <param name="IsSceneScoped">Chỉ dùng cảnh bé hỏi, kể cả khi câu hỏi có từ chỉ thời gian như "lúc nãy".</param>
/// <param name="AllowChat">AI là chính: được đáp lại điều bé kể, cảm nhận hoặc hỏi nghĩa từ quanh truyện (<see cref="GroundedAnswerStatuses.Chat"/>).</param>
/// <param name="MayAskBack">Lời trò chuyện được kết bằng một câu hỏi mở. Không hỏi hai lượt liền để truyện còn kể tiếp.</param>
/// <param name="OtherHearing">Cách nghe thứ hai của cùng lời nói đó, để tự đoán lại chữ bị nghe sai.</param>
/// <param name="Sections">Các đoạn bé gọi theo số trang và cảnh tương ứng; chỉ có khi bé hỏi nhiều đoạn.</param>
/// <param name="MissedParts">Loại câu hỏi hoặc nhân vật mà lần soạn đầu bỏ sót; chỉ có khi soạn lại.</param>
/// <param name="AllowInterpretation">Được suy ra điều truyện cho thấy mà không nói thẳng (<see cref="GroundedAnswerStatuses.Interpreted"/>).</param>
/// <param name="PersonMeant">Nhân vật mà "bạn ấy", "việc đó" đang chỉ tới, nhớ từ câu trước.</param>
/// <param name="UnansweredParts">Điều bé hỏi mà lần soạn đầu bỏ cuộc; lần này phải đọc lại truyện và suy ra nếu truyện có chi tiết.</param>
/// <param name="RefusedAnswer">Lời vừa soạn mà bộ kiểm tra không cho nói; lần soạn lại phải bám truyện chặt hơn.</param>
/// <param name="HeardToTheEnd">Bé đã nghe hết truyện nên hỏi đoạn kết là hỏi điều đã nghe.</param>
/// <param name="ToldAbout">Mã các câu đã nghe có nhắc tên nhân vật (hay chữ) bé hỏi; có khi bé hỏi nhân vật đó làm gì, hoặc khi AI bỏ cuộc dù truyện đã kể về nhân vật đó.</param>
/// <param name="DoubtsReply">Bé bảo câu vừa đáp sai hay hỏi vì sao lại nói vậy: đọc lại truyện và nói cho đúng, không tìm cớ.</param>
/// <param name="At">Bé đang ở trang nào: có thì được hiểu lời xin chuyển đoạn (<see cref="GroundedAnswerStatuses.GoTo"/>).</param>
/// <param name="WholeCast">Hỏi cả truyện có những nhân vật nào: AI được đọc cả phần chưa kể, nên lời đáp chỉ được có con số và tên.</param>
public sealed record GroundedAnswerRequest(
    string Utterance,
    IReadOnlyList<GroundedFactInput> Facts,
    IReadOnlyList<GroundedSentenceInput>? HeardSentences = null,
    IReadOnlyList<GroundedConversationTurn>? RecentTurns = null,
    IReadOnlyList<string>? AnswerFocus = null,
    string? AvoidRepeating = null,
    int? CurrentSceneIndex = null,
    bool IsSceneScoped = false,
    bool AllowChat = false,
    bool MayAskBack = false,
    string? OtherHearing = null,
    IReadOnlyList<NamedSection>? Sections = null,
    IReadOnlyList<string>? MissedParts = null,
    [property: JsonIgnore] StorytellingPagePosition? At = null,
    bool AllowInterpretation = false,
    string? PersonMeant = null,
    bool HeardToTheEnd = false,
    string? RefusedAnswer = null,
    IReadOnlyList<string>? UnansweredParts = null,
    bool DoubtsReply = false,
    IReadOnlyList<string>? ToldAbout = null,
    [property: JsonIgnore] bool WholeCast = false);

/// <summary>"Đoạn 2" bé nói là trang thứ hai trên màn, ứng với một cảnh trong <see cref="GroundedSentenceInput.SceneIndex"/>.</summary>
public sealed record NamedSection(int Page, int SceneIndex);

/// <summary>Một ý bé hỏi, chép lại từ chính lời bé. <paramref name="Answered"/> = false khi phần đã nghe không kể điều đó.</summary>
public sealed record GroundedQuestionPart(string Quote, bool Answered);

public sealed record GroundedAnswerClaim(
    string Text,
    IReadOnlyList<string> FactIds);

/// <param name="Listed">Bé hỏi có bao nhiêu hay có những ai, những gì: từng thứ AI tìm được, để Core đối chiếu tên và số lượng.</param>
/// <param name="LeftOut">Thứ AI có xét nhưng không đúng loại bé hỏi (giọt mưa khi hỏi con vật), để Core gỡ khỏi câu đáp nếu còn sót.</param>
/// <param name="GoToPage">Trang bé xin tới, chỉ với <see cref="GroundedAnswerStatuses.GoTo"/>; được mở hay không do Core quyết định.</param>
public sealed record GroundedAnswerDraft(
    string Status,
    IReadOnlyList<GroundedAnswerClaim> Claims,
    IReadOnlyList<GroundedQuestionPart>? Parts = null,
    int? GoToPage = null,
    IReadOnlyList<string>? Listed = null,
    IReadOnlyList<string>? LeftOut = null);

public static class GroundedAnswerStatuses
{
    public const string Answered = "ANSWERED";
    public const string InsufficientEvidence = "INSUFFICIENT_EVIDENCE";
    public const string OutOfStory = "OUT_OF_STORY";
    /// <summary>Bé không hỏi chi tiết truyện mà nói chuyện quanh truyện; lời đáp không bắt buộc dẫn câu truyện.</summary>
    public const string Chat = "CHAT";
    /// <summary>
    /// Suy ra từ truyện: tính cách, ý nghĩa, ảnh hưởng, so sánh nhân vật. Mỗi ý phải kèm việc truyện đã kể làm bằng chứng.
    /// </summary>
    public const string Interpreted = "INTERPRETED";
    /// <summary>Bé không hỏi mà xin nghe hoặc chuyển tới một đoạn, bằng cách nói quy tắc chưa biết.</summary>
    public const string GoTo = "GO_TO";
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
/// <param name="Question">Câu hỏi đã lọc thông tin riêng tư, dùng để phát hiện lời đáp đúng dữ kiện nhưng lệch câu hỏi.</param>
/// <param name="ConversationFor">Điều bé vừa nói: lời đáp là trò chuyện nên kiểm tra an toàn và không bịa chuyện trong truyện.</param>
/// <param name="Interprets">Các ý là điều suy ra: việc được nhắc phải có trong truyện, còn kết luận chỉ cần hợp lý và công bằng.</param>
/// <param name="PersonMeant">Nhân vật mà "bạn ấy" trong câu hỏi chỉ tới; nói về người khác là lạc câu hỏi.</param>
/// <param name="Lists">Các ý đếm hoặc kể tên: xét từng tên có trong truyện, đúng loại bé hỏi và đúng số đã nói.</param>
/// <param name="OtherHearing">Cách nghe thứ hai của câu hỏi, để không loại lời đáp đúng chỉ vì câu hỏi bị nghe sai một chữ.</param>
public sealed record ClaimVerificationRequest(
    IReadOnlyList<GroundedAnswerClaim> Claims,
    IReadOnlyList<GroundedFactInput> Facts,
    IReadOnlyList<GroundedSentenceInput>? HeardSentences = null,
    string? ImaginedFor = null,
    string? Question = null,
    string? ConversationFor = null,
    string? OtherHearing = null,
    IReadOnlyList<NamedSection>? Sections = null,
    bool Interprets = false,
    string? PersonMeant = null,
    bool Lists = false);

/// <param name="UnsupportedClaims">Số thứ tự (từ 1) của các ý không đủ căn cứ, để giữ lại các ý còn lại.</param>
public sealed record ClaimVerificationResult(
    bool Supported,
    string? Reason,
    IReadOnlyList<int>? UnsupportedClaims = null);

/// <summary>
/// Kiểm tra độc lập xem mọi chi tiết (nhân vật, sự kiện, nguyên nhân, kết quả, bài học) trong từng ý
/// có thực sự được hỗ trợ đầy đủ bởi các dữ kiện đã dẫn hay không. Không chắc chắn thì trả Supported = false.
/// </summary>
public interface IStorytellingClaimVerifier
{
    bool CanDispatch(ClaimVerificationRequest request);
    Task<ClaimVerificationResult?> VerifyAsync(ClaimVerificationRequest request, CancellationToken ct = default);
}
