using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class SkillReportBuildersTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private static RoadmapSkill Skill(string code) => RoadmapSkillCatalog.Find(code)!;

    private static ScoredInteraction Scored(
        int id, ListeningInteractionType type, int age, int story, double? score, int daysAgo = 1, int? level = 2,
        bool participated = true) =>
        new(id, type, age, story, level, Now.AddDays(-daysAgo), score, participated);

    private static ScoredInteraction[] Inference(double[] scores, int storyCount = 3, int age = 8, int daysAgo = 1) =>
        scores.Select((score, index) => Scored(
            index + 1, ListeningInteractionType.InferenceQuestion, age, 10 + index % storyCount, score, daysAgo)).ToArray();

    private static ChildSkillResultDto Profile(string code, ScoredInteraction[] scored, VoiceRecord[]? voice = null) =>
        Assert.Single(SkillProfileBuilder.Build([Skill(code)], scored, voice ?? [], Now));

    [Theory]
    [InlineData(79.96, "Developing")]
    [InlineData(59.96, "NeedsPractice")]
    public void LabelsUseUnroundedMeans(double score, string label)
    {
        Assert.Equal(label, Profile("Inference", Inference(Enumerable.Repeat(score, 5).ToArray())).Label);
    }

    [Fact]
    public void WindowExcludesFutureScoresAndRecordings()
    {
        Assert.Equal("InsufficientData", Profile("Inference", Inference([100, 100, 100, 100, 100], daysAgo: -1)).Label);
        var futureVoice = new VoiceRecord(ListeningInteractionType.AlternateReading, 8, 10, Now.AddMinutes(1), 5, 0, 0, 5);
        Assert.Equal("InsufficientData", Profile("OralReading", [], [futureVoice]).Label);
    }

    [Theory]
    [InlineData(new[] { 100.0, 100, 100, 50, 50 }, 80.0, "Good")]
    [InlineData(new[] { 100.0, 100, 50, 50, 0 }, 60.0, "Developing")]
    [InlineData(new[] { 100.0, 100, 100, 50, 0 }, 70.0, "Developing")]
    [InlineData(new[] { 100.0, 50, 50, 50, 0 }, 50.0, "NeedsPractice")]
    public void AEnoughTurns_GetsAScoreAndALabelFromTheThresholds(double[] scores, double expected, string label)
    {
        var result = Profile("Inference", Inference(scores));

        Assert.Equal(expected, result.Score);
        Assert.Equal(label, result.Label);
        Assert.Equal(SkillLabels.Text(label), result.LabelText);
        Assert.Equal((5, 3), (result.ValidTurns, result.StoryCount));
        Assert.Equal("A", result.ScoringMode);
        Assert.Equal("Thinking", result.Domain);
    }

    [Fact]
    public void FewerThanFiveTurns_IsInsufficientButStillShowsTheObservedScore()
    {
        var result = Profile("Inference", Inference([100, 100, 50, 50]));

        Assert.Equal(SkillLabels.InsufficientData, result.Label);
        Assert.Null(result.Score);
        Assert.Equal(75, result.ObservedScore);
        Assert.Equal(4, result.ValidTurns);
    }

    [Fact]
    public void FiveTurnsFromOneStory_IsInsufficient()
    {
        var result = Profile("Inference", Inference([100, 100, 100, 100, 100], storyCount: 1));

        Assert.Equal(SkillLabels.InsufficientData, result.Label);
        Assert.Equal(1, result.StoryCount);
    }

    [Fact]
    public void TurnsWithoutAScoreAreNotCountedAsTurnsOrAsWeakness()
    {
        var scored = Inference([100, 100, 100, 100, 100]).Append(
            Scored(9, ListeningInteractionType.InferenceQuestion, 8, 12, null)).ToArray();

        var result = Profile("Inference", scored);

        Assert.Equal((5, 100.0, SkillLabels.Good), (result.ValidTurns, result.Score, result.Label));
        Assert.Equal(6, result.ParticipatedCount);
    }

    [Fact]
    public void OnlyTheLast30DaysAndTheSkillsOwnAgeCount()
    {
        var scored = Inference([100, 100, 100, 100, 100], daysAgo: 31)
            .Concat(Inference([0, 0, 0, 0, 0], age: 7)).ToArray();

        var result = Profile("Inference", scored);

        Assert.Equal((0, SkillLabels.InsufficientData), (result.ValidTurns, result.Label));
    }

    [Fact]
    public void ModeC_ShowsVoiceStatsWithoutAScoreOrWeaknessLabel()
    {
        VoiceRecord[] voice =
        [
            new(ListeningInteractionType.AlternateReading, 8, 10, Now.AddDays(-1), 8, 1, 1, 10),
            new(ListeningInteractionType.AlternateReading, 8, 11, Now.AddDays(-2), 5, 0, 0, 5),
            new(ListeningInteractionType.AlternateReading, 8, 11, Now.AddDays(-40), 9, 0, 0, 9)
        ];

        var result = Profile("OralReading", [], voice);

        Assert.Equal(SkillLabels.VoiceObservation, result.Label);
        Assert.Null(result.Score);
        Assert.Equal((2, 13, 1, 1, 15), (result.Voice!.Recordings, result.Voice.GoodWords, result.Voice.RetryWords,
            result.Voice.SkippedWords, result.Voice.TotalWords));
        Assert.Equal("C", result.ScoringMode);
    }

    [Fact]
    public void ModeC_WithoutRecordings_IsInsufficient()
    {
        Assert.Equal(SkillLabels.InsufficientData, Profile("OralReading", []).Label);
    }

    [Fact]
    public void ModeD_OnlyCountsParticipation()
    {
        ScoredInteraction[] scored =
        [
            Scored(1, ListeningInteractionType.CharacterTrial, 9, 10, null),
            Scored(2, ListeningInteractionType.WhatIf, 9, 11, null),
            Scored(3, ListeningInteractionType.WhatIf, 9, 12, null, daysAgo: 45)
        ];

        var result = Profile("Reasoning", scored);

        Assert.Equal(SkillLabels.ParticipationOnly, result.Label);
        Assert.Null(result.Score);
        Assert.Equal(2, result.ParticipatedCount);
        Assert.Equal("D", result.ScoringMode);
    }

    [Fact]
    public void ModeB_IsScoredLikeA()
    {
        ScoredInteraction[] scored = Enumerable.Range(1, 5).Select(index => Scored(
            index, ListeningInteractionType.ThoughtBubble, 8, 10 + index % 2, 100)).ToArray();

        var result = Profile("CharacterThought", scored);

        Assert.Equal((100.0, SkillLabels.Good, "B"), (result.Score, result.Label, result.ScoringMode));
    }
private static ChildRoadmapItem Step(int storyId, RoadmapPhase? phase) =>
        new() { StoryId = storyId, Phase = phase, Status = ChildRoadmapItemStatus.Completed };

    private static ChildEnrollmentSkillReportDto Report(
        string code, ChildRoadmapItem[] items, ScoredInteraction[] scored, VoiceRecord[]? voice = null) =>
        EnrollmentReportBuilder.Build(Skill(code), items, scored, voice ?? []);

    private static readonly ChildRoadmapItem[] ThreePhases =
    [
        new() { StoryId = 10, Phase = RoadmapPhase.Familiarize },
        new() { StoryId = 11, Phase = RoadmapPhase.Practice },
        new() { StoryId = 12, Phase = RoadmapPhase.Apply }
    ];

    [Fact]
    public void Comparison_BeforeAndAfterWithSimilarDifficulty_ReportsTheDeltaAsASmallSample()
    {
        ScoredInteraction[] scored =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 50, level: 2),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 11, 100, level: 3),
            Scored(3, ListeningInteractionType.InferenceQuestion, 8, 12, 100, level: 3)
        ];

        var report = Report("Inference", ThreePhases, scored);

        var comparison = report.Comparison;
        Assert.Equal(("Compared", null), (comparison.Status, comparison.Reason));
        Assert.Equal((50.0, 100.0, 50.0), (comparison.BeforeScore, comparison.AfterScore, comparison.Delta));
        Assert.Equal((1, 1, true), (comparison.BeforeTurns, comparison.AfterTurns, comparison.SmallSample));
        Assert.Equal("Mẫu nhỏ, chỉ tham khảo.", comparison.Note);
        Assert.Equal((83.3, 3), (report.OverallScore, report.OverallTurns));
    }

    [Fact]
    public void Comparison_WithFiveTurnsOnEachSide_IsNotASmallSample()
    {
        var items = new[]
        {
            Step(10, RoadmapPhase.Familiarize), Step(11, RoadmapPhase.Familiarize), Step(12, RoadmapPhase.Apply),
            Step(13, RoadmapPhase.Apply)
        };
        var scored = Enumerable.Range(1, 5).Select(index => Scored(
                index, ListeningInteractionType.InferenceQuestion, 8, index % 2 == 0 ? 10 : 11, 50))
            .Concat(Enumerable.Range(6, 5).Select(index => Scored(
                index, ListeningInteractionType.InferenceQuestion, 8, index % 2 == 0 ? 12 : 13, 100))).ToArray();

        var comparison = Report("Inference", items, scored).Comparison;

        Assert.Equal(("Compared", 50.0, false), (comparison.Status, comparison.Delta, comparison.SmallSample));
        Assert.Null(comparison.Note);
    }

    [Fact]
    public void Comparison_WithoutAResultInAPhase_IsNotComparableAndDrawsNoConclusion()
    {
        ScoredInteraction[] onlyAfter = [Scored(1, ListeningInteractionType.InferenceQuestion, 8, 12, 100)];
        ScoredInteraction[] onlyBefore = [Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 100)];

        var noBefore = Report("Inference", ThreePhases, onlyAfter);
        var noAfter = Report("Inference", ThreePhases, onlyBefore);

        Assert.Equal(("NotComparable", "no_before", null), (noBefore.Comparison.Status, noBefore.Comparison.Reason, noBefore.Comparison.Delta));
        Assert.Equal(("NotComparable", "no_after"), (noAfter.Comparison.Status, noAfter.Comparison.Reason));
        Assert.Equal(100, noBefore.OverallScore);
    }

    [Fact]
    public void Comparison_WhenTheReadingLevelsDifferTooMuch_OrAreUnknown_IsNotComparable()
    {
        ScoredInteraction[] far =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 50, level: 1),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 12, 100, level: 4)
        ];
        ScoredInteraction[] unknown =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 50, level: null),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 12, 100, level: 2)
        ];

        Assert.Equal("difficulty_gap", Report("Inference", ThreePhases, far).Comparison.Reason);
        Assert.Equal("difficulty_unknown", Report("Inference", ThreePhases, unknown).Comparison.Reason);
    }

    [Fact]
    public void Comparison_ForVoiceAndParticipationSkills_IsNeverScored()
    {
        VoiceRecord[] voice = [new(ListeningInteractionType.AlternateReading, 8, 10, Now, 8, 1, 1, 10)];
        ScoredInteraction[] trial = [Scored(1, ListeningInteractionType.CharacterTrial, 9, 10, null)];

        var oral = Report("OralReading", ThreePhases, [], voice);
        var reasoning = Report("Reasoning", ThreePhases, trial);

        Assert.Equal(("NotComparable", "mode_not_scored"), (oral.Comparison.Status, oral.Comparison.Reason));
        Assert.Equal(10, oral.Voice!.TotalWords);
        Assert.Equal("mode_not_scored", reasoning.Comparison.Reason);
        Assert.Equal(1, reasoning.ParticipatedCount);
    }

    [Fact]
    public void Report_OnlyCountsTurnsOnTheEnrollmentsStories()
    {
        ScoredInteraction[] scored =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 100),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 99, 0)
        ];

        var report = Report("Inference", ThreePhases, scored);

        Assert.Equal((1, 100.0), (report.OverallTurns, report.OverallScore));
    }
}
