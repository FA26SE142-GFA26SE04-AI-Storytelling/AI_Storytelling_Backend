using System.Net;
using System.Text;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoryPlatform.AI.Api.Middleware;
using StoryPlatform.AI.Domain.Generation;
using StoryPlatform.AI.Infrastructure.LLM.VertexAI;
using Xunit;

namespace StoryPlatform.AI.UnitTests;

public sealed class VertexAIGeminiFailureTests
{
    [Theory]
    [InlineData("story_content", "LOW")]
    [InlineData("refined_story_content", "LOW")]
    [InlineData("content_safety", "LOW")]
    [InlineData("story_outline", null)]
    [InlineData("outline_section_draft", null)]
    [InlineData("learning_quiz", "LOW")]
    [InlineData("learning_vocabulary", "LOW")]
    [InlineData("listening_logicpuzzle", "LOW")]
    [InlineData("listening_consequencechain", "LOW")]
    [InlineData("listening_problemplan", "LOW")]
    [InlineData("listening_comparetable", null)]
    [InlineData("listening_paralleltracks", null)]
    [InlineData("listening_relationshipmap", null)]
    [InlineData("listening_truefalse", "LOW")]
    [InlineData("listening_checkpoint", "LOW")]
    [InlineData("story_element_suggestion", "LOW")]
    [InlineData("gray_zone_evaluation", null)]
    [InlineData("outline_section_safety", null)]
    [InlineData("creator_assistance_safety", null)]
    public async Task Story_content_calls_cap_model_thinking_to_stay_inside_core_budget(string schemaName, string? expectedLevel)
    {
        using var transport = new Transport(HttpStatusCode.OK, """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{}"}]}}]}""");
        using var sdk = CreateSdk(transport);
        await CreateClient(sdk).GenerateStructuredAsync("test", schemaName, Schema);
        using var wire = JsonDocument.Parse(transport.RequestBody!);
        var config = wire.RootElement.GetProperty("generationConfig");
        if (expectedLevel is null)
            Assert.False(config.TryGetProperty("thinkingConfig", out _));
        else
            Assert.Equal(expectedLevel, config.GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());
    }

    [Fact]
    public void Provider_diagnostic_never_returns_arbitrary_provider_text()
    {
        var result = VertexAIGeminiClient.ClassifyProviderDiagnostic("private-story secret-key responseSchema INVALID_ARGUMENT");
        Assert.Equal("responseSchema,INVALID_ARGUMENT", result);
        Assert.Equal("UNCLASSIFIED", VertexAIGeminiClient.ClassifyProviderDiagnostic("private-story secret-key"));
    }

    private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new { type = "object" });

    [Theory]
    [InlineData("learning_quiz")]
    [InlineData("learning_vocabulary")]
    [InlineData("story_content")]
    public async Task Max_tokens_survives_vertex_error_handling_and_reaches_middleware(string schemaName)
    {
        using var transport = new Transport(HttpStatusCode.OK, """
            {"candidates":[{"finishReason":"MAX_TOKENS","content":{"role":"model","parts":[{"text":"private partial output"}]}}]}
            """);
        using var sdk = CreateSdk(transport);
        var client = CreateClient(sdk);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        async Task Invoke(HttpContext _)
        {
            var error = await Assert.ThrowsAsync<LlmOutputTruncatedException>(() =>
                client.GenerateStructuredAsync("private story", schemaName, Schema));
            throw error;
        }
        var middleware = new AIExceptionHandlingMiddleware(Invoke, NullLogger<AIExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, transport.Calls);
        Assert.Equal(502, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("AI_OUTPUT_TRUNCATED", body.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("private", body.RootElement.GetRawText());
    }

    [Fact]
    public async Task MaxTokensFinish_StillAddsUsageToRequestCounter()
    {
        using var transport = new Transport(HttpStatusCode.OK, """
            {"candidates":[{"finishReason":"MAX_TOKENS","content":{"role":"model","parts":[{"text":"partial"}]}}],
             "usageMetadata":{"promptTokenCount":800,"candidatesTokenCount":4096,"thoughtsTokenCount":100}}
            """);
        using var sdk = CreateSdk(transport);
        var counter = StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.BeginRequest();

        await Assert.ThrowsAsync<LlmOutputTruncatedException>(() =>
            CreateClient(sdk).GenerateStructuredAsync("test", "story_content", Schema));

        // Thinking tokens bill as output, so they count against the story's budget too.
        Assert.Equal((800, 4196), (counter.InputTokens, counter.OutputTokens));
    }

    [Fact]
    public async Task ResponseWithoutCandidates_StillAddsUsageToRequestCounter()
    {
        using var transport = new Transport(HttpStatusCode.OK, """
            {"candidates":[],"usageMetadata":{"promptTokenCount":500,"candidatesTokenCount":0}}
            """);
        using var sdk = CreateSdk(transport);
        var counter = StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.BeginRequest();

        await Assert.ThrowsAnyAsync<Exception>(() => CreateClient(sdk).GenerateStructuredAsync("test", "story_outline", Schema));

        Assert.Equal((500, 0), (counter.InputTokens, counter.OutputTokens));
    }

    [Fact]
    public async Task SuccessfulCall_AddsUsageToRequestCounter()
    {
        using var transport = new Transport(HttpStatusCode.OK, """
            {"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{}"}]}}],
             "usageMetadata":{"promptTokenCount":300,"candidatesTokenCount":120}}
            """);
        using var sdk = CreateSdk(transport);
        var counter = StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.BeginRequest();

        await CreateClient(sdk).GenerateStructuredAsync("test", "story_outline", Schema);

        Assert.Equal((300, 120), (counter.InputTokens, counter.OutputTokens));
    }

    [Theory]
    [InlineData("story_content", true)]
    [InlineData("refined_story_content", true)]
    [InlineData("learning_quiz", true)]
    [InlineData("story_content", false)]
    public async Task Rate_limit_preserves_provider_delay_through_sdk_and_middleware(string schemaName, bool hasHint)
    {
        var details = hasHint ? """, "details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"90.5s"}]""" : "";
        using var transport = new Transport(HttpStatusCode.TooManyRequests,
            "{\"error\":{\"code\":429,\"message\":\"private provider details\",\"status\":\"RESOURCE_EXHAUSTED\"" + details + "}}");
        using var sdk = CreateSdk(transport);
        var client = CreateClient(sdk);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        async Task Invoke(HttpContext _)
        {
            var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.GenerateStructuredAsync("private story", schemaName, Schema));
            Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
            if (hasHint) Assert.Equal(90.5, error.Data[VertexAIGeminiClient.RetryAfterSecondsKey]);
            else Assert.Null(error.Data[VertexAIGeminiClient.RetryAfterSecondsKey]);
            throw error;
        }
        var middleware = new AIExceptionHandlingMiddleware(Invoke, NullLogger<AIExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, transport.Calls);
        Assert.Equal(429, context.Response.StatusCode);
        Assert.Equal(hasHint ? "91" : "", context.Response.Headers.RetryAfter.ToString());
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("AI_PROVIDER_429", body.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("private", body.RootElement.GetRawText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deadline_is_a_timeout_but_caller_cancellation_is_preserved(bool callerCancels)
    {
        using var transport = new SlowTransport();
        using var sdk = new Client(vertexAI: true, project: "offline-test-project", location: "global",
            credential: GoogleCredential.FromAccessToken("offline-test-token"),
            clientOptions: new ClientOptions { HttpClientFactory = () => new HttpClient(transport, disposeHandler: false) });
        var client = new VertexAIGeminiClient(Options.Create(new VertexAIOptions
        {
            ProjectId = "offline-test-project", Model = "test-model", TimeoutSeconds = 1
        }), NullLogger<VertexAIGeminiClient>.Instance, sdk);
        using var caller = new CancellationTokenSource();
        if (callerCancels) caller.CancelAfter(50);
        var operation = client.GenerateStructuredAsync("test", "learning_timeout_test", Schema, caller.Token);
        if (callerCancels) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        else await Assert.ThrowsAsync<TimeoutException>(() => operation);
    }

    private sealed class SlowTransport : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("Unreachable");
        }
    }

    private static VertexAIGeminiClient CreateClient(Client sdk) => new(Options.Create(new VertexAIOptions
    {
        AuthMode = "Adc", ProjectId = "offline-test-project", Location = "global", Model = "test-model"
    }), NullLogger<VertexAIGeminiClient>.Instance, sdk);

    private static Client CreateSdk(Transport transport) => new(vertexAI: true,
        project: "offline-test-project", location: "global", credential: GoogleCredential.FromAccessToken("offline-test-token"),
        httpOptions: new HttpOptions { RetryOptions = new HttpRetryOptions { Attempts = 1 } },
        clientOptions: new ClientOptions { HttpClientFactory = () => new HttpClient(transport, disposeHandler: false) });

    private sealed class Transport(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? RequestBody { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            RequestBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}
