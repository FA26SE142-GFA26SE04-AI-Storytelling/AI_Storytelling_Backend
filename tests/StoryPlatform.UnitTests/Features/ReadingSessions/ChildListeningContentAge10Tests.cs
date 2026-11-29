using System.Text.Json;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class ChildListeningContentAge10Tests
{
    [Theory]
    [InlineData(T.LogicPuzzle)] [InlineData(T.CompareTable)] [InlineData(T.ProblemPlan)] [InlineData(T.ConsequenceChain)] [InlineData(T.ParallelTracks)]
    public void Content_SendsAge10ShapeWithoutGradingAnswers_AndHidesForAge9(T type)
    {
        var h = new ReadingHarness();
        var scene = h.AddScene(0, Age10TestStory.Content);
        var (interaction, options) = Age10TestStory.Entities(type);
        interaction.StorySceneId = scene.Id; interaction.StoryVersionId = ReadingHarness.Version;
        h.ListeningOptions.AddRange(options); h.AddListeningMedia(interaction);
        ReadingInteractionDto? Build(int age, int session = 1) => ChildListeningContent.Build(session, age, h.Scenes, [], [interaction], options, h.Assets, [])
            .GetValueOrDefault(scene.Id)?.Interaction;
        var dto = Assert.IsType<ReadingInteractionDto>(Build(10));
        Assert.True(dto.Graded); Assert.Equal(2, dto.MaxChoices); Assert.False(dto.AllowsFreeAnswer);
        Assert.Null(Build(9));
        var json = JsonSerializer.Serialize(dto);
        foreach (var key in new[] { "IsMatch", "CorrectOrder", "UsedFacts", "AcceptedOrders", "Counterpoint", "CardIndex", "CrossExplanation", "MeetingCardIndex" })
            Assert.DoesNotContain(key, json, StringComparison.OrdinalIgnoreCase);
        Assert.False(dto.AudioUrls.ContainsKey(ListeningAudioParts.Explanation));
        Assert.Equal(json, JsonSerializer.Serialize(Build(10)));
        if (type == T.LogicPuzzle) { Assert.Equal(3, dto.Facts!.Count); Assert.Equal(3, dto.Options.Count); }
        if (type == T.CompareTable) { Assert.Equal(2, dto.Subjects!.Count); Assert.Equal(6, dto.CompareCards!.Count); }
        if (type == T.ProblemPlan) { Assert.Equal(6, dto.PlanCards!.Count); Assert.Equal(4, dto.PlanSlots); }
        if (type == T.ConsequenceChain) { Assert.Equal(5, dto.ChainCards!.Count); Assert.Equal(3, dto.SlotCount); }
        if (type == T.ParallelTracks)
        {
            Assert.Equal(2, dto.Tracks!.Count); Assert.Equal("meet", dto.MeetingSlot);
            Assert.Equal(4, dto.Tracks.SelectMany(t => t.Events).Count(e => e.SlotKey is not null));
            Assert.All(dto.Tracks.SelectMany(t => t.Events).Where(e => e.SlotKey is not null), entry => Assert.Null(entry.Text));
        }
        h.Assets[0].Status = MediaStatus.ManualReview;
        Assert.Null(Build(10));
    }

    [Theory]
    [InlineData(T.LogicPuzzle)] [InlineData(T.ParallelTracks)]
    public void Content_MalformedLayoutNeverReachesChild(T type)
    {
        var h = new ReadingHarness(); var scene = h.AddScene(0, Age10TestStory.Content);
        var (interaction, options) = Age10TestStory.Entities(type);
        interaction.StorySceneId = scene.Id; h.ListeningOptions.AddRange(options); h.AddListeningMedia(interaction);
        interaction.LayoutJson = "{}";
        Assert.Empty(ChildListeningContent.Build(1, 10, h.Scenes, [], [interaction], options, h.Assets, []));
    }
}
