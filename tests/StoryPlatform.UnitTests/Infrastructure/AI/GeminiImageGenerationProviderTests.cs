using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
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

    [Theory]
    [InlineData(4, false, "2K")]
    [InlineData(9, false, "4K")]
    [InlineData(4, true, "1K")]
    [InlineData(9, true, "2K")]
    public async Task Sheet_prompt_lists_every_panel_and_asks_for_a_square_grid(int count, bool listening, string size)
    {
        string? body = null;
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });
        var panels = Enumerable.Range(0, count).Select(i => CreateTestSpec() with
        { MediaContext = new ProviderMediaContext(2, new ProviderStoryFacts("Truyen", null, null, "SENTINEL-FULL-STORY"),
            ProviderVisualDesign.CreateDefault() with { Setting = "SENTINEL-SETTING", Characters = "SENTINEL-CHARACTERS" }), BeatText = $"Doan {i}", BeatVisualFocus = $"Focus-{i} \"xin chao\"", IsListeningImage = listening }).ToArray();
        panels[1] = panels[1].ForCharacterPortrait("Portrait-1");
        panels[^1] = panels[0];
        panels[2] = panels[2].WithFeedback("Thieu\nchiec chuong");

        await CreateProvider(handler).GenerateAsync(panels[0] with { Panels = panels });

        using var doc = JsonDocument.Parse(body!);
        var prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        var side = (int)Math.Sqrt(count);
        Assert.Contains($"{side} columns and {side} rows", prompt);
        // A grid of story scenes looks like a comic page to the model, so the text rule comes before the scenes and again at the end.
        Assert.Contains("not a comic page", prompt);
        Assert.InRange(prompt.IndexOf("no visible text in any language", StringComparison.Ordinal), 0, prompt.IndexOf("- top-left picture", StringComparison.Ordinal));
        Assert.True(prompt.LastIndexOf("no visible text in any language", StringComparison.Ordinal) > prompt.IndexOf("- bottom-right picture", StringComparison.Ordinal));
        Assert.Contains("correct, natural anatomy", prompt);
        Assert.Contains("Avoid any unsafe content for children", prompt);
        // Numbered panels made the model write 1, 2, 3, 4 inside the pictures.
        Assert.DoesNotMatch(@"[Pp]anel \d", prompt);
        Assert.Contains("- top-left picture: Focus-0", prompt);
        Assert.Contains("- bottom-right picture: ", prompt);
        Assert.Contains("Thieu chiec chuong", prompt);
        // The whole story, with its dialogue, invites writing and mixed-up scenes; the key moments are enough.
        Assert.DoesNotContain("SENTINEL-FULL-STORY", prompt);
        Assert.Contains("SENTINEL-SETTING", prompt);
        Assert.Contains("without name boards", prompt);
        Assert.Contains("SENTINEL-CHARACTERS", prompt);
        Assert.Contains("Focus-0", prompt);
        Assert.Contains("ONLY this single character", prompt);
        Assert.Contains("Portrait-1", prompt);
        Assert.Contains("Same moment as the top-left picture", prompt);
        Assert.DoesNotContain("xin chao", prompt);
        Assert.Equal(size, doc.RootElement.GetProperty("generationConfig").GetProperty("imageConfig").GetProperty("imageSize").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Vertex_is_asked_for_jpeg_because_png_is_six_times_heavier(bool vertex)
    {
        string? body = null;
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });

        await CreateProvider(handler, vertexOptions: new VertexOptions { UseVertex = vertex, ProjectId = "test-proj", Location = "global" },
            geminiOptions: new GeminiOptions { ApiKey = "test" }).GenerateAsync(CreateTestSpec());

        using var doc = JsonDocument.Parse(body!);
        var image = doc.RootElement.GetProperty("generationConfig").GetProperty("imageConfig");
        // Only Vertex knows this option.
        Assert.Equal(vertex, image.TryGetProperty("imageOutputOptions", out var output));
        if (vertex) Assert.Equal("image/jpeg", output.GetProperty("mimeType").GetString());
    }

    [Fact]
    public async Task Sheet_pictures_with_the_same_key_moment_are_told_apart_by_their_own_text()
    {
        string? body = null;
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });
        var panels = Enumerable.Range(0, 4).Select(i => CreateTestSpec() with
        { SceneIndex = i, BeatText = $"Doan-{i} \"loi thoai\"", BeatVisualFocus = i < 2 ? "Cung mot y" : $"Y rieng {i}" }).ToArray();

        await CreateProvider(handler).GenerateAsync(panels[0] with { Panels = panels });

        using var doc = JsonDocument.Parse(body!);
        var prompt = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("Doan-0", prompt);
        Assert.Contains("Doan-1", prompt);
        Assert.DoesNotContain("Doan-2", prompt);
        Assert.DoesNotContain("loi thoai", prompt);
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
        Assert.Equal("1K", imageConfig.GetProperty("imageSize").GetString());
        Assert.False(imageConfig.TryGetProperty("safetySetting", out _));
        Assert.False(imageConfig.TryGetProperty("personGeneration", out _));
        Assert.Equal(["IMAGE"], generationConfig.GetProperty("responseModalities")
            .EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal("MINIMAL", generationConfig.GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());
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
        string? sentRequestType = null;
        var handler = new MockHttpMessageHandler((request, _) =>
        {
            sent = request.Headers.TryGetValues(GeminiImageGenerationProvider.PriorityHeader, out var values) ? string.Join(',', values) : null;
            sentRequestType = request.Headers.TryGetValues(GeminiImageGenerationProvider.RequestTypeHeader, out var typeValues) ? string.Join(',', typeValues) : null;
            var json = CreateGeminiImageResponseJson(ValidPngBytes).TrimEnd();
            json = json[..^1] + ", \"usageMetadata\": { \"trafficType\": \"ON_DEMAND_PRIORITY\" } }";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        });

        var media = await CreateProvider(handler, new ImageGenerationOptions { UsePriorityPayGo = enabled },
            new VertexOptions { UseVertex = useVertex, ProjectId = "test-proj", Location = location },
            new GeminiOptions { ApiKey = "test-key" }).GenerateAsync(CreateTestSpec());

        Assert.Equal(expected, sent);
        Assert.Equal(expected is null ? null : "shared", sentRequestType);
        Assert.Equal("ON_DEMAND_PRIORITY", media.GetMetadata("trafficType"));
    }

    [Theory]
    [InlineData("512", "option", "512")]
    [InlineData("512", "portrait", "512")]
    [InlineData("512", "option-retry", "512")]
    [InlineData("512", "scene", null)]
    [InlineData("", "option", null)]
    [InlineData("  ", "portrait", null)]
    public async Task GenerateAsync_SendsTheSmallSizeOnlyForInteractionPictures(string configured, string picture, string? expected)
    {
        string? body = null;
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });
        var scene = CreateTestSpec();
        var spec = picture switch
        {
            "option" => scene.ForListeningOption("A red kite"),
            "option-retry" => scene.ForListeningOption("A red kite").WithFeedback("fix"),
            "portrait" => scene.ForCharacterPortrait("A small white rabbit"),
            _ => scene
        };

        await CreateProvider(handler, new ImageGenerationOptions { IllustrationImageSize = "", ListeningImageSize = configured }).GenerateAsync(spec);

        using var json = JsonDocument.Parse(body!);
        var config = json.RootElement.GetProperty("generationConfig").GetProperty("imageConfig");
        Assert.Equal("16:9", config.GetProperty("aspectRatio").GetString());
        Assert.Equal(expected, config.TryGetProperty("imageSize", out var size) ? size.GetString() : null);
    }

    [Fact]
    public void Priority_pay_go_is_off_by_default()
    {
        var defaults = new ImageGenerationOptions();
        Assert.False(defaults.UsePriorityPayGo);
        Assert.Equal("Off", defaults.ResolvedPriorityMode());
        Assert.Equal("1K", defaults.IllustrationImageSize);
        Assert.Equal("512", defaults.ListeningImageSize);
        Assert.Equal("MINIMAL", defaults.ThinkingLevel);
        Assert.Equal(["IMAGE"], defaults.ResponseModalities);
    }

    [Fact]
    public async Task GenerateAsync_Sends1KForSceneAndHalfKForListeningByDefault()
    {
        var captured = new List<string>();
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            captured.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });
        var provider = CreateProvider(handler, new ImageGenerationOptions());
        var scene = CreateTestSpec();

        await provider.GenerateAsync(scene);
        await provider.GenerateAsync(scene.ForListeningOption("A red kite"));
        await provider.GenerateAsync(scene.ForCharacterPortrait("A small white rabbit"));

        string ReadSize(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("generationConfig").GetProperty("imageConfig").GetProperty("imageSize").GetString()!;
        }
        Assert.Equal(["1K", "512", "512"], captured.Select(ReadSize).ToArray());
    }

    [Fact]
    public async Task At_OverridesPriorityHeaderOnGlobalVertex()
    {
        var sentHeaders = new List<(string? RequestType, string? SharedType)>();
        var handler = new MockHttpMessageHandler((request, _) =>
        {
            var reqType = request.Headers.TryGetValues(GeminiImageGenerationProvider.RequestTypeHeader, out var rt) ? string.Join(',', rt) : null;
            var shared = request.Headers.TryGetValues(GeminiImageGenerationProvider.PriorityHeader, out var st) ? string.Join(',', st) : null;
            sentHeaders.Add((reqType, shared));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) });
        });
        var baseProvider = CreateProvider(handler, new ImageGenerationOptions { UsePriorityPayGo = false },
            new VertexOptions { UseVertex = true, ProjectId = "test-proj", Location = "global" });

        await baseProvider.At("global", usePriority: true).GenerateAsync(CreateTestSpec());
        await baseProvider.At("global", usePriority: false).GenerateAsync(CreateTestSpec());

        Assert.Equal([("shared", "priority"), ((string?)null, (string?)null)], sentHeaders);
    }

    private sealed class StubRegionalImageProvider(string name, int failCount = 0) : StoryPlatform.Application.Features.MediaGeneration.Interfaces.IImageGenerationProvider
    {
        private int _calls;
        public int Calls => _calls;
        public Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> GenerateAsync(
            SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            var n = Interlocked.Increment(ref _calls);
            if (n <= failCount)
                throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.FromSeconds(5));
            return Task.FromResult(new StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia(
                ValidPngBytes, "image/png", new Dictionary<string, string> { ["lane"] = name }));
        }
    }

    [Fact]
    public async Task RegionalImageProvider_PriorityFirst_UsesPriorityThenFailsOverToFallback()
    {
        var priority = new StubRegionalImageProvider("priority", failCount: 1);
        var us = new StubRegionalImageProvider("us");
        var eu = new StubRegionalImageProvider("eu");
        var pacer = new ImageRequestPacer(new MediaGenerationOptions().Images, 2);
        var regional = new RegionalImageProvider(
            [("us", us), ("eu", eu)],
            roundRobin: false,
            pacer: pacer,
            priorityLane: ("global:priority", priority),
            priorityFirst: true);

        var first = await regional.GenerateAsync(CreateTestSpec());
        var second = await regional.GenerateAsync(CreateTestSpec());

        Assert.Equal("us", first.GetMetadata("lane"));
        Assert.Equal("priority", second.GetMetadata("lane"));
        Assert.Equal(2, priority.Calls);
        Assert.Equal(1, us.Calls);
        Assert.Equal(0, eu.Calls);
    }

    [Fact]
    public async Task RegionalImageProvider_OnThrottle_TriesAllStandardThenEscalatesWithHourlyCap()
    {
        var priority = new StubRegionalImageProvider("priority");
        var global = new StubRegionalImageProvider("global", failCount: 10);
        var us = new StubRegionalImageProvider("us", failCount: 10);
        var eu = new StubRegionalImageProvider("eu", failCount: 10);
        var pacer = new ImageRequestPacer(new MediaGenerationOptions().Images, 3);
        var regional = new RegionalImageProvider(
            [("global", global), ("us", us), ("eu", eu)],
            roundRobin: false,
            pacer: pacer,
            priorityLane: ("global:priority", priority),
            priorityFirst: false,
            priorityMaxCallsPerHour: 1);

        var first = await regional.GenerateAsync(CreateTestSpec());
        Assert.Equal("priority", first.GetMetadata("lane"));
        Assert.Equal(1, global.Calls);
        Assert.Equal(1, us.Calls);
        Assert.Equal(1, eu.Calls);
        Assert.Equal(1, priority.Calls);

        // Second call hits the hourly cap (1) so Priority is skipped and 429 propagates.
        var ex = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => regional.GenerateAsync(CreateTestSpec()));
        Assert.Equal("GEMINI_IMAGE_HTTP_429", ex.ErrorCode);
        Assert.Equal(1, priority.Calls);
    }

    private sealed class ScriptedImageProvider(Func<int, Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia>> run)
        : StoryPlatform.Application.Features.MediaGeneration.Interfaces.IImageGenerationProvider
    {
        private int _calls;
        public int Calls => _calls;
        public Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> GenerateAsync(
            SceneSpecification specification, CancellationToken cancellationToken = default) =>
            run(Interlocked.Increment(ref _calls));
    }

    [Theory]
    [InlineData("Off", true, "Off")]
    [InlineData("off", true, "Off")]
    [InlineData("OnThrottle", false, "OnThrottle")]
    [InlineData("Always", false, "Always")]
    [InlineData("", true, "Always")]
    [InlineData("", false, "Off")]
    public void ResolvedPriorityMode_ExplicitOffOverridesLegacyUsePriorityPayGo(string mode, bool legacy, string expected)
    {
        var opts = new ImageGenerationOptions { PriorityMode = mode, UsePriorityPayGo = legacy };
        Assert.Equal(expected, opts.ResolvedPriorityMode());
    }

    [Fact]
    public async Task RegionalImageProvider_LocalCooldownDoesNotBurnPriorityHourlyCap()
    {
        var priority = new ScriptedImageProvider(call => call == 1
            ? Task.FromException<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia>(
                new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: TimeSpan.FromSeconds(5)))
            : Task.FromResult(new StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia(
                ValidPngBytes, "image/png", new Dictionary<string, string> { ["lane"] = "priority" })));
        var us = new StubRegionalImageProvider("us");
        var regional = new RegionalImageProvider(
            [("us", us)],
            roundRobin: false,
            priorityLane: ("global:priority", priority),
            priorityFirst: true,
            priorityMaxCallsPerHour: 1);

        var first = await regional.GenerateAsync(CreateTestSpec());
        var second = await regional.GenerateAsync(CreateTestSpec());

        Assert.Equal("us", first.GetMetadata("lane"));
        Assert.Equal("priority", second.GetMetadata("lane"));
        Assert.Equal(2, priority.Calls);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    [Fact]
    public async Task RegionalImageProvider_ConsecutiveOnDemandDowngrades_TemporarilyPreferStandardRegions()
    {
        var clock = new ManualClock();
        var priority = new ScriptedImageProvider(_ => Task.FromResult(
            new StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia(
                ValidPngBytes, "image/png", new Dictionary<string, string>
                {
                    ["lane"] = "priority",
                    ["trafficType"] = "ON_DEMAND"
                })));
        var us = new StubRegionalImageProvider("us");
        var regional = new RegionalImageProvider(
            [("us", us)],
            roundRobin: false,
            priorityLane: ("global:priority", priority),
            priorityFirst: true,
            clock: clock);

        Assert.Equal("priority", (await regional.GenerateAsync(CreateTestSpec())).GetMetadata("lane"));
        Assert.Equal("priority", (await regional.GenerateAsync(CreateTestSpec())).GetMetadata("lane"));
        // After 2 consecutive ON_DEMAND downgrades, requests prefer standard region for 30s.
        Assert.Equal("us", (await regional.GenerateAsync(CreateTestSpec())).GetMetadata("lane"));
        Assert.Equal(2, priority.Calls);
        Assert.Equal(1, us.Calls);

        // After cooldown expires, priority is tried again.
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal("priority", (await regional.GenerateAsync(CreateTestSpec())).GetMetadata("lane"));
        Assert.Equal(3, priority.Calls);
    }

    [Fact]
    public async Task DependencyInjection_PriorityAlwaysWithNoFallbacks_RetainsGlobalStandardFallback()
    {
        var sentHeaders = new List<string?>();
        var handler = new MockHttpMessageHandler((request, _) =>
        {
            var hasPriority = request.Headers.TryGetValues(GeminiImageGenerationProvider.PriorityHeader, out var values);
            sentHeaders.Add(hasPriority && values is not null ? string.Join(',', values) : null);
            if (hasPriority)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("{\"error\":{\"status\":\"RESOURCE_EXHAUSTED\"}}")
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes))
            });
        });

        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "true",
                ["AI:Vertex:ProjectId"] = "test-proj",
                ["AI:Vertex:Location"] = "global",
                ["AI:ImageGeneration:PriorityMode"] = "Always",
                ["AI:ImageGeneration:PriorityMaxCallsPerHour"] = "5",
                ["AI:ImageGeneration:FastModel"] = "",
                ["AI:ImageGeneration:TransportRetryCount"] = "0"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(config);
        StoryPlatform.Infrastructure.DependencyInjection.AddInfrastructure(services, config);
        services.AddSingleton(sp => new GeminiImageGenerationProvider(
            new HttpClient(handler),
            sp.GetRequiredService<IOptions<GeminiOptions>>(),
            sp.GetRequiredService<IOptions<VertexOptions>>(),
            sp.GetRequiredService<IOptions<ImageGenerationOptions>>(),
            NullLogger<GeminiImageGenerationProvider>.Instance));
        await using var sp = services.BuildServiceProvider();
        var provider = sp.GetRequiredService<StoryPlatform.Application.Features.MediaGeneration.Interfaces.IImageGenerationProvider>();

        var media = await provider.GenerateAsync(CreateTestSpec());

        Assert.NotNull(media);
        Assert.Equal(new string?[] { "priority", null }, sentHeaders);
    }

    [Theory]
    [InlineData("gemini-3.1-flash-lite-image")]
    [InlineData("")]
    public async Task Dependency_injection_tries_the_fast_model_first_for_a_single_picture(string fastModel)
    {
        var urls = new List<string>();
        string? firstBody = null;
        var handler = new MockHttpMessageHandler(async (request, ct) =>
        {
            urls.Add(request.RequestUri!.ToString());
            firstBody ??= await request.Content!.ReadAsStringAsync(ct);
            return urls.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CreateGeminiImageResponseJson(ValidPngBytes)) };
        });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Vertex:UseVertex"] = "true", ["AI:Vertex:ProjectId"] = "test", ["AI:Vertex:Location"] = "global",
            ["AI:ImageGeneration:FallbackLocations:0"] = "us", ["AI:ImageGeneration:FallbackLocations:1"] = "eu",
            ["AI:ImageGeneration:PriorityMode"] = "Off", ["AI:ImageGeneration:FastModel"] = fastModel,
            ["AI:ImageGeneration:SheetGatherMilliseconds"] = "50"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        StoryPlatform.Infrastructure.DependencyInjection.AddInfrastructure(services, config);
        services.AddSingleton(sp => new GeminiImageGenerationProvider(new HttpClient(handler),
            sp.GetRequiredService<IOptions<GeminiOptions>>(), sp.GetRequiredService<IOptions<VertexOptions>>(),
            sp.GetRequiredService<IOptions<ImageGenerationOptions>>(), NullLogger<GeminiImageGenerationProvider>.Instance));
        await using var sp = services.BuildServiceProvider();

        await sp.GetRequiredService<StoryPlatform.Application.Features.MediaGeneration.Interfaces.IImageGenerationProvider>()
            .GenerateAsync(CreateTestSpec() with { IsListeningImage = true });

        Assert.Equal(2, urls.Count);
        Assert.Contains("/gemini-3.1-flash-image:", urls[1]);
        Assert.Contains(fastModel.Length > 0 ? "/locations/global/publishers/google/models/gemini-3.1-flash-lite-image:" : "/gemini-3.1-flash-image:", urls[0]);
        // The fast model only draws 1K pictures.
        Assert.Contains(fastModel.Length > 0 ? "\"imageSize\":\"1K\"" : "\"imageSize\":\"512\"", firstBody);
    }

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

    private static (GeminiImageGenerationProvider Provider, List<string> Sent) Replying(params string[] replies)
    {
        var sent = new List<string>();
        return (CreateProvider(new MockHttpMessageHandler(async (request, ct) =>
        {
            sent.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(replies[Math.Min(sent.Count, replies.Length) - 1]) };
        })), sent);
    }

    [Fact]
    public async Task GenerateAsync_WhenThePictureLooksLikeAnExistingCharacter_AsksOnceForAnOriginalDesign()
    {
        var (provider, sent) = Replying("""{"candidates":[{"content":{"role":"model"},"finishReason":"IMAGE_PROHIBITED_CONTENT"}]}""",
            CreateGeminiImageResponseJson(ValidPngBytes));

        Assert.Equal(ValidPngBytes, (await provider.GenerateAsync(CreateTestSpec())).Content);
        Assert.Equal(2, sent.Count);
        Assert.DoesNotContain("Original character design", sent[0]);
        Assert.Contains("Original character design", sent[1]);

        // Lần sau, kể cả ở khu vực khác, đi thẳng tới mô tả thiết kế riêng.
        await provider.At("us").GenerateAsync(CreateTestSpec());
        Assert.Contains("Original character design", sent[2]);
        Assert.DoesNotContain("replaces the portrait framing", sent[2]);

        // Chân dung thì lùi khung hình ra bối cảnh truyện.
        (provider, sent) = Replying("""{"candidates":[{"content":{"role":"model"},"finishReason":"IMAGE_PROHIBITED_CONTENT"}]}""",
            CreateGeminiImageResponseJson(ValidPngBytes));
        await provider.GenerateAsync(CreateTestSpec().ForCharacterPortrait("Chú chó đốm"));
        Assert.Contains("replaces the portrait framing", sent[1]);
    }

    [Theory]
    [InlineData("""{"candidates":[{"content":{"role":"model"},"finishReason":"IMAGE_PROHIBITED_CONTENT"}]}""", "GEMINI_IMAGE_LIKENESS_REFUSED", 4)]
    [InlineData("""{"candidates":[{"finishReason":"IMAGE_SAFETY"}]}""", "GEMINI_IMAGE_REFUSED", 3)]
    [InlineData("""{"promptFeedback":{"blockReason":"SAFETY"}}""", "GEMINI_IMAGE_REFUSED", 3)]
    [InlineData("""{"candidates":[{"content":{"role":"model"},"finishReason":"NO_IMAGE"}]}""", "GEMINI_IMAGE_NO_INLINE_DATA", 6)]
    public async Task GenerateAsync_WhenGoogleRefuses_KeepsTheReason_AndDoesNotOpenTheCircuit(string reply, string code, int calls)
    {
        var (provider, sent) = Replying(reply);
        var gated = new GatedImageProvider(provider, new MediaBranchProviderGate(
            new MediaBranchOptions { CircuitBreaker = new() { FailureThreshold = 2 }, RateLimit = new() { RequestsPerMinute = 6000, BurstSize = 10 } }));

        for (var picture = 0; picture < 3; picture++)
            Assert.Equal(code, (await Assert.ThrowsAsync<PermanentMediaGenerationException>(() => gated.GenerateAsync(CreateTestSpec()))).ErrorCode);
        Assert.Equal(calls, sent.Count); // Ba tranh; mô tả đã bị từ chối thì không gửi lại y nguyên.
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
