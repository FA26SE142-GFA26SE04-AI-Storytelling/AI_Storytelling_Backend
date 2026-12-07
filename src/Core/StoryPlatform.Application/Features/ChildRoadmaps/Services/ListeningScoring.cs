using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>Hằng số của chấm điểm và báo cáo kỹ năng (Plan lộ trình Tớ Kể Chuyện mục 6 và 7). Mặc định đề xuất cho MVP.</summary>
public static class SkillReportPolicy
{
    public const int WindowDays = 30;
    public const int MinTurns = 5;
    public const int MinStories = 2;
    /// <summary>Hồ sơ kỹ năng của bé hiện số liệu ngay từ lượt có điểm đầu tiên; MinTurns/MinStories chỉ còn để cảnh báo mẫu nhỏ khi so sánh trước/sau.</summary>
    public const int ProfileMinTurns = 1;
    public const int ProfileMinStories = 1;
    public const double GoodAt = 80;
    public const double DevelopingAt = 60;
    public const int MaxReadingLevelGap = 1;
}

/// <param name="ReadingSessionId">Phiên đầu tiên có thử tương tác; null khi chưa thử lần nào.</param>
/// <param name="At">Thời điểm lần thử đầu tiên.</param>
/// <param name="Score">100 / 50 / 0 (trung bình theo thẻ với CauseEffect, TrueFalse); null khi bỏ qua, dở dang hoặc chỉ ghi nhận.</param>
/// <param name="Participated">Đã có ít nhất một lần thử.</param>
public sealed record InteractionScore(int? ReadingSessionId, DateTime? At, double? Score, bool Participated);

/// <summary>
/// Điểm một tương tác từ các lần thử của một bé. Chỉ phiên đầu tiên có thử tương tác đó được tính; đúng ngay lần đầu 100,
/// đúng sau khi thử lại 50, đã xong mà vẫn không khớp (hệ thống lộ đáp án) 0; bỏ qua / dở dang / chỉ ghi nhận thì không điểm.
/// </summary>
public static class ListeningScoreCalculator
{
    private const double FullScore = 100;
    private const double RetryScore = 50;
    private const double RevealedScore = 0;

    public static InteractionScore Score(
        ListeningInteraction interaction,
        IReadOnlyList<ListeningInteractionAttempt> attempts,
        IReadOnlyList<ListeningInteractionOption> options)
    {
        var mine = attempts
            .Where(attempt => attempt.ListeningInteractionId == interaction.Id && !attempt.IsDeleted)
            .OrderBy(attempt => attempt.AttemptedAt).ThenBy(attempt => attempt.Id).ToList();
        if (mine.Count == 0)
        {
            return new InteractionScore(null, null, null, false);
        }

        var first = mine[0];
        var session = mine.Where(attempt => attempt.ReadingSessionId == first.ReadingSessionId).ToList();
        var participated = new InteractionScore(first.ReadingSessionId, first.AttemptedAt, null, true);
        // Điểm dừng Cảm xúc / Dự đoán / Ý kiến không có đáp án đúng (đáp án khác gợi ý vẫn được khen), chỉ ghi nhận tham gia.
        var hasRightAnswer = interaction.Type != ListeningInteractionType.Checkpoint
                             || interaction.Kind == CheckpointKind.Literal;
        if (!hasRightAnswer
            || session.All(attempt => attempt.IsMatch == null)
            || !ChildListeningContent.IsAttempted(interaction, session, options))
        {
            return participated;
        }

        var units = interaction.Type is ListeningInteractionType.CauseEffect or ListeningInteractionType.TrueFalse
            ? session.Where(attempt => attempt.SelectedOptionId != null)
                .GroupBy(attempt => attempt.SelectedOptionId).Select(group => group.ToList()).ToList()
            : new List<List<ListeningInteractionAttempt>> { session };
        if (units.Count == 0)
        {
            return participated;
        }

        return new InteractionScore(first.ReadingSessionId, first.AttemptedAt, units.Average(UnitScore), true);
    }

    private static double UnitScore(List<ListeningInteractionAttempt> unit)
    {
        var index = unit.FindIndex(attempt => attempt.IsMatch == true);
        return index == 0 ? FullScore : index > 0 ? RetryScore : RevealedScore;
    }
}
