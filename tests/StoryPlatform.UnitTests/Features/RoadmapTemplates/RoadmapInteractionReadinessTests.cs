using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.RoadmapTemplates;

public class RoadmapInteractionReadinessTests
{
    [Fact]
    public async Task LoadAsync_KeepsOnlyInteractionsAvailableToTheChild()
    {
        var h = new RoadmapHarness();
        h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        h.AddReadyInteraction(10, ListeningInteractionType.SceneTitle, 7);
        h.AddReadyInteraction(10, ListeningInteractionType.CauseEffect, 8).StorySceneId = null;
        h.AddReadyInteraction(10, ListeningInteractionType.ThoughtBubble, 8).IsDeleted = true;
        h.AddReadyInteraction(10, ListeningInteractionType.ReadAloud, 8);
        h.AddReadyInteraction(10, ListeningInteractionType.AlternateReading, 8).ParentStoryPackageId = 3;
        h.Versions.Add(new StoryVersion { Id = 99, StoryId = 10, IsCurrent = false });
        h.Interactions.Add(new ListeningInteraction
            { Id = 50, StoryVersionId = 99, Type = ListeningInteractionType.SceneTitle, TargetAge = 8, StorySceneId = 1 });

        var ready = await RoadmapInteractionReadiness.LoadAsync(h.UnitOfWork.Object, [10, 11], 8, default);
        Assert.Equal([ListeningInteractionType.InferenceQuestion], ready[10]);
        Assert.Empty(ready[11]);
    }
}
