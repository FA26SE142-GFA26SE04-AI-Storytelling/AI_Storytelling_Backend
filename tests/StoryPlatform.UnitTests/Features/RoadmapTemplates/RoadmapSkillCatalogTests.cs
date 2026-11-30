using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.RoadmapTemplates;

public class RoadmapSkillCatalogTests
{
    [Fact]
    public void CatalogHasUniqueAgeAppropriateSkills()
    {
        Assert.Equal(25, RoadmapSkillCatalog.All.Count);
        Assert.Equal(25, RoadmapSkillCatalog.All.Select(s => s.Code).Distinct().Count());
        Assert.Equal(5, RoadmapSkillCatalog.ForAge(6).Count);
        Assert.Equal(6, RoadmapSkillCatalog.ForAge(7).Count);
        Assert.Equal(5, RoadmapSkillCatalog.ForAge(8).Count);
        Assert.Equal(4, RoadmapSkillCatalog.ForAge(9).Count);
        Assert.Equal(5, RoadmapSkillCatalog.ForAge(10).Count);
        var inference = RoadmapSkillCatalog.Find("Inference")!;
        Assert.Equal((8, SkillDomain.Thinking, SkillScoringMode.A),
            (inference.Age, inference.Domain, inference.Mode));
        Assert.Equal([ListeningInteractionType.InferenceQuestion], inference.InteractionTypes);
        Assert.Null(RoadmapSkillCatalog.Find("unknown"));
    }

    [Fact]
    public void DomainsAndBandsFollowAge()
    {
        Assert.Equal([SkillDomain.Cognition, SkillDomain.Language, SkillDomain.Thinking],
            RoadmapSkillCatalog.DomainsForAge(6));
        Assert.Equal(AgeBand.Age_6_8, RoadmapSkillCatalog.BandFor(8));
        Assert.Equal(AgeBand.Age_9_10, RoadmapSkillCatalog.BandFor(9));
        Assert.True(RoadmapSkillCatalog.TryParseDomain("thinking", out var domain));
        Assert.Equal(SkillDomain.Thinking, domain);
        Assert.False(RoadmapSkillCatalog.TryParseDomain("TD", out _));
    }

    [Theory]
    [InlineData("Thinking", true)]
    [InlineData(" Language ", true)]
    [InlineData("TD", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("3", false)]
    [InlineData("Cognition,Language", false)]
    [InlineData("Cognition, Thinking", false)]
    public void TryParseDomain_OnlyAcceptsExactDomainNames(string? value, bool expected) =>
        Assert.Equal(expected, RoadmapSkillCatalog.TryParseDomain(value, out _));
}
