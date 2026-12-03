using StoryPlatform.Application.Features.ReadingSessions;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class StoryCompletionCalculatorTests
{
    private static ParentListeningFeedbackDto Done(string type, bool? match, bool graded = true) => new()
    {
        InteractionId = 1, Type = type, Graded = graded,
        Choices = [new ParentListeningChoiceDto(null, null, match, DateTime.UtcNow)]
    };

    private static ParentReadingFeedbackItemDto Item(int pages = 0, int total = 0, int quizTotal = 0, decimal? quizBest = null,
        ParentListeningFeedbackDto[]? done = null, ParentSkippedListeningDto[]? skipped = null) => new()
    {
        PagesCompleted = pages, TotalPages = total, QuizTotalQuestions = quizTotal, QuizBestPercent = quizBest,
        ListeningInteractions = done ?? [], SkippedListeningInteractions = skipped ?? []
    };

    [Fact]
    public void AllThreePartsFull_Is100() =>
        Assert.Equal(100, StoryCompletionCalculator.Percent([Item(4, 4, 3, 100, [Done("Checkpoint", true)])]));

    [Fact]
    public void HalfRead_NoListeningRight_QuizNotDone_Is17() =>
        Assert.Equal(17, StoryCompletionCalculator.Percent([Item(2, 4, 3, null, [Done("Checkpoint", false)])]));

    [Fact]
    public void NoQuiz_DropsThatPart() =>
        Assert.Equal(75, StoryCompletionCalculator.Percent([Item(2, 4, 0, null, [Done("Checkpoint", true)])]));

    [Fact]
    public void EachPartTakesTheBestSessionAndSkippedCountInTheDenominator()
    {
        var first = Item(1, 4, 0, null, [Done("Checkpoint", true)], [new ParentSkippedListeningDto(2, "Checkpoint", null, true, 1)]);
        var second = Item(3, 4, 0, null, [Done("Checkpoint", false)]);
        // Đọc: max(25, 75) = 75; Nghe: max(1/2 = 50 (làm tròn 50), 0) = 50.
        Assert.Equal(63, StoryCompletionCalculator.Percent([first, second]));
    }

    [Fact]
    public void PerCardAndUngradedInteractions_AreIgnored()
    {
        var item = Item(done: [Done("TrueFalse", true), Done("CauseEffect", true), Done("Checkpoint", true, graded: false)],
            skipped: [new ParentSkippedListeningDto(5, "TrueFalse", null, true, 1), new ParentSkippedListeningDto(6, "Checkpoint", null, false, 1)]);
        Assert.Null(StoryCompletionCalculator.Percent([item]));
    }

    [Fact]
    public void NoData_IsNull()
    {
        Assert.Null(StoryCompletionCalculator.Percent([]));
        Assert.Null(StoryCompletionCalculator.Percent([Item()]));
    }
}
