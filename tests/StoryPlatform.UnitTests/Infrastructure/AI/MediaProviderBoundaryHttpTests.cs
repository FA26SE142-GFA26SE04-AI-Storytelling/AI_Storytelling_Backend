using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class MediaProviderBoundaryHttpTests
{
    private static readonly byte[] ValidPngBytes =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x00];

    private static readonly string[] SentinelValues =
    [
        "SENTINEL_CHILD_PROFILE_999",
        "SENTINEL_CREATOR_USER_888",
        "SENTINEL_CONSENT_GUARDIAN_777",
        "SENTINEL_TTS_FINGERPRINT_666",
        "SENTINEL_PACKAGE_AUDIENCE_555",
        "acceptedInput",
        "acceptedContext",
        "childProfileId",
        "creatorUserId",
        "ttsConfigurationFingerprint",
        "sourceStoryVersionId"
    ];

    private static ProviderMediaContext BuildProjectedContextWithSentinels()
    {
        var internalJson = new MediaContextBuilder().Build(new MediaContextBuildRequest(
            99,
            "The Paper Boat",
            "An folded a small paper boat.\n\nThe boat sailed down the stream.",
            "Courage",
            "An makes a boat",
            "The boat sails",
            "An smiles",
            """{"creatorUserId":"SENTINEL_CREATOR_USER_888","childProfileId":"SENTINEL_CHILD_PROFILE_999"}""",
            """{"audience":{"childProfileId":"SENTINEL_PACKAGE_AUDIENCE_555","consentRecordedBy":"SENTINEL_CONSENT_GUARDIAN_777"},"ttsConfigurationFingerprint":"SENTINEL_TTS_FINGERPRINT_666"}"""));

        return new ProviderMediaContextProjector().Project(internalJson);
    }

    [Fact]
    public async Task GeminiSemanticSceneSegmentationProvider_HttpRequest_NeverIncludesInternalMetadataSentinels()
    {
        string? capturedBody = null;
        var responseJson = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[]
                        {
                            new { text = """[{"sceneIndex":0,"blockIds":["P1"],"focus":"Paper boat"}]""" }
                        }
                    }
                }
            }
        });

        var handler = new CapturingHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        var provider = new GeminiSemanticSceneSegmentationProvider(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiSemanticSceneSegmentationProvider>.Instance);

        var projected = BuildProjectedContextWithSentinels();
        var blocks = new[] { new StoryTextBlock("P1", 0, 30, "An folded a small paper boat.") };
        var result = await provider.SegmentAsync(new SceneSegmentationRequest("An folded a small paper boat.", blocks, projected));

        Assert.Single(result);
        Assert.NotNull(capturedBody);
        Assert.Contains("The Paper Boat", capturedBody, StringComparison.Ordinal);
        foreach (var sentinel in SentinelValues)
            Assert.DoesNotContain(sentinel, capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GeminiIllustrationBeatPlanner_HttpRequest_NeverIncludesInternalMetadataSentinels()
    {
        string? capturedBody = null;
        const string sceneText = "An folded a small paper boat.";
        var responseJson = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[]
                        {
                            new { text = """[{"beatOrder":1,"anchorText":"An folded a small paper boat.","visualFocus":"An folding paper boat"}]""" }
                        }
                    }
                }
            }
        });

        var handler = new CapturingHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        var planner = new GeminiIllustrationBeatPlanner(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiIllustrationBeatPlanner>.Instance);

        var projected = BuildProjectedContextWithSentinels();
        var result = await planner.PlanAsync(new IllustrationBeatPlanRequest(sceneText, "A paper boat", projected));

        Assert.Single(result);
        Assert.NotNull(capturedBody);
        Assert.Contains("The Paper Boat", capturedBody, StringComparison.Ordinal);
        foreach (var sentinel in SentinelValues)
            Assert.DoesNotContain(sentinel, capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GeminiImageGenerationProvider_HttpRequest_NeverIncludesInternalMetadataSentinels()
    {
        string? capturedBody = null;
        var responseJson = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[]
                        {
                            new
                            {
                                inlineData = new
                                {
                                    mimeType = "image/png",
                                    data = Convert.ToBase64String(ValidPngBytes)
                                }
                            }
                        }
                    }
                }
            }
        });

        var handler = new CapturingHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        var provider = new GeminiImageGenerationProvider(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            Options.Create(new ImageGenerationOptions()),
            NullLogger<GeminiImageGenerationProvider>.Instance);

        var projected = BuildProjectedContextWithSentinels();
        var spec = new SceneSpecificationBuilder().Build(
            99, 10, 0, "An folded a small paper boat.", "A paper boat", projected);

        var media = await provider.GenerateAsync(spec);

        Assert.Equal("image/png", media.MimeType);
        Assert.NotNull(capturedBody);
        Assert.Contains("The Paper Boat", capturedBody, StringComparison.Ordinal);
        foreach (var sentinel in SentinelValues)
            Assert.DoesNotContain(sentinel, capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllThreeAdapters_InvalidProjectedDto_FailClosedBeforeHttpCall()
    {
        var httpCalls = 0;
        var handler = new CapturingHttpMessageHandler((_, _) =>
        {
            httpCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var invalidDto = new ProviderMediaContext(
            1,
            new ProviderStoryFacts("", null, null, ""),
            ProviderVisualDesign.CreateDefault());

        var segmenter = new GeminiSemanticSceneSegmentationProvider(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiSemanticSceneSegmentationProvider>.Instance);

        var planner = new GeminiIllustrationBeatPlanner(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiIllustrationBeatPlanner>.Instance);

        var imager = new GeminiImageGenerationProvider(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            Options.Create(new ImageGenerationOptions()),
            NullLogger<GeminiImageGenerationProvider>.Instance);

        await Assert.ThrowsAsync<MediaProviderContextException>(() =>
            segmenter.SegmentAsync(new SceneSegmentationRequest("Text", [], invalidDto)));
        await Assert.ThrowsAsync<MediaProviderContextException>(() =>
            planner.PlanAsync(new IllustrationBeatPlanRequest("Text", null, invalidDto)));
        await Assert.ThrowsAsync<MediaProviderContextException>(() =>
            imager.GenerateAsync(new SceneSpecification(1, 1, 0, "Text", null, invalidDto, [], [])));

        Assert.Equal(0, httpCalls);
    }

    private static readonly StoryPlatform.Application.Features.MediaGeneration.Interfaces.NarrationDirectorRequest DirectorRequest =
        new("Khu rừng tối om.", "Thỏ đi dạo. Khu rừng tối om.", IsFirstScene: false, IsLastScene: false);

    private static (GeminiNarrationDirector Director, Func<string?> Body) NarrationDirector(
        Func<CancellationToken, Task<HttpResponseMessage>> respond)
    {
        string? captured = null;
        var handler = new CapturingHttpMessageHandler(async (req, ct) =>
        {
            captured = await req.Content!.ReadAsStringAsync(ct);
            return await respond(ct);
        });
        var director = new GeminiNarrationDirector(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiNarrationDirector>.Instance);
        return (director, () => captured);
    }

    private static HttpResponseMessage GeminiText(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            candidates = new[] { new { content = new { parts = new[] { new { text } } } } }
        }), Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task GeminiNarrationDirector_ParsesFencedJsonPlan()
    {
        var (director, body) = NarrationDirector(_ => Task.FromResult(GeminiText(
            "```json\n{\"emotion\":\"hồi hộp\",\"pace\":\"chậm\",\"pauses\":null,\"emphasis\":[\"tối om\"],\"dialogueTone\":null,\"extra\":1}\n```")));

        var plan = await director.DirectAsync(DirectorRequest);

        Assert.NotNull(plan);
        Assert.Equal("hồi hộp", plan.Emotion);
        Assert.Equal("chậm", plan.Pace);
        Assert.Null(plan.Pauses);
        Assert.Equal(["tối om"], plan.Emphasis!);
        using var request = JsonDocument.Parse(Assert.IsType<string>(body()));
        var sent = request.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("SEGMENT:\nKhu rừng tối om.", sent.Replace("\r\n", "\n"));
        Assert.Contains("JSON", sent);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{\"emotion\":5}")]
    public async Task GeminiNarrationDirector_InvalidAnswerReturnsNull(string answer)
    {
        var (director, _) = NarrationDirector(_ => Task.FromResult(GeminiText(answer)));

        Assert.Null(await director.DirectAsync(DirectorRequest));
    }

    [Fact]
    public async Task GeminiNarrationDirector_HttpErrorReturnsNull()
    {
        var (director, _) = NarrationDirector(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        Assert.Null(await director.DirectAsync(DirectorRequest));
    }

    [Fact]
    public async Task GeminiNarrationDirector_HttpClientTimeoutReturnsNull()
    {
        var handler = new CapturingHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return GeminiText("{}");
        });
        var director = new GeminiNarrationDirector(
            new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(50) },
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiNarrationDirector>.Instance);

        Assert.Null(await director.DirectAsync(DirectorRequest));
    }

    [Fact]
    public async Task GeminiNarrationDirector_PrivacyRejectionReturnsNullWithoutSending()
    {
        var sent = false;
        var handler = new CapturingHttpMessageHandler((_, _) =>
        {
            sent = true;
            return Task.FromResult(GeminiText("{}"));
        });
        var guard = new Moq.Mock<StoryPlatform.Application.Features.MediaGeneration.Interfaces.IMediaOutboundPrivacyGuard>();
        guard.Setup(x => x.EnsureSafeForProvider(Moq.It.IsAny<string>(), Moq.It.IsAny<string?[]>()))
            .Throws(new MediaProviderPrivacyException(MediaProviderPrivacyReason.EmailDetected));
        var director = new GeminiNarrationDirector(
            new HttpClient(handler),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiNarrationDirector>.Instance,
            guard.Object);

        Assert.Null(await director.DirectAsync(DirectorRequest));
        Assert.False(sent);
    }

    [Fact]
    public async Task GeminiNarrationDirector_CallerCancellationPropagates()
    {
        var (director, _) = NarrationDirector(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return GeminiText("{}");
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => director.DirectAsync(DirectorRequest, cts.Token));
    }

    private static readonly StoryPlatform.Application.Features.MediaGeneration.Interfaces.StorytellingSceneBrief AuthorBrief =
        new(1, "Pin Vuông quyết định làm đồng hồ nhạc.", ["Pin Vuông nhìn quanh xưởng."], HasProactiveCue: true,
            SceneTextBeforeInvite: "Invite context marker.");

    private static (GeminiStorytellingResponseAuthor Author, Func<string?> Body) ResponseAuthor(
        Func<CancellationToken, Task<HttpResponseMessage>> respond,
        StoryPlatform.Application.Features.MediaGeneration.Interfaces.IMediaOutboundPrivacyGuard? guard = null,
        TimeSpan? timeout = null)
    {
        string? captured = null;
        var handler = new CapturingHttpMessageHandler(async (req, ct) =>
        {
            captured = await req.Content!.ReadAsStringAsync(ct);
            return await respond(ct);
        });
        var client = new HttpClient(handler);
        if (timeout is { } t) client.Timeout = t;
        var author = new GeminiStorytellingResponseAuthor(
            client,
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            Options.Create(new VertexOptions { UseVertex = false }),
            NullLogger<GeminiStorytellingResponseAuthor>.Instance,
            guard);
        return (author, () => captured);
    }

    [Fact]
    public async Task GeminiStorytellingAuthor_ParsesFencedJson()
    {
        var (author, body) = ResponseAuthor(_ => Task.FromResult(GeminiText(
            "```json\n{\"invite\":\"Em thích đồng hồ nhạc không?\",\"recap\":\"Pin Vuông muốn làm đồng hồ.\",\"explain\":null," +
            "\"questions\":[{\"phrasings\":[\"Pin Vuông định làm gì?\"],\"answer\":\"Pin Vuông định làm đồng hồ nhạc.\"}]," +
            "\"newCharacters\":[{\"name\":\"Pin Vuông\",\"aliases\":[\"Pin\"],\"intro\":\"Pin Vuông khéo tay.\"}]}\n```")));

        var result = await author.AuthorAsync(AuthorBrief);

        Assert.NotNull(result);
        Assert.Equal("Em thích đồng hồ nhạc không?", result.Invite);
        Assert.Null(result.Explain);
        var question = Assert.Single(result.Questions);
        Assert.Equal(["Pin Vuông định làm gì?"], question.Phrasings);
        var character = Assert.Single(result.NewCharacters);
        Assert.Equal(["Pin"], character.Aliases);
        using var request = JsonDocument.Parse(Assert.IsType<string>(body()));
        var sent = request.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!
            .Replace("\r\n", "\n");
        Assert.Contains("CURRENT SCENE:\nPin Vuông quyết định làm đồng hồ nhạc.", sent);
        Assert.Contains("PRIOR SCENES:\nPin Vuông nhìn quanh xưởng.", sent);
        Assert.Contains("INVITE CONTEXT:\nInvite context marker.", sent);
        Assert.Contains("JSON", sent);
    }

    [Fact]
    public async Task GeminiStorytellingAuthor_SkipsThoughtParts()
    {
        var (author, _) = ResponseAuthor(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                candidates = new[] { new { content = new { parts = new object[]
                {
                    new { text = "thinking about it", thought = true },
                    new { text = "{\"recap\":\"Tóm tắt.\",\"questions\":[],\"newCharacters\":[]}" }
                } } } }
            }), Encoding.UTF8, "application/json")
        }));

        Assert.Equal("Tóm tắt.", (await author.AuthorAsync(AuthorBrief))?.Recap);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{\"questions\":\"x\"}")]
    [InlineData("{\"recap\":5}")]
    public async Task GeminiStorytellingAuthor_InvalidAnswerReturnsNull(string answer)
    {
        var (author, _) = ResponseAuthor(_ => Task.FromResult(GeminiText(answer)));

        Assert.Null(await author.AuthorAsync(AuthorBrief));
    }

    [Fact]
    public async Task GeminiStorytellingAuthor_HttpErrorReturnsNull()
    {
        var (author, _) = ResponseAuthor(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        Assert.Null(await author.AuthorAsync(AuthorBrief));
    }

    [Fact]
    public async Task GeminiStorytellingAuthor_HttpClientTimeoutReturnsNull()
    {
        var (author, _) = ResponseAuthor(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return GeminiText("{}");
        }, timeout: TimeSpan.FromMilliseconds(50));

        Assert.Null(await author.AuthorAsync(AuthorBrief));
    }

    [Fact]
    public async Task GeminiStorytellingAuthor_PrivacyRejectionReturnsNullWithoutSending()
    {
        var guard = new Moq.Mock<StoryPlatform.Application.Features.MediaGeneration.Interfaces.IMediaOutboundPrivacyGuard>();
        guard.Setup(x => x.EnsureSafeForProvider(Moq.It.IsAny<string>(), Moq.It.IsAny<string?[]>()))
            .Throws(new MediaProviderPrivacyException(MediaProviderPrivacyReason.EmailDetected));
        var (author, body) = ResponseAuthor(_ => Task.FromResult(GeminiText("{}")), guard.Object);

        Assert.Null(await author.AuthorAsync(AuthorBrief));
        Assert.Null(body());
    }

    [Fact]
    public async Task GeminiStorytellingAuthor_CallerCancellationPropagates()
    {
        var (author, _) = ResponseAuthor(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return GeminiText("{}");
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => author.AuthorAsync(AuthorBrief, cts.Token));
    }

    private sealed class CapturingHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
