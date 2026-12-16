using StoryPlatform.Application.Features.GenerationFailures;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.GenerationFailures;

public sealed class GenerationFailureClassifierTests
{
    [Theory]
    [InlineData("MODERATION_HARD_BLOCK")]
    [InlineData("OUTLINE_BLOCKED_CONTENT")]
    [InlineData("OUTLINE_RESTRICTED_CONTENT")]
    [InlineData("OUTLINE_CONTAINS_PII")]
    [InlineData("OUTLINE_PROMPT_LEAKAGE")]
    [InlineData("OUTLINE_GRAY_ZONE_UNRESOLVED")]
    [InlineData("CONTENT_SAFETY_BLOCKED")]
    [InlineData("CONTENT_SAFETY_SCORE_NOT_MET")]
    public void BlockedCodes_NeedAttribution(string code)
    {
        Assert.True(GenerationFailureClassifier.NeedsAttribution(code));
        Assert.Equal(GenerationFailureSource.Unknown, GenerationFailureClassifier.SourceOf(code));
    }

    [Theory]
    [InlineData("AI_TIMEOUT")]
    [InlineData("CONTENT_QUALITY_NOT_MET")]
    [InlineData("CONTENT_SAFETY_SCORE_UNAVAILABLE")]
    [InlineData("ABC_XYZ")]
    public void OtherCodes_AreSystem(string code)
    {
        Assert.False(GenerationFailureClassifier.NeedsAttribution(code));
        Assert.Equal(GenerationFailureSource.System, GenerationFailureClassifier.SourceOf(code));
    }

    [Fact]
    public void StoredCategories_KeepsCodesOnlyAndCutsAtBoundary()
    {
        static string? Stored(params string[] categories) =>
            new GenerationFailure("X", GenerationFailureSource.Unknown, categories).StoredCategories();

        Assert.Equal("violence,pii", Stored("violence", "Câu văn trích từ truyện", "pii", "VIOLENCE"));
        Assert.Null(Stored());
        Assert.Equal(new string('a', 50) + "," + new string('b', 50) + "," + new string('c', 50),
            Stored(new string('a', 50), new string('b', 50), new string('c', 50), new string('d', 50)));
    }
}
