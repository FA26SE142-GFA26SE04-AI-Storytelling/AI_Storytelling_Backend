using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class GeminiStorytellingIntentClassifierTests
{
    private const string ExpectedUrl =
        "https://aiplatform.googleapis.com/v1/projects/unit-project/locations/global/publishers/google/models/unit-model:generateContent";

    private static readonly IntentCandidate[] Candidates = [new IntentCandidate("c1", "qa", ["Cáo tìm ai?"])];

    private static GeminiStorytellingIntentClassifier Create(HttpMessageHandler handler, StorytellingIntentOptions? intent = null,
        VertexOptions? vertex = null, ILogger<GeminiStorytellingIntentClassifier>? logger = null) =>
        new(new HttpClient(handler),
            Options.Create(intent ?? new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true }),
            Options.Create(vertex ?? new VertexOptions { UseVertex = true, ProjectId = "unit-project", Location = "global" }),
            new DeterministicMediaOutboundPrivacyGuard(), logger);

    [Fact]
    public async Task VertexRequest_SendsOnlyUtteranceAndCandidates_WithStrictJsonOutput()
    {
        using var handler = new RecordingHandler();
        var result = await Create(handler).ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates));

        Assert.Equal(new IntentClassification("EXPLAIN", "c1"), result);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(ExpectedUrl, handler.Url);
        using var body = JsonDocument.Parse(Assert.IsType<string>(handler.Body));
        var config = body.RootElement.GetProperty("generationConfig");
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        Assert.Equal(0, config.GetProperty("temperature").GetDouble());
        Assert.Equal(64, config.GetProperty("maxOutputTokens").GetInt32());
        Assert.False(config.TryGetProperty("thinkingConfig", out _));
        var schema = config.GetProperty("responseSchema");
        Assert.Equal(["intent", "candidateId"],
            schema.GetProperty("required").EnumerateArray().Select(value => value.GetString()!).ToArray());
        Assert.True(schema.GetProperty("properties").GetProperty("candidateId").GetProperty("nullable").GetBoolean());
        Assert.True(body.RootElement.TryGetProperty("systemInstruction", out _));
        Assert.False(body.RootElement.TryGetProperty("tools", out _));

        var contents = body.RootElement.GetProperty("contents");
        Assert.Equal(1, contents.GetArrayLength());
        using var input = JsonDocument.Parse(contents[0].GetProperty("parts")[0].GetProperty("text").GetString()!);
        Assert.Equal(2, input.RootElement.EnumerateObject().Count());
        Assert.Equal("Cáo đang kiếm ai?", input.RootElement.GetProperty("utterance").GetString());
        var candidate = input.RootElement.GetProperty("candidates")[0];
        Assert.Equal(3, candidate.EnumerateObject().Count());
        Assert.Equal("c1", candidate.GetProperty("id").GetString());
    }

    public static TheoryData<string, StorytellingIntentOptions, VertexOptions> NotDispatchable => new()
    {
        // Chưa có xác nhận được dùng AI tạo sinh cho trẻ dưới 18 tuổi.
        { "Cáo đang kiếm ai?", new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true },
            new VertexOptions { UseVertex = true, ProjectId = "unit-project" } },
        { "Cáo đang kiếm ai?", new StorytellingIntentOptions { Model = "unit-model" },
            new VertexOptions { UseVertex = true, ProjectId = "unit-project" } },
        { "Cáo đang kiếm ai?", new StorytellingIntentOptions { ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true },
            new VertexOptions { UseVertex = true, ProjectId = "unit-project" } },
        { "Cáo đang kiếm ai?", new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true },
            new VertexOptions { UseVertex = false, ProjectId = "unit-project" } },
        { "Cáo đang kiếm ai?", new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true },
            new VertexOptions { UseVertex = true, ProjectId = "" } },
        { "Cáo đang kiếm ai? Contact me at sample@example.test",
            new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true },
            new VertexOptions { UseVertex = true, ProjectId = "unit-project" } },
    };

    [Theory]
    [MemberData(nameof(NotDispatchable))]
    public async Task WithoutZdrModelVertexOrSafeInput_DoesNotDispatch(string utterance, StorytellingIntentOptions intent, VertexOptions vertex)
    {
        using var handler = new RecordingHandler();
        var classifier = Create(handler, intent, vertex);
        var request = new IntentClassificationRequest(utterance, Candidates);

        Assert.False(classifier.CanDispatch(request));
        Assert.Null(await classifier.ClassifyAsync(request));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ConfiguredThinkingLevel_IsSent()
    {
        using var handler = new RecordingHandler();
        await Create(handler, new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true, ThinkingLevel = "minimal" })
            .ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates));

        using var body = JsonDocument.Parse(Assert.IsType<string>(handler.Body));
        Assert.Equal("minimal", body.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig")
            .GetProperty("thinkingLevel").GetString());
    }

    [Fact]
    public async Task ConfiguredThinkingBudgetZero_IsSent()
    {
        using var handler = new RecordingHandler();
        await Create(handler, new StorytellingIntentOptions { Model = "unit-model", ZeroDataRetentionConfirmed = true, LiveGenerativeAiEnabled = true, ThinkingBudget = 0 })
            .ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates));

        using var body = JsonDocument.Parse(Assert.IsType<string>(handler.Body));
        var thinkingConfig = body.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig");
        Assert.Equal(0, thinkingConfig.GetProperty("thinkingBudget").GetInt32());
        Assert.False(thinkingConfig.TryGetProperty("thinkingLevel", out _));
    }

    [Fact]
    public async Task NoneWithNullCandidate_IsAccepted()
    {
        using var handler = new RecordingHandler(response: Envelope("{\"intent\":\"NONE\",\"candidateId\":null}"));
        var result = await Create(handler).ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates));

        Assert.Equal(new IntentClassification("NONE", null), result);
    }

    [Fact]
    public async Task ThoughtParts_AreIgnored()
    {
        const string response = """
            {"candidates":[{"finishReason":"STOP","content":{"role":"model","parts":[
              {"text":"thinking about it","thought":true},
              {"text":"{\"intent\":\"RECAP\",\"candidateId\":\"c1\"}"}]}}]}
            """;
        using var handler = new RecordingHandler(response: response);
        var result = await Create(handler).ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates));

        Assert.Equal(new IntentClassification("RECAP", "c1"), result);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"quota\"}}", "GEMINI_INTENT_HTTP_429")]
    [InlineData(HttpStatusCode.OK, "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}", "GEMINI_INTENT_BLOCKED")]
    [InlineData(HttpStatusCode.OK, "{\"candidates\":[{\"finishReason\":\"SAFETY\"}]}", "GEMINI_INTENT_BLOCKED")]
    [InlineData(HttpStatusCode.OK, "{\"candidates\":[{\"finishReason\":\"MAX_TOKENS\",\"content\":{\"parts\":[{\"text\":\"{\"}]}}]}", "GEMINI_INTENT_INVALID_RESPONSE")]
    [InlineData(HttpStatusCode.OK, "not json", "GEMINI_INTENT_INVALID_RESPONSE")]
    [InlineData(HttpStatusCode.OK, "{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"parts\":[{\"text\":\"{\\\"intent\\\":\\\"PLAY\\\",\\\"candidateId\\\":\\\"c1\\\"}\"}]}}]}", "GEMINI_INTENT_INVALID_RESPONSE")]
    [InlineData(HttpStatusCode.OK, "{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"parts\":[{\"text\":\"{\\\"intent\\\":\\\"NONE\\\",\\\"candidateId\\\":\\\"c1\\\"}\"}]}}]}", "GEMINI_INTENT_INVALID_RESPONSE")]
    [InlineData(HttpStatusCode.OK, "{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"parts\":[{\"text\":\"{\\\"intent\\\":\\\"RECAP\\\",\\\"candidateId\\\":\\\"c1\\\",\\\"extra\\\":1}\"}]}}]}", "GEMINI_INTENT_INVALID_RESPONSE")]
    public async Task ProviderFailure_ReturnsNullAndLogsWithoutChildText(HttpStatusCode status, string response, string errorCode)
    {
        const string utterance = "Cáo đang kiếm ai ở bìa rừng?";
        using var handler = new RecordingHandler(status, response);
        var logger = new ListLogger();

        var result = await Create(handler, logger: logger).ClassifyAsync(new IntentClassificationRequest(utterance, Candidates));

        Assert.Null(result);
        var failure = Assert.Single(logger.Messages, message => message.Level == LogLevel.Warning);
        Assert.Contains(errorCode, failure.Text);
        Assert.DoesNotContain(logger.Messages, message => message.Text.Contains("bìa rừng"));
    }

    [Fact]
    public async Task NetworkFailure_ReturnsNull()
    {
        using var handler = new RecordingHandler(error: new HttpRequestException("down"));
        var logger = new ListLogger();

        Assert.Null(await Create(handler, logger: logger).ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates)));
        Assert.Contains(logger.Messages, message => message.Text.Contains("GEMINI_INTENT_UNAVAILABLE"));
    }

    [Fact]
    public async Task CallerCancellation_IsRethrown()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new RecordingHandler(error: null, onSend: cts.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create(handler).ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?", Candidates), cts.Token));
    }

    private static string Envelope(string pick) => JsonSerializer.Serialize(new
    {
        candidates = new[] { new { finishReason = "STOP", content = new { role = "model", parts = new[] { new { text = pick } } } } }
    });

    private sealed class ListLogger : ILogger<GeminiStorytellingIntentClassifier>
    {
        public List<(LogLevel Level, string Text)> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add((logLevel, formatter(state, exception)));
    }

    private sealed class RecordingHandler(
        HttpStatusCode status = HttpStatusCode.OK, string? response = null, Exception? error = null, Action? onSend = null)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Body { get; private set; }
        public string? Url { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Null(request.Headers.Authorization);
            Url = request.RequestUri!.AbsoluteUri;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            onSend?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (error is not null) throw error;
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(response ?? Envelope("{\"intent\":\"EXPLAIN\",\"candidateId\":\"c1\"}"))
            };
        }
    }
}
