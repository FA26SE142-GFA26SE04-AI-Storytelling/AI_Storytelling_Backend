using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class ListeningAgeSetsTests
{
    [Theory]
    [InlineData(7, new[] { 7 })]
    [InlineData(null, new[] { 6, 7, 8 })]
    [InlineData(10, new[] { 6, 7, 8 })]
    [InlineData(9, new[] { 6, 7, 8 })]
    public void RequiredAges_UsesOnlyBuiltAgeInBand(int? age, int[] expected) =>
        Assert.Equal(expected, ListeningAgeSets.RequiredAgesFor(AgeBand.Age_6_8, age));

    [Fact]
    public void Band6To8_GeneratesOnlyBuiltAges() => Assert.Equal([6, 7, 8], ListeningAgeSets.TargetAgesFor(AgeBand.Age_6_8));

    [Fact]
    public void Band9To10_GeneratesAges9And10() => Assert.Equal([9, 10], ListeningAgeSets.TargetAgesFor(AgeBand.Age_9_10));

    [Theory]
    [InlineData(6, 6)]
    [InlineData(7, 7)]
    [InlineData(10, 10)]
    public void ChildMapsToOwnExactAge(int age, int expected) => Assert.Equal(expected, ListeningAgeSets.AgeFor(age));

    [Fact]
    public void ChildWithoutExactAge_MatchesNoSet() =>
        Assert.False(ListeningAgeSets.HasOwnSet(ListeningAgeSets.AgeFor(null)));
}
