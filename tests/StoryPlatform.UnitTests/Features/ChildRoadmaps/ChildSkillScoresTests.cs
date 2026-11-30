using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildSkillScoresTests
{
    [Fact]
    public async Task LoadAsync_ExcludesDeletedAttempts_ButKeepsFirstAttemptsOnHistoricalVersions()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddInteraction(2, 11, ListeningInteractionType.SceneTitle, 8);
        _h.Versions.Single(version => version.Id == 10).IsCurrent = false;
        _h.AddAttempt(1, Child, 1, true);
        _h.AddAttempt(2, Child, 2, true).IsDeleted = true;

        var score = Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Equal(10, score.StoryId);
        Assert.Equal(100, score.Score);
    }

    [Fact]
    public async Task LoadVoiceAsync_ExcludesDeletedRecordingsAndInteractionsAndParentPackages()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.AlternateReading, 8);
        _h.AddInteraction(2, 11, ListeningInteractionType.AlternateReading, 8).ParentStoryPackageId = 5;
        _h.AddInteraction(3, 12, ListeningInteractionType.AlternateReading, 8).IsDeleted = true;
        _h.AddRecording(1, Child, 1, 1, 0, 0).IsDeleted = true;
        _h.AddRecording(2, Child, 2, 1, 0, 0);
        _h.AddRecording(3, Child, 3, 1, 0, 0);

        Assert.Empty(await ChildSkillScores.LoadVoiceAsync(_h.UnitOfWork.Object, Child, default));
    }

    private readonly ChildRoadmapHarness _h = new();

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;

    [Fact]
    public async Task LoadAsync_ScoresEachInteractionFromItsFirstSession_WithStoryAndReadingLevel()
    {
        _h.Stories.Single(story => story.Id == 10).ReadingLevel = 2;
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddAttempt(1, Child, 1, false, sessionId: 1, minutes: 0);
        _h.AddAttempt(2, Child, 1, true, sessionId: 1, minutes: 1);
        _h.AddAttempt(3, Child, 1, true, sessionId: 2, minutes: 90);

        var scored = Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Equal((1, 10, 2, 8), (scored.InteractionId, scored.StoryId, scored.ReadingLevel, scored.TargetAge));
        Assert.Equal(ListeningInteractionType.InferenceQuestion, scored.Type);
        Assert.Equal(50, scored.Score);
        Assert.True(scored.Participated);
    }

    [Fact]
    public async Task LoadAsync_IgnoresOtherChildrenParentPackagesAndDeletedInteractions()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddInteraction(2, 11, ListeningInteractionType.CauseEffect, 8).ParentStoryPackageId = 5;
        _h.AddInteraction(3, 12, ListeningInteractionType.SceneTitle, 8).IsDeleted = true;
        _h.AddAttempt(1, OtherChild, 1, true);
        _h.AddAttempt(2, Child, 2, true);
        _h.AddAttempt(3, Child, 3, true);

        Assert.Empty(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));
        Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, OtherChild, default));
    }

    [Fact]
    public async Task LoadAsync_KeepsUnscoredParticipation()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddAttempt(1, Child, 1, false);

        var scored = Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Null(scored.Score);
        Assert.True(scored.Participated);
    }

    [Fact]
    public async Task LoadVoiceAsync_ReturnsOnlyThisChildsInteractionRecordingsWithWords()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.AlternateReading, 8);
        _h.AddRecording(1, Child, 1, good: 8, retry: 1, skipped: 1);
        _h.AddRecording(2, OtherChild, 1, good: 5, retry: 0, skipped: 0);
        _h.AddRecording(3, Child, 1, good: 0, retry: 0, skipped: 0);

        var voice = Assert.Single(await ChildSkillScores.LoadVoiceAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Equal((ListeningInteractionType.AlternateReading, 8, 10), (voice.Type, voice.TargetAge, voice.StoryId));
        Assert.Equal((8, 1, 1, 10), (voice.Good, voice.Retry, voice.Skipped, voice.Total));
    }
}
