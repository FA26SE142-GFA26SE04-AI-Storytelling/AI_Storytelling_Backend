using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class ChildMediaUrlSignerTests
{
    private readonly Mock<IMediaStorage> _storage = new();
    private readonly ChildMediaUrlSigner _sut;

    public ChildMediaUrlSignerTests()
    {
        _storage.Setup(s => s.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, TimeSpan _, CancellationToken _) => $"https://signed/{path}");
        _sut = new ChildMediaUrlSigner(_storage.Object, NullLogger<ChildMediaUrlSigner>.Instance);
    }

    [Fact]
    public async Task Signs_storage_paths_once_and_keeps_https_links()
    {
        var url = await _sut.SignAsync(new[] { "908/a.png", "908/a.png", "https://cdn/b.png", null, "http://plain/c.png" });

        Assert.Equal("https://signed/908/a.png", url("908/a.png"));
        Assert.Equal("https://cdn/b.png", url("https://cdn/b.png"));
        Assert.Null(url("http://plain/c.png"));
        Assert.Null(url(null));
        _storage.Verify(s => s.GetSignedUrlAsync("908/a.png", ChildMediaUrlSigner.Expiry, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_failed_signature_returns_null_instead_of_failing_the_whole_read()
    {
        _storage.Setup(s => s.GetSignedUrlAsync("908/broken.png", It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("storage down"));

        var url = await _sut.SignAsync(new[] { "908/ok.png", "908/broken.png" });

        Assert.Equal("https://signed/908/ok.png", url("908/ok.png"));
        Assert.Null(url("908/broken.png"));
    }

    [Fact]
    public async Task Keeps_internal_api_proxy_urls_without_signing_them()
    {
        var url = await _sut.SignAsync(new[] { "/api/v1/child/manual-stories/12/assets/34" });

        Assert.Equal("/api/v1/child/manual-stories/12/assets/34", url("/api/v1/child/manual-stories/12/assets/34"));
        _storage.Verify(s => s.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Signs_every_media_link_in_reading_content()
    {
        var content = new ReadingContentDto
        {
            Scenes =
            [
                new ReadingSceneDto
                {
                    IllustrationUrl = "908/scene.png",
                    Illustrations = [new ReadingIllustrationDto { BeatOrder = 1, Url = "908/beat1.png" }],
                    Segments = [new ReadingSegmentDto { AudioUrl = "908/seg.wav" }],
                    Interaction = new ReadingInteractionDto
                    {
                        ModelAudioUrl = "908/model.wav",
                        AudioUrls = new Dictionary<string, string> { ["prompt"] = "908/prompt.wav" },
                        Options = [new ReadingInteractionOptionDto { ImageUrl = "908/opt.png", AudioUrl = "908/opt.wav", FeedbackAudioUrl = "908/fb.wav" }]
                    }
                }
            ],
            Vocabulary = [new ReadingVocabularyDto { AudioUrl = "908/word.wav" }],
            ReadAloudPractice = new ReadAloudPracticeDto
            {
                AudioUrl = "908/practice.wav", PraiseAudioUrl = "908/praise.wav"
            },
            LessonAudioUrl = "908/lesson.wav"
        };

        await ((Application.Features.ReadingSessions.Interfaces.IChildMediaUrlSigner)_sut).SignAsync(content, CancellationToken.None);

        var scene = content.Scenes[0];
        Assert.Equal("https://signed/908/scene.png", scene.IllustrationUrl);
        Assert.Equal("https://signed/908/beat1.png", scene.Illustrations[0].Url);
        Assert.Equal("https://signed/908/seg.wav", scene.Segments[0].AudioUrl);
        Assert.Equal("https://signed/908/model.wav", scene.Interaction!.ModelAudioUrl);
        Assert.Equal("https://signed/908/prompt.wav", scene.Interaction.AudioUrls["prompt"]);
        Assert.Equal("https://signed/908/opt.png", scene.Interaction.Options[0].ImageUrl);
        Assert.Equal("https://signed/908/opt.wav", scene.Interaction.Options[0].AudioUrl);
        Assert.Equal("https://signed/908/fb.wav", scene.Interaction.Options[0].FeedbackAudioUrl);
        Assert.Equal("https://signed/908/word.wav", content.Vocabulary[0].AudioUrl);
        Assert.Equal("https://signed/908/practice.wav", content.ReadAloudPractice.AudioUrl);
        Assert.Equal("https://signed/908/praise.wav", content.ReadAloudPractice.PraiseAudioUrl);
        Assert.Equal("https://signed/908/lesson.wav", content.LessonAudioUrl);
    }

    [Fact]
    public async Task Content_pictures_use_previews()
    {
        var content = new ReadingContentDto
        {
            Scenes =
            [
                new ReadingSceneDto
                {
                    IllustrationUrl = "1/scene.png",
                    Illustrations = [new ReadingIllustrationDto { BeatOrder = 1, Url = "1/scene.png" }, new ReadingIllustrationDto { BeatOrder = 2, Url = "1/plain.png" }],
                    Segments = [new ReadingSegmentDto { AudioUrl = "1/seg.wav" }],
                    Interaction = new ReadingInteractionDto
                    {
                        SearchImageUrl = "1/scene.png",
                        Options = [new ReadingInteractionOptionDto { ImageUrl = "1/opt.png", AudioUrl = "1/opt.wav" }]
                    }
                }
            ]
        };
        var display = MediaPreview.DisplayPaths(
        [
            new MediaAsset { Url = "1/scene.png", PreviewUrl = "1/scene.png.preview.webp" },
            new MediaAsset { Url = "1/opt.png", PreviewUrl = "1/opt.png.preview.webp" }
        ]);

        await ((Application.Features.ReadingSessions.Interfaces.IChildMediaUrlSigner)_sut).SignAsync(content, CancellationToken.None, display);

        var scene = content.Scenes[0];
        Assert.Equal("https://signed/1/scene.png.preview.webp", scene.IllustrationUrl);
        Assert.Equal(["https://signed/1/scene.png.preview.webp", "https://signed/1/plain.png"], scene.Illustrations.Select(x => x.Url));
        Assert.Equal("https://signed/1/scene.png.preview.webp", scene.Interaction!.SearchImageUrl);
        Assert.Equal("https://signed/1/opt.png.preview.webp", scene.Interaction.Options[0].ImageUrl);
        Assert.Equal("https://signed/1/seg.wav", scene.Segments[0].AudioUrl);
        Assert.Equal("https://signed/1/opt.wav", scene.Interaction.Options[0].AudioUrl);
    }

    [Fact]
    public async Task Signs_age_9_cards_nodes_lines_and_scene_pictures()
    {
        var card = (string path) => new ReadingInteractionOptionDto { AudioUrl = path };
        var interaction = new ReadingInteractionDto
        {
            EditSentences = [card("908/edit.wav")],
            Reasons = [card("908/reason.wav")],
            Outcomes = [card("908/outcome.wav")],
            Cards = [card("908/relation.wav")],
            Nodes = [new ReadingMapNodeDto(1, "Na", "908/node.png", "908/node.wav")],
            Lines = [new ReadingLineDto { AudioUrl = "908/line.wav" }],
            Effects = [new ReadingPairCardDto { AudioUrl = "908/effect.wav" }],
            Causes = [new ReadingPairCardDto { AudioUrl = "908/cause.wav" }],
            SceneImageUrl = "908/scene-picture.png"
        };
        var content = new ReadingContentDto { Scenes = [new ReadingSceneDto { Interaction = interaction }] };

        await ((Application.Features.ReadingSessions.Interfaces.IChildMediaUrlSigner)_sut).SignAsync(content, CancellationToken.None);

        Assert.Equal("https://signed/908/edit.wav", interaction.EditSentences![0].AudioUrl);
        Assert.Equal("https://signed/908/reason.wav", interaction.Reasons![0].AudioUrl);
        Assert.Equal("https://signed/908/outcome.wav", interaction.Outcomes![0].AudioUrl);
        Assert.Equal("https://signed/908/relation.wav", interaction.Cards![0].AudioUrl);
        Assert.Equal(("https://signed/908/node.png", "https://signed/908/node.wav"), (interaction.Nodes![0].ImageUrl, interaction.Nodes[0].AudioUrl));
        Assert.Equal("https://signed/908/line.wav", interaction.Lines![0].AudioUrl);
        Assert.Equal("https://signed/908/effect.wav", interaction.Effects![0].AudioUrl);
        Assert.Equal("https://signed/908/cause.wav", interaction.Causes![0].AudioUrl);
        Assert.Equal("https://signed/908/scene-picture.png", interaction.SceneImageUrl);
    }

    [Theory]
    [InlineData("908/practice.wav")]
    [InlineData("908/praise.wav")]
    public async Task Practice_with_an_unavailable_signed_audio_is_hidden(string brokenPath)
    {
        _storage.Setup(s => s.GetSignedUrlAsync(brokenPath, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("storage down"));
        var content = new ReadingContentDto
        {
            ReadAloudPractice = new ReadAloudPracticeDto
            {
                Text = "Thỏ con ra vườn chơi.", AudioUrl = "908/practice.wav", PraiseAudioUrl = "908/praise.wav"
            }
        };

        await ((Application.Features.ReadingSessions.Interfaces.IChildMediaUrlSigner)_sut).SignAsync(content, CancellationToken.None);

        Assert.Null(content.ReadAloudPractice);
    }
}
