using StoryPlatform.Application.Features.MediaStorage;
using Xunit;

namespace StoryPlatform.UnitTests;

// Spec: docs/superpowers/specs/2026-12-25-cover-webp-preview-design.md (mục 5.1).
public sealed class MediaPreviewTests
{
    [Fact]
    public void Key_is_built_from_the_original_path() =>
        Assert.Equal("1/a.png.preview.webp", MediaPreview.KeyFor("1/a.png"));

    [Theory]
    [InlineData("1/a.png", "1/a.png.preview.webp", "1/a.png.preview.webp")]
    [InlineData("1/a.png", null, null)]
    [InlineData(null, "1/a.png.preview.webp", null)]
    [InlineData("1/b.png", "1/a.png.preview.webp", null)]
    public void Preview_counts_only_while_it_matches_the_original(string? url, string? previewUrl, string? expected) =>
        Assert.Equal(expected, MediaPreview.ValidKey(url, previewUrl));
}
