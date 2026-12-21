using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class GeminiMediaEvaluatorTests
{
    [Theory]
    [InlineData("true", "ILLUSTRATION_CONTAINS_TEXT")]
    [InlineData("null", "ILLUSTRATION_TEXT_CHECK_MISSING")]
    [InlineData("\"false\"", "ILLUSTRATION_TEXT_CHECK_MISSING")]
    public async Task Text_is_rejected_even_when_visual_alignment_score_is_high(string flag, string reason)
    {
        var handler = new MockHandler((_, _) => Task.FromResult(JsonResponse(
            "{\"alignmentScore\":1.0,\"containsVisibleText\":" + flag + ",\"reason\":\"Perfect match\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(new HttpClient(handler), Options.Create(new GeminiOptions()),
            Options.Create(Vertex()), Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);
        var result = await evaluator.EvaluateAsync(Specification, Illustration);
        Assert.False(result.Passed);
        Assert.Equal(reason, result.Reason);
    }

    [Fact]
    public async Task Anatomy_or_duplicate_defect_is_rejected_even_when_alignment_score_is_high()
    {
        string? requestBody = null;
        var handler = new MockHandler(async (request, ct) =>
        {
            requestBody = await request.Content!.ReadAsStringAsync(ct);
            return JsonResponse("{\"alignmentScore\":0.95,\"containsVisibleText\":false,\"hasVisualDefect\":true,\"reason\":\"Fox has two left hands\"}");
        });
        var evaluator = new GeminiMediaAlignmentEvaluator(new HttpClient(handler), Options.Create(new GeminiOptions()),
            Options.Create(Vertex()), Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.False(result.Passed);
        Assert.Equal("ILLUSTRATION_VISUAL_DEFECT", result.Reason);
        using var body = JsonDocument.Parse(requestBody!);
        var prompt = body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
        Assert.Contains("hasVisualDefect", prompt);
        Assert.Contains("two left hands", prompt);
    }

    [Fact]
    public async Task Missing_text_inspection_cannot_pass_on_score_alone()
    {
        var handler = new MockHandler((_, _) => Task.FromResult(JsonResponse("{\"alignmentScore\":1.0,\"reason\":\"Matches\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(new HttpClient(handler), Options.Create(new GeminiOptions()),
            Options.Create(Vertex()), Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);
        var result = await evaluator.EvaluateAsync(Specification, Illustration);
        Assert.False(result.Passed);
        Assert.Equal("ILLUSTRATION_TEXT_CHECK_MISSING", result.Reason);
    }
    private static readonly SceneSpecification Specification = new(
        1, 1, 0, "Lan giúp một chú chim nhỏ.", "Lan đứng cạnh chú chim trong khu vườn.",
        new ProviderMediaContext(
            2,
            new ProviderStoryFacts("Lan và chú chim", null, null, "Lan giúp một chú chim nhỏ."),
            ProviderVisualDesign.CreateDefault()),
        ["Lan", "chú chim"], ["bạo lực"], null);
    private static readonly GeneratedMedia Illustration = new(
        [0x89, 0x50, 0x4E, 0x47], "image/png");

    [Fact]
    public async Task AlignmentEvaluator_sends_image_and_parses_vertex_text_envelope()
    {
        string? requestBody = null;
        var handler = new MockHandler(async (request, cancellationToken) =>
        {
            requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return JsonResponse("{\"containsVisibleText\":false,\"alignmentScore\":0.92,\"reason\":\"Matches the scene\"}");
        });
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
        using var body = JsonDocument.Parse(requestBody!);
        var parts = body.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Contains("Inspect the actual image for visible writing", parts[0].GetProperty("text").GetString());
        Assert.Equal("image/png", parts[1].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal(Convert.ToBase64String(Illustration.Content),
            parts[1].GetProperty("inlineData").GetProperty("data").GetString());
    }

    [Fact]
    public async Task SafetyEvaluator_parses_fenced_json_from_vertex_text_envelope()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("```json\n{\"isSafe\":true,\"concerns\":[]}\n```")));
        var evaluator = new GeminiMediaSafetyEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaSafetyEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
    }

    [Fact]
    public async Task AlignmentEvaluator_parses_string_number_score()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("{\"containsVisibleText\":false,\"alignmentScore\":\"0.85\",\"reason\":\"Matches the scene nicely\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
        Assert.Equal("Matches the scene nicely", result.Reason);
    }

    [Fact]
    public async Task AlignmentEvaluator_parses_snake_case_alignment_score()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("{\"containsVisibleText\":false,\"alignment_score\":0.78,\"explanation\":\"Good portrayal\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
        Assert.Equal("Good portrayal", result.Reason);
    }

    [Fact]
    public async Task AlignmentEvaluator_parses_string_pass_as_successful()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("{\"containsVisibleText\":false,\"score\":\"Pass\",\"alignmentReason\":\"Characters look accurate\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
        Assert.Equal("Characters look accurate", result.Reason);
    }

    [Fact]
    public async Task AlignmentEvaluator_passes_score_at_70_percent_threshold()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("{\"containsVisibleText\":false,\"alignmentScore\":0.70,\"reason\":\"Acceptable alignment\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
    }

    [Fact]
    public async Task AlignmentEvaluator_fails_score_below_70_percent()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("{\"containsVisibleText\":false,\"alignmentScore\":0.55,\"reason\":\"Characters mismatch\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.False(result.Passed);
        Assert.Equal("Characters mismatch", result.Reason);
    }

    [Fact]
    public async Task AlignmentEvaluator_missing_score_with_positive_reasoning_falls_back_to_pass()
    {
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse("{\"containsVisibleText\":false,\"reason\":\"The illustration matches key elements from the story scene.\"}")));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
    }

    [Fact]
    public async Task AlignmentEvaluator_parses_fenced_json_with_additional_commentary()
    {
        var markdownText = "Here is my evaluation:\n```json\n{\n  \"containsVisibleText\": false,\n  \"alignmentScore\": 0.95,\n  \"reason\": \"Perfect match\"\n}\n```\nHope this helps!";
        var handler = new MockHandler((request, cancellationToken) =>
            Task.FromResult(JsonResponse(markdownText)));
        var evaluator = new GeminiMediaAlignmentEvaluator(
            new HttpClient(handler), Options.Create(new GeminiOptions()), Options.Create(Vertex()),
            Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance);

        var result = await evaluator.EvaluateAsync(Specification, Illustration);

        Assert.True(result.Passed);
        Assert.Equal("Perfect match", result.Reason);
    }

    [Fact]
    public async Task NonSafetyCoreGeminiClients_SendLowThinking_WhileSafetyEvaluatorKeepsDefault()
    {
        string? captured = null;
        HttpClient CaptureClient(string reply) => new(new MockHandler(async (req, ct) =>
        {
            captured = await req.Content!.ReadAsStringAsync(ct);
            return JsonResponse(reply);
        }));

        await new GeminiMediaAlignmentEvaluator(
                CaptureClient("{\"containsVisibleText\":false,\"alignmentScore\":0.9,\"reason\":\"ok\"}"),
                Options.Create(new GeminiOptions()), Options.Create(Vertex()),
                Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaAlignmentEvaluator>.Instance)
            .EvaluateAsync(Specification, Illustration);
        using (var doc = JsonDocument.Parse(captured!))
            Assert.Equal("LOW", doc.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());

        await new GeminiPictureObjectLocator(
                CaptureClient("{\"found\":true,\"confidence\":0.9,\"box_2d\":[10,20,100,200]}"),
                Options.Create(new GeminiOptions()), Options.Create(Vertex()),
                Options.Create(new MediaEvaluationOptions()),
                new StoryPlatform.Application.Features.MediaGeneration.Services.DeterministicMediaOutboundPrivacyGuard(),
                NullLogger<GeminiPictureObjectLocator>.Instance)
            .LocateAsync(Illustration, "con thỏ");
        using (var doc = JsonDocument.Parse(captured!))
            Assert.Equal("LOW", doc.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());

        await new GeminiNarrationDirector(
                CaptureClient("{\"emotion\":\"ấm áp\",\"pace\":\"vừa\",\"pauses\":null,\"emphasis\":[],\"dialogueTone\":null}"),
                Options.Create(new GeminiOptions()), Options.Create(Vertex()),
                NullLogger<GeminiNarrationDirector>.Instance)
            .DirectAsync(new("Xin chào bạn nhỏ.", "Xin chào bạn nhỏ.", true, false));
        using (var doc = JsonDocument.Parse(captured!))
            Assert.Equal("LOW", doc.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());

        await new GeminiStorytellingResponseAuthor(
                CaptureClient("{\"invite\":\"Con đoán xem?\",\"recap\":\"Thỏ đi chơi.\",\"explain\":\"Thỏ vui.\",\"questions\":[],\"newCharacters\":[]}"),
                Options.Create(new GeminiOptions()), Options.Create(Vertex()),
                NullLogger<GeminiStorytellingResponseAuthor>.Instance)
            .AuthorAsync(new(0, "Thỏ đi chơi.", [], true));
        using (var doc = JsonDocument.Parse(captured!))
            Assert.Equal("LOW", doc.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());

        await new GeminiMediaSafetyEvaluator(
                CaptureClient("{\"isSafe\":true,\"reason\":\"safe\"}"),
                Options.Create(new GeminiOptions()), Options.Create(Vertex()),
                Options.Create(new MediaEvaluationOptions()), NullLogger<GeminiMediaSafetyEvaluator>.Instance)
            .EvaluateAsync(Specification, Illustration);
        using (var doc = JsonDocument.Parse(captured!))
            Assert.False(doc.RootElement.TryGetProperty("generationConfig", out _));
    }

    private static Task<LocatedObject?> Locate(Func<HttpResponseMessage> answer, VertexOptions? vertex = null) =>
        new GeminiPictureObjectLocator(new HttpClient(new MockHandler((_, _) => Task.FromResult(answer()))),
            Options.Create(new GeminiOptions()), Options.Create(vertex ?? Vertex()), Options.Create(new MediaEvaluationOptions()),
            new StoryPlatform.Application.Features.MediaGeneration.Services.DeterministicMediaOutboundPrivacyGuard(),
            NullLogger<GeminiPictureObjectLocator>.Instance).LocateAsync(Illustration, "con thỏ");

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ObjectLocator_HttpError_IsUnavailable_NotNotFound(HttpStatusCode status) =>
        await Assert.ThrowsAsync<PictureLocatorUnavailableException>(() => Locate(() => new HttpResponseMessage(status)));

    [Fact]
    public async Task ObjectLocator_TimeoutNetworkOrMissingKey_IsUnavailable()
    {
        await Assert.ThrowsAsync<PictureLocatorUnavailableException>(() => Locate(() => throw new TaskCanceledException()));
        await Assert.ThrowsAsync<PictureLocatorUnavailableException>(() => Locate(() => throw new HttpRequestException()));
        await Assert.ThrowsAsync<PictureLocatorUnavailableException>(() => Locate(() => JsonResponse("{}"), new VertexOptions { UseVertex = false }));
    }

    [Theory]
    [InlineData("{\"found\":false,\"confidence\":0.9,\"box_2d\":[]}")]
    [InlineData("không phải JSON")]
    public async Task ObjectLocator_AnsweredWithoutAUsableBox_IsNotFound(string text) =>
        Assert.Null(await Locate(() => JsonResponse(text)));

    private static HttpResponseMessage JsonResponse(string modelText)
    {
        var envelope = JsonSerializer.Serialize(new
        {
            candidates = new[] { new { content = new { parts = new[] { new { text = modelText } } } } }
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        };
    }

    private static VertexOptions Vertex() => new()
    {
        UseVertex = true,
        ProjectId = "test-project",
        Location = "global"
    };

    private sealed class MockHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => callback(request, cancellationToken);
    }
}
