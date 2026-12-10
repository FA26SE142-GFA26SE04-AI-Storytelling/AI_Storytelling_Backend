using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class NarrationModeTests
{
    [Theory]
    [InlineData(null, "standard")]
    [InlineData("", "standard")]
    [InlineData("   ", "standard")]
    [InlineData("standard", "standard")]
    [InlineData("STANDARD", "standard")]
    [InlineData("directed", "directed")]
    [InlineData("Directed", "directed")]
    public void Normalize_ValidValues_ReturnsCanonicalMode(string? raw, string expected)
    {
        Assert.Equal(expected, NarrationModeSelection.Normalize(raw));
    }

    [Theory]
    [InlineData("multi")]
    [InlineData("fast")]
    public void Normalize_InvalidValue_ThrowsBadRequest(string raw)
    {
        Assert.Throws<BadRequestException>(() => NarrationModeSelection.Normalize(raw));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, "standard", null)]
    [InlineData("auto", null, "{\"mediaMode\":\"auto\"}")]
    [InlineData("choose", "standard", "{\"mediaMode\":\"choose\"}")]
    [InlineData(null, "directed", "{\"narrationMode\":\"directed\"}")]
    [InlineData("choose", "directed", "{\"mediaMode\":\"choose\",\"narrationMode\":\"directed\"}")]
    public void WriteMetadata_AndRead_RoundTripsAndPreservesStandardFormat(
        string? mediaMode, string? narrationMode, string? expectedJson)
    {
        var json = NarrationModeSelection.WriteMetadata(mediaMode, narrationMode);
        Assert.Equal(expectedJson, json);

        var job = new StoryGenerationJob { GenerationMetadataJson = json };
        var expectedMode = string.Equals(narrationMode, "directed", StringComparison.OrdinalIgnoreCase)
            ? NarrationModeSelection.Directed
            : NarrationModeSelection.Standard;
        Assert.Equal(expectedMode, NarrationModeSelection.Read(job));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{invalid")]
    [InlineData("{\"mediaMode\":\"choose\"}")]
    [InlineData("{\"narrationMode\":\"unknown\"}")]
    public void Read_MissingOrMalformedMetadata_DefaultsToStandard(string? json)
    {
        var job = new StoryGenerationJob { GenerationMetadataJson = json };
        Assert.Equal(NarrationModeSelection.Standard, NarrationModeSelection.Read(job));
    }
}
