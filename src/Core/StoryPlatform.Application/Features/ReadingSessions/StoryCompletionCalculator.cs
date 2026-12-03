namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>% hoàn thành của một truyện; phải khớp Frontend storyCompletion (SessionRings.tsx + listeningLabels.ts).</summary>
public static class StoryCompletionCalculator
{
    // Mỗi thẻ có lượt thử riêng nên không chấm chung (khớp PER_CARD ở Frontend).
    private static readonly HashSet<string> PerCardTypes = ["TrueFalse", "CauseEffect"];

    /// <summary>Trung bình các phần có số liệu (Đọc, Tương tác, Câu đố), mỗi phần lấy lần cao nhất; null nếu chưa phần nào có số liệu.
    /// Chỉ đo tiến độ, không đo độ đúng (Plan lộ trình mục 5.3): tương tác đã làm là đủ, câu đố làm ít nhất một lần là đủ.</summary>
    public static int? Percent(IEnumerable<ParentReadingFeedbackItemDto> sessions)
    {
        int? read = null, listen = null, quiz = null;
        foreach (var item in sessions)
        {
            if (item.TotalPages > 0)
                read = Math.Max(read ?? 0, Clamp((double)item.PagesCompleted / item.TotalPages * 100));
            var done = item.ListeningInteractions.Where(x => x.Graded && !PerCardTypes.Contains(x.Type) && x.Choices.Count > 0).ToList();
            var total = done.Count + item.SkippedListeningInteractions.Count(x => x.Graded && !PerCardTypes.Contains(x.Type));
            if (total > 0)
                listen = Math.Max(listen ?? 0, Round((double)done.Count / total * 100));
            if (item.QuizTotalQuestions > 0)
                quiz = Math.Max(quiz ?? 0, item.QuizBestPercent.HasValue ? 100 : 0);
        }

        var parts = new[] { read, listen, quiz }.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        return parts.Count == 0 ? null : Round(parts.Average());
    }

    // JS Math.round với số không âm.
    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    private static int Clamp(double value) => Math.Clamp(Round(value), 0, 100);
}
