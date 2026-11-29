using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ListeningScoreCalculatorTests
{
    [Fact]
    public void SameTimestamp_UsesAttemptIdToSelectFirstSession_AndIgnoresOtherInteractions()
    {
        var unrelated = Attempt(1, true, session: 3);
        unrelated.ListeningInteractionId = 2;
        var first = Attempt(2, false, session: 1);
        var retry = Attempt(3, false, session: 1, minutes: 1);
        var reread = Attempt(4, true, session: 2);

        var result = Score(Interaction(), reread, retry, unrelated, first);

        Assert.Equal(1, result.ReadingSessionId);
        Assert.Equal(0, result.Score);
        Assert.Equal(first.AttemptedAt, result.At);
    }

    private static ListeningInteraction Interaction(
        ListeningInteractionType type = ListeningInteractionType.InferenceQuestion, int age = 8) =>
        new() { Id = 1, Type = type, TargetAge = age, StoryVersionId = 1 };

    private static ListeningInteractionAttempt Attempt(
        int id, bool? match, int session = 1, int minutes = 0, int? option = null) =>
        new()
        {
            Id = id, ListeningInteractionId = 1, ReadingSessionId = session, ChildProfileId = 100,
            IsMatch = match, SelectedOptionId = option, AttemptedAt = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc).AddMinutes(minutes)
        };

    private static ListeningInteractionOption Item(int id) =>
        new() { Id = id, ListeningInteractionId = 1, Role = ListeningOptionRole.Item };

    private static InteractionScore Score(ListeningInteraction interaction, params ListeningInteractionAttempt[] attempts) =>
        ListeningScoreCalculator.Score(interaction, attempts, []);

    [Theory]
    [InlineData(CheckpointKind.Emotion)]
    [InlineData(CheckpointKind.Prediction)]
    [InlineData(CheckpointKind.Opinion)]
    public void OpenCheckpoints_HaveNoRightAnswer_SoTheyNeverScoreEvenWhenTheChoiceIsNotTheSuggestedOne(CheckpointKind kind)
    {
        var interaction = Interaction(ListeningInteractionType.Checkpoint, 6);
        interaction.Kind = kind;

        var result = Score(interaction, Attempt(1, false));

        Assert.Null(result.Score);
        Assert.True(result.Participated);
        Assert.Equal(1, result.ReadingSessionId);
    }

    [Fact]
    public void LiteralCheckpoint_IsStillScored()
    {
        var interaction = Interaction(ListeningInteractionType.Checkpoint, 6);
        interaction.Kind = CheckpointKind.Literal;

        Assert.Equal(100, Score(interaction, Attempt(1, true)).Score);
        Assert.Equal(50, Score(interaction, Attempt(1, false), Attempt(2, true, minutes: 1)).Score);
        Assert.Equal(0, Score(interaction, Attempt(1, false), Attempt(2, false, minutes: 1)).Score);
    }

    [Fact]
    public void FirstAttemptCorrect_Scores100()
    {
        var result = Score(Interaction(), Attempt(1, true));

        Assert.Equal(100, result.Score);
        Assert.True(result.Participated);
        Assert.Equal(1, result.ReadingSessionId);
    }

    [Fact]
    public void CorrectAfterARetry_Scores50()
    {
        Assert.Equal(50, Score(Interaction(), Attempt(1, false), Attempt(2, true, minutes: 1)).Score);
    }

    [Fact]
    public void WrongUntilTheAnswerIsRevealed_Scores0()
    {
        Assert.Equal(0, Score(Interaction(), Attempt(1, false), Attempt(2, false, minutes: 1)).Score);
    }

    [Fact]
    public void UnfinishedInteraction_HasNoScoreButCountsAsParticipation()
    {
        var result = Score(Interaction(), Attempt(1, false));

        Assert.Null(result.Score);
        Assert.True(result.Participated);
    }

    [Fact]
    public void NoAttempts_IsNotParticipation()
    {
        var result = Score(Interaction());

        Assert.Null(result.Score);
        Assert.False(result.Participated);
        Assert.Null(result.ReadingSessionId);
    }

    [Fact]
    public void OnlyTheFirstSessionCounts_ARereadCannotRepairAWrongFirstTry()
    {
        var result = Score(Interaction(),
            Attempt(1, false, session: 1, minutes: 0), Attempt(2, false, session: 1, minutes: 1),
            Attempt(3, true, session: 2, minutes: 60));

        Assert.Equal(0, result.Score);
        Assert.Equal(1, result.ReadingSessionId);
    }

    [Fact]
    public void AttemptsWithoutAGrade_AreParticipationOnly()
    {
        var result = Score(Interaction(), Attempt(1, null));

        Assert.Null(result.Score);
        Assert.True(result.Participated);
    }

    [Fact]
    public void DeletedAttemptsAreIgnored()
    {
        var deleted = Attempt(1, true);
        deleted.IsDeleted = true;

        Assert.False(Score(Interaction(), deleted).Participated);
    }

    [Fact]
    public void CauseEffect_AveragesTheScoreOfEachEffectCard()
    {
        var interaction = Interaction(ListeningInteractionType.CauseEffect);
        ListeningInteractionOption[] options = [Item(1), Item(2), Item(3)];
        ListeningInteractionAttempt[] attempts =
        [
            Attempt(1, true, option: 1, minutes: 0),
            Attempt(2, false, option: 2, minutes: 1), Attempt(3, true, option: 2, minutes: 2),
            Attempt(4, false, option: 3, minutes: 3), Attempt(5, false, option: 3, minutes: 4)
        ];

        var result = ListeningScoreCalculator.Score(interaction, attempts, options);

        Assert.Equal(50, result.Score);
    }

    [Fact]
    public void TrueFalse_AveragesTheScoreOfEachStatement()
    {
        var interaction = Interaction(ListeningInteractionType.TrueFalse, 7);
        ListeningInteractionAttempt[] attempts =
        [
            Attempt(1, true, option: 1, minutes: 0),
            Attempt(2, false, option: 2, minutes: 1), Attempt(3, false, option: 2, minutes: 2)
        ];

        Assert.Equal(50, ListeningScoreCalculator.Score(interaction, attempts, []).Score);
    }

    [Theory]
    [InlineData(new[] { false, true }, 50.0)]
    [InlineData(new[] { true }, 100.0)]
    [InlineData(new[] { false, false }, 0.0)]
    public void EventOrdering_FollowsTheRevealRuleOfAge7(bool[] results, double expected)
    {
        var interaction = Interaction(ListeningInteractionType.EventOrdering, 7);
        var attempts = results.Select((match, index) => Attempt(index + 1, match, minutes: index)).ToArray();

        Assert.Equal(expected, Score(interaction, attempts).Score);
    }

    [Fact]
    public void EventOrdering_OneWrongOrderIsStillUnfinishedAtAge7()
    {
        Assert.Null(Score(Interaction(ListeningInteractionType.EventOrdering, 7), Attempt(1, false)).Score);
    }
}
