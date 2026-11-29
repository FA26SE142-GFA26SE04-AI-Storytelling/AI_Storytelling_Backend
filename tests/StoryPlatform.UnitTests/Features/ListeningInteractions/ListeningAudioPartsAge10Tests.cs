using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class ListeningAudioPartsAge10Tests
{
    [Theory]
    [InlineData(ListeningInteractionType.LogicPuzzle)]
    [InlineData(ListeningInteractionType.CompareTable)]
    [InlineData(ListeningInteractionType.ProblemPlan)]
    [InlineData(ListeningInteractionType.ConsequenceChain)]
    [InlineData(ListeningInteractionType.ParallelTracks)]
    public void EachType_RequiresInstructionPromptRetryAndItsOptionAudio(ListeningInteractionType type)
    {
        var (interaction, options) = Age10TestStory.Entities(type);
        var parts = ListeningAudioParts.For(interaction, options);
        Assert.Contains(parts, p => p.OptionId is null && p.PartKey == ListeningAudioParts.Prompt);
        Assert.Contains(parts, p => p.PartKey == ListeningAudioParts.RetryTry);
        Assert.All(options, option => Assert.Contains(parts, p => p.OptionId == option.Id && p.PartKey == ListeningAudioParts.Text));
        Assert.NotEmpty(ListeningMediaRequirements.Missing(interaction, options, []));
        if (type == ListeningInteractionType.ProblemPlan)
            Assert.All(options, option => { Assert.Contains(parts, p => p.OptionId == option.Id && p.PartKey == ListeningAudioParts.Positive);
                Assert.Contains(parts, p => p.OptionId == option.Id && p.PartKey == ListeningAudioParts.Limitation); });
        if (type is ListeningInteractionType.CompareTable or ListeningInteractionType.ParallelTracks)
            Assert.Equal(2, ListeningMediaRequirements.ImageOptions(interaction, options).Count());
        if (type == ListeningInteractionType.ParallelTracks)
            Assert.Equal(6, parts.Count(p => p.PartKey.StartsWith("track:")));
    }

    [Fact]
    public void HighlightedParts_IncludePuzzleFactsAndChainLinks()
    {
        Assert.True(ListeningAudioParts.NeedsWordTimings(ListeningInteractionType.LogicPuzzle, 1, ListeningAudioParts.Text));
        Assert.True(ListeningAudioParts.NeedsWordTimings(ListeningInteractionType.ConsequenceChain, 1, ListeningAudioParts.Feedback));
        Assert.True(ListeningAudioParts.NeedsWordTimings(ListeningInteractionType.ProblemPlan, null, ListeningAudioParts.Prompt));
        Assert.False(ListeningAudioParts.NeedsWordTimings(ListeningInteractionType.ProblemPlan, 1, ListeningAudioParts.Limitation));
    }
}
