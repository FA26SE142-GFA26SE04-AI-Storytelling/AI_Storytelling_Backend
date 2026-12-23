using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record QuizAudioPart(string Key, string Text);

/// <summary>
/// Các câu cần đọc của một câu đố sau truyện: câu hỏi, từng đáp án, gợi ý đã duyệt (nếu có) và hai lời phản hồi cố định.
/// Thứ tự trả về cũng là thứ tự tạo audio; phần cuối (notMatched) có audio thì câu đố đã xong.
/// </summary>
public static class QuizAudioParts
{
    public const string Question = "question";
    public const string Hint = "hint";
    public const string Correct = "correct";
    public const string NotMatched = "notMatched";

    public static string ChoiceKey(int index) => $"choice:{index}";

    public static IReadOnlyList<QuizAudioPart> For(QuizItem item)
    {
        var parts = new List<QuizAudioPart>();
        if (!string.IsNullOrWhiteSpace(item.Question))
        {
            parts.Add(new QuizAudioPart(Question, item.Question.Trim()));
        }

        var choices = QuizRules.ParseChoices(item.Type, item.Choices);
        for (var index = 0; index < choices.Count; index++)
        {
            parts.Add(new QuizAudioPart(ChoiceKey(index), choices[index]));
        }

        // Đứng trước notMatched để câu đố chỉ được coi là xong khi gợi ý cũng đã có giọng đọc.
        if (ApprovedHint(item) is { } hint)
        {
            parts.Add(new QuizAudioPart(Hint, $"Gợi ý: {hint}"));
        }

        parts.Add(new QuizAudioPart(Correct, ChildQuizPolicy.CorrectFeedback));
        parts.Add(new QuizAudioPart(NotMatched, ChildQuizPolicy.NotMatchedFeedback));
        return parts;
    }

    /// <summary>Gợi ý bé được xem và nghe; null khi chưa được người lớn duyệt, để trống hoặc lộ đáp án.</summary>
    public static string? ApprovedHint(QuizItem item) =>
        item.HintApproved && !string.IsNullOrWhiteSpace(item.Hint) && !QuizRules.RevealsAnswer(item.Type, item.CorrectAnswer, item.Hint)
            ? item.Hint.Trim()
            : null;

    /// <summary>Audio tạo sau lần sửa cuối của câu đố mới còn khớp với chữ hiện tại.</summary>
    public static bool IsFresh(MediaAsset asset, QuizItem item) =>
        item.UpdatedAt is null || asset.CreatedAt >= item.UpdatedAt;
}
