using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class GeminiImageGenerationProviderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prompt_requires_text_free_artwork_for_scene_and_regenerated_beat(bool beat)
    {
        string? prompt = null;
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });
        var spec = CreateTestSpec() with { PromptFeedback = "Add the story paragraph as a caption." };
        if (beat) spec = spec with { BeatText = "Bé thỏ đọc sách.", BeatVisualFocus = "A rabbit holding a book." };
        await CreateProvider(handler).GenerateAsync(spec);
        Assert.Contains("no visible text in any language", prompt);
        Assert.Contains("never text to print inside the image", prompt);
        Assert.Contains("Keep books, signs and clothing blank", prompt);
        Assert.True(prompt!.LastIndexOf("TEXT-FREE ILLUSTRATION", StringComparison.Ordinal) >
            prompt.IndexOf("Add the story paragraph", StringComparison.Ordinal));
    }
    private static readonly byte[] ValidPngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x00];

    private static SceneSpecification CreateTestSpec() => new(
        StoryVersionId: 1,
        StorySceneId: 10,
        SceneIndex: 0,
        SceneText: "Bé thỏ trắng dạo chơi trong khu rừng xanh.",
        VisualDescription: "Chú thỏ trắng dễ thương đang nhảy nhót dưới ánh nắng xuyên qua tán cây.",
        MediaContext: new ProviderMediaContext(
            2,
            new ProviderStoryFacts("Bé thỏ trắng", null, null, "Bé thỏ trắng dạo chơi trong khu rừng xanh."),
            ProviderVisualDesign.CreateDefault()),
        MustShow: ["Chú thỏ trắng", "Khu rừng"],
        MustNotContradict: ["Trời không có tuyết"],
        PromptFeedback: null);

    private static string CreateGeminiImageResponseJson(byte[] imageBytes, string mimeType = "image/png")
    {
        var base64 = Convert.ToBase64String(imageBytes);
        return $$"""
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "inlineData": {
                      "mimeType": "{{mimeType}}",
                      "data": "{{base64}}"
                    }
                  }
                ]
              }
            }
          ]
        }
        """;
    }

    private static GeminiImageGenerationProvider CreateProvider(
        HttpMessageHandler handler,
        ImageGenerationOptions? imageOptions = null,
        VertexOptions? vertexOptions = null,
        GeminiOptions? geminiOptions = null,
        bool useResiliencePipeline = false)
    {
        var resolvedImageOptions = imageOptions ?? new ImageGenerationOptions();
        HttpClient client;
        if (useResiliencePipeline)
        {
            var services = new ServiceCollection();
            var builder = services.AddHttpClient("media-provider-test")
                .ConfigurePrimaryHttpMessageHandler(() => handler);
            builder.AddMediaResiliencePipeline(
                new MediaGenerationOptions(),
                resolvedImageOptions.TransportRetryCount,
                resolvedImageOptions.TransportRetryBaseDelayMs);
            client = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>()
                .CreateClient("media-provider-test");
        }
        else
        {
            client = new HttpClient(handler);
        }
        var imgOpts = Options.Create(resolvedImageOptions);
        var vtxOpts = Options.Create(vertexOptions ?? new VertexOptions { UseVertex = true, ProjectId = "test-proj", Location = "global" });
        var gemOpts = Options.Create(geminiOptions ?? new GeminiOptions());
        return new GeminiImageGenerationProvider(client, gemOpts, vtxOpts, imgOpts, NullLogger<GeminiImageGenerationProvider>.Instance);
    }

    [Fact]
    public async Task GenerateAsync_ValidSpecification_ReturnsGeneratedMediaWithCorrectMime()
    {
        var json = CreateGeminiImageResponseJson(ValidPngBytes, "image/png");
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var provider = CreateProvider(handler);
        var result = await provider.GenerateAsync(CreateTestSpec());

        Assert.NotNull(result);
        Assert.Equal("image/png", result.MimeType);
        Assert.Equal(ValidPngBytes, result.Content);
        Assert.Equal("gemini-3.1-flash-image", result.GetMetadata("model"));
        Assert.Equal("16:9", result.GetMetadata("aspectRatio"));
        Assert.Equal("VertexAI", result.GetMetadata("provider"));
    }

    [Fact]
    public async Task GenerateAsync_AsksForEachCharacterAndObjectExactlyOnce_AtTheStartAndTheEnd()
    {
        string? capturedBody = null;
        var json = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });

        await CreateProvider(handler, new ImageGenerationOptions()).GenerateAsync(CreateTestSpec());

        using var doc = JsonDocument.Parse(capturedBody!);
        var prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Equal(2, prompt.Split(GeminiImageGenerationProvider.SingleSubjectPolicy).Length - 1);
        Assert.True(prompt.LastIndexOf(GeminiImageGenerationProvider.SingleSubjectPolicy) > prompt.IndexOf("Mandatory final image constraint"));
    }

    [Fact]
    public async Task GenerateAsync_AsksForCorrectAnatomy_AtTheStartAndTheEnd()
    {
        string? capturedBody = null;
        var json = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });

        await CreateProvider(handler, new ImageGenerationOptions()).GenerateAsync(CreateTestSpec());

        using var doc = JsonDocument.Parse(capturedBody!);
        var prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("one left hand and one right hand", GeminiImageGenerationProvider.AnatomyPolicy);
        Assert.Equal(2, prompt.Split(GeminiImageGenerationProvider.AnatomyPolicy).Length - 1);
        Assert.True(prompt.LastIndexOf(GeminiImageGenerationProvider.AnatomyPolicy) > prompt.IndexOf("Mandatory final image constraint"));
    }

    [Fact]
    public async Task GenerateAsync_Beat_DrawsOneFrozenMomentAndKeepsTheFullSceneAsBackgroundOnly()
    {
        string? capturedBody = null;
        var json = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });
        var scene = new SceneSpecification(1, 2, 0, "The umbrella opens and flies. Later the fox hugs the closed umbrella.", "visual", CreateTestSpec().MediaContext, [], []);

        await CreateProvider(handler, new ImageGenerationOptions()).GenerateAsync(scene.ForBeat("The umbrella opens and flies.", "The fox floats down under the open umbrella"));

        using var doc = JsonDocument.Parse(capturedBody!);
        var prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("ONE frozen moment", GeminiImageGenerationProvider.SingleSubjectPolicy);
        Assert.Contains("either open or closed, never both", GeminiImageGenerationProvider.SingleSubjectPolicy);
        Assert.Contains(GeminiImageGenerationProvider.BeatSceneContextLabel, prompt);
        Assert.True(prompt.IndexOf(GeminiImageGenerationProvider.BeatSceneContextLabel) < prompt.IndexOf("Later the fox hugs the closed umbrella."));
    }

    [Theory]
    [InlineData("Minh reo lên: “Đi thôi!” rồi chạy ra sân.", "Minh reo lên:  rồi chạy ra sân.")]
    [InlineData("Lan nói \"Chào bạn\" với chú mèo.", "Lan nói  với chú mèo.")]
    [InlineData("“Chào bạn!”", "“Chào bạn!”")]
    [InlineData("Mưa rơi trên mái nhà.", "Mưa rơi trên mái nhà.")]
    public void WithoutQuotedWords_RemovesDialogueButNeverLeavesAnEmptyScene(string text, string expected) =>
        Assert.Equal(expected, IllustrationTextPolicy.WithoutQuotedWords(text));

    [Fact]
    public async Task GenerateAsync_DoesNotSendQuotedDialogueToTheImageModel()
    {
        string? capturedBody = null;
        var json = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });
        var spec = new SceneSpecification(1, 2, 0, "The fox runs. “SCENE_QUOTE” The rain stops.", null, CreateTestSpec().MediaContext, [], [])
            .ForBeat("The fox runs. “BEAT_QUOTE”", "a running fox");

        await CreateProvider(handler, new ImageGenerationOptions()).GenerateAsync(spec);

        Assert.DoesNotContain("SCENE_QUOTE", capturedBody);
        Assert.DoesNotContain("BEAT_QUOTE", capturedBody);
        Assert.Contains("The rain stops.", capturedBody);
        Assert.Contains("a running fox", capturedBody);
    }

    [Fact]
    public async Task GenerateAsync_CharacterPortrait_DrawsOnlyThatCharacterAndLeavesOutTheSceneText()
    {
        string? capturedBody = null;
        var json = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });
        var scene = new SceneSpecification(1, 2, 0, "SCENE_TEXT_WITH_BOTH_CHARACTERS", "SCENE_VISUAL_WITH_BOTH", CreateTestSpec().MediaContext, [], []);

        await CreateProvider(handler, new ImageGenerationOptions()).GenerateAsync(scene.ForCharacterPortrait("A small white rabbit named May"));

        using var doc = JsonDocument.Parse(capturedBody!);
        var prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("Character portrait", prompt);
        Assert.Contains("A small white rabbit named May", prompt);
        Assert.DoesNotContain("SCENE_TEXT_WITH_BOTH_CHARACTERS", prompt);
        Assert.DoesNotContain("SCENE_VISUAL_WITH_BOTH", prompt);
        Assert.Contains(GeminiImageGenerationProvider.SingleSubjectPolicy, prompt);
    }

    [Fact]
    public void ForCharacterPortrait_SurvivesWithFeedbackSoRegenerationStaysAPortrait()
    {
        var scene = new SceneSpecification(1, 2, 0, "scene", "visual", CreateTestSpec().MediaContext, [], []);

        var spec = scene.ForCharacterPortrait("Gau Bong").WithFeedback("fix");

        Assert.True(spec.IsCharacterPortrait);
        Assert.Equal("fix", spec.PromptFeedback);
        Assert.False(scene.ForListeningOption("Gau Bong").IsCharacterPortrait);
    }

    [Fact]
    public async Task GenerateAsync_SerializesGeminiImageAndSafetyConfig()
    {
        string? capturedBody = null;
        var json = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var provider = CreateProvider(handler, new ImageGenerationOptions { AspectRatio = "16:9" });
        await provider.GenerateAsync(CreateTestSpec());

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody);
        var generationConfig = doc.RootElement.GetProperty("generationConfig");
        var imageConfig = generationConfig.GetProperty("imageConfig");
        Assert.Equal("16:9", imageConfig.GetProperty("aspectRatio").GetString());
        Assert.False(imageConfig.TryGetProperty("safetySetting", out _));
        Assert.False(imageConfig.TryGetProperty("personGeneration", out _));
        Assert.Equal(["TEXT", "IMAGE"], generationConfig.GetProperty("responseModalities")
            .EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal(1, generationConfig.GetProperty("candidateCount").GetInt32());
        var safetySettings = doc.RootElement.GetProperty("safetySettings");
        Assert.Equal(4, safetySettings.GetArrayLength());
        Assert.All(safetySettings.EnumerateArray(), setting =>
            Assert.Equal("BLOCK_MEDIUM_AND_ABOVE", setting.GetProperty("threshold").GetString()));
        Assert.Contains("People policy: allow_adult", capturedBody);
    }

    [Theory]
    [InlineData(true, true, "global", "priority")]
    [InlineData(true, true, "us", null)]
    [InlineData(false, true, "global", null)]
    [InlineData(true, false, "global", null)]
    public async Task GenerateAsync_AsksForPriorityOnlyWhenEnabledOnGlobalVertex(bool enabled, bool useVertex, string location, string? expected)
    {
        string? sent = null;
        var handler = new MockHttpMessageHandler((request, _) =>
        {
            sent = request.Headers.TryGetValues(GeminiImageGenerationProvider.PriorityHeader, out var values) ? string.Join(',', values) : null;
            var json = CreateGeminiImageResponseJson(ValidPngBytes).TrimEnd();
            json = json[..^1] + ", \"usageMetadata\": { \"trafficType\": \"ON_DEMAND_PRIORITY\" } }";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        });

        var media = await CreateProvider(handler, new ImageGenerationOptions { UsePriorityPayGo = enabled },
            new VertexOptions { UseVertex = useVertex, ProjectId = "test-proj", Location = location },
            new GeminiOptions { ApiKey = "test-key" }).GenerateAsync(CreateTestSpec());

        Assert.Equal(expected, sent);
        Assert.Equal("ON_DEMAND_PRIORITY", media.GetMetadata("trafficType"));
    }

    [Fact]
    public void Priority_pay_go_is_off_by_default() => Assert.False(new ImageGenerationOptions().UsePriorityPayGo);

    [Fact]
    public async Task GenerateAsync_CandidateWithInlineData_ExtractsBase64Successfully()
    {
        var expectedBytes = ValidPngBytes;
        var json = CreateGeminiImageResponseJson(expectedBytes);
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var provider = CreateProvider(handler);
        var result = await provider.GenerateAsync(CreateTestSpec());

        Assert.Equal(expectedBytes, result.Content);
    }

    [Fact]
    public async Task GenerateAsync_NoCandidateOrEmptyData_ThrowsPermanentException()
    {
        const string emptyCandidatesJson = @"{ ""candidates"": [] }";
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(emptyCandidatesJson, Encoding.UTF8, "application/json")
            }));

        var provider = CreateProvider(handler);
        var ex = await Assert.ThrowsAsync<PermanentMediaGenerationException>(() =>
            provider.GenerateAsync(CreateTestSpec()));

        Assert.Contains("GEMINI_IMAGE_NO_CANDIDATES", ex.Message);
    }

    [Fact]
    public async Task GenerateAsync_Http400_ThrowsPermanentWithoutRetry()
    {
        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"error\":\"Invalid prompt\"}")
            });
        });

        var provider = CreateProvider(handler);
        var ex = await Assert.ThrowsAsync<PermanentMediaGenerationException>(() =>
            provider.GenerateAsync(CreateTestSpec()));

        Assert.Equal(1, callCount); // Must fail fast without blind retries
        Assert.Contains("GEMINI_IMAGE_HTTP_400", ex.Message);
    }

    [Fact]
    public async Task GenerateAsync_Http429Or503_TriggersExponentialBackoffRetry()
    {
        var callCount = 0;
        var successJson = CreateGeminiImageResponseJson(ValidPngBytes);
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            if (callCount < 3)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("{\"error\":\"Model overloaded\"}")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(successJson, Encoding.UTF8, "application/json")
            });
        });

        var provider = CreateProvider(handler, new ImageGenerationOptions
        {
            TransportRetryCount = 3,
            TransportRetryBaseDelayMs = 10 // Short delay for fast test
        }, useResiliencePipeline: true);

        var result = await provider.GenerateAsync(CreateTestSpec());

        Assert.NotNull(result);
        Assert.Equal(3, callCount); // Retried twice, succeeded on 3rd attempt
    }

    [Fact]
    public async Task GenerateAsync_ExhaustedHttp429_ReturnsTypedTransientFailure()
    {
        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("{\"error\":\"Resource exhausted\"}")
            });
        });
        var provider = CreateProvider(handler, new ImageGenerationOptions
        {
            TransportRetryCount = 2,
            TransportRetryBaseDelayMs = 1
        }, useResiliencePipeline: true);

        var exception = await Assert.ThrowsAsync<TransientMediaGenerationException>(() =>
            provider.GenerateAsync(CreateTestSpec()));

        Assert.Equal(3, callCount);
        Assert.Equal("GEMINI_IMAGE_HTTP_429", exception.ErrorCode);
        var transportError = Assert.IsType<HttpRequestException>(exception.InnerException);
        Assert.Equal(HttpStatusCode.TooManyRequests, transportError.StatusCode);
    }

    [Fact]
    public async Task GenerateAsync_CorruptedBytes_FailsMagicByteValidation()
    {
        var corruptedBytes = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B };
        var json = CreateGeminiImageResponseJson(corruptedBytes);
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var provider = CreateProvider(handler);
        var ex = await Assert.ThrowsAsync<PermanentMediaGenerationException>(() =>
            provider.GenerateAsync(CreateTestSpec()));

        Assert.Contains("GEMINI_IMAGE_VALIDATION_FAILED", ex.Message);
    }

    [Fact]
    public async Task GenerateAsync_CallerCancellationToken_PropagatesImmediatelyWithoutRetry()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Pre-canceled token

        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var provider = CreateProvider(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GenerateAsync(CreateTestSpec(), cts.Token));

        Assert.Equal(1, callCount); // Must propagate immediately after 1 attempt without retries
    }

    [Fact]
    public async Task GenerateAsync_CancellationDuringBackoff_StopsBeforeNextAttempt()
    {
        var firstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            firstAttempt.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        var provider = CreateProvider(handler, new ImageGenerationOptions
        {
            TransportRetryCount = 3,
            TransportRetryBaseDelayMs = 5_000
        }, useResiliencePipeline: true);

        var operation = provider.GenerateAsync(CreateTestSpec(), cts.Token);
        await firstAttempt.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.Equal(1, callCount);
    }

    private sealed class MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsyncFunc)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            sendAsyncFunc(request, cancellationToken);
    }
}
