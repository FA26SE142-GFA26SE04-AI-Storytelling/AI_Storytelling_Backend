using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Domain.Entities;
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

    [Theory]
    [InlineData("1/a.png", "1/a.png.preview.webp")]
    [InlineData("1/a.wav", "1/a.wav.preview.mp3")]
    [InlineData("1/a.WAV", "1/a.WAV.preview.mp3")]
    public void Key_follows_the_kind_of_file(string url, string expected) => Assert.Equal(expected, MediaPreview.KeyFor(url));

    [Fact]
    public void Audio_preview_must_be_an_mp3()
    {
        Assert.Null(MediaPreview.ValidKey("1/a.wav", "1/a.wav.preview.webp"));
        Assert.Equal("1/a.wav.preview.mp3", MediaPreview.DisplayPaths([new MediaAsset { Url = "1/a.wav", PreviewUrl = "1/a.wav.preview.mp3" }])("1/a.wav"));
    }

    [Fact]
    public void Display_paths_use_valid_previews_only()
    {
        const string proxy = "/api/v1/child/manual-stories/1/assets/2";
        var path = MediaPreview.DisplayPaths(
        [
            new MediaAsset { Url = "1/a.png", PreviewUrl = "1/a.png.preview.webp" },
            new MediaAsset { Url = "1/a.png" }, // bản sao cùng ảnh, worker chưa ghi tới
            new MediaAsset { Url = "1/new.png", PreviewUrl = "1/old.png.preview.webp" },
            new MediaAsset { Url = proxy },
            new MediaAsset()
        ]);

        Assert.Equal("1/a.png.preview.webp", path("1/a.png"));
        Assert.Equal("1/new.png", path("1/new.png"));
        Assert.Equal(proxy, path(proxy));
        Assert.Equal("1/unknown.wav", path("1/unknown.wav"));
        Assert.Null(path(null));
    }
}
