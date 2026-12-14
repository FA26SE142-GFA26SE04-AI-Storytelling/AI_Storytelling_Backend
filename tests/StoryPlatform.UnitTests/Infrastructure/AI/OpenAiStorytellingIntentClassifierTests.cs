using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class OpenAiStorytellingIntentClassifierTests
{
    [Theory]
    [InlineData(true, "Cáo đang kiếm ai?", 1)]
    [InlineData(false, "Cáo đang kiếm ai?", 0)]
    [InlineData(true, "Cáo đang kiếm ai? Contact me at sample@example.test", 0)]
    public async Task DispatchesOnlyWithZdrAndSafeCandidateInput(bool zdr, string utterance, int expectedCalls)
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var classifier = new OpenAiStorytellingIntentClassifier(http,
            Options.Create(new OpenAiOptions { ApiKey = "unit-test", IntentModel = "unit-model", ZeroDataRetentionConfirmed = zdr }),
            new DeterministicMediaOutboundPrivacyGuard());
        var result = await classifier.ClassifyAsync(new IntentClassificationRequest(utterance,
            [new IntentCandidate("c1", "qa", ["Cáo tìm ai?"])]));

        Assert.Equal(expectedCalls, handler.Calls);
        if (expectedCalls == 0)
        {
            Assert.Null(result);
            return;
        }

        Assert.Equal(new IntentClassification("EXPLAIN", "c1"), result);
        using var body = JsonDocument.Parse(Assert.IsType<string>(handler.Body));
        Assert.False(body.RootElement.GetProperty("store").GetBoolean());
        Assert.True(body.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
        using var input = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Assert.Equal(2, input.RootElement.EnumerateObject().Count());
        Assert.Equal(utterance, input.RootElement.GetProperty("utterance").GetString());
        var candidate = input.RootElement.GetProperty("candidates")[0];
        Assert.Equal(3, candidate.EnumerateObject().Count());
        Assert.Equal("c1", candidate.GetProperty("id").GetString());
        Assert.Equal("unit-model", body.RootElement.GetProperty("model").GetString());
        Assert.False(body.RootElement.TryGetProperty("reasoning_effort", out _));
    }

    [Fact]
    public async Task WithoutConfiguredModel_DoesNotDispatch()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var classifier = new OpenAiStorytellingIntentClassifier(http,
            Options.Create(new OpenAiOptions { ApiKey = "unit-test", ZeroDataRetentionConfirmed = true }),
            new DeterministicMediaOutboundPrivacyGuard());

        var result = await classifier.ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?",
            [new IntentCandidate("c1", "qa", ["Cáo tìm ai?"])]));

        Assert.Null(result);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ConfiguredReasoningEffort_IsSent()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var classifier = new OpenAiStorytellingIntentClassifier(http,
            Options.Create(new OpenAiOptions
            {
                ApiKey = "unit-test", IntentModel = "unit-model", ReasoningEffort = "none", ZeroDataRetentionConfirmed = true
            }),
            new DeterministicMediaOutboundPrivacyGuard());

        await classifier.ClassifyAsync(new IntentClassificationRequest("Cáo đang kiếm ai?",
            [new IntentCandidate("c1", "qa", ["Cáo tìm ai?"])]));

        using var body = JsonDocument.Parse(Assert.IsType<string>(handler.Body));
        Assert.Equal("none", body.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"bad\"}}", "OPENAI_INTENT_HTTP_400")]
    [InlineData(HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"{}\"}}]}", "OPENAI_INTENT_INVALID_RESPONSE")]
    [InlineData(HttpStatusCode.OK, "not json", "OPENAI_INTENT_INVALID_RESPONSE")]
    public async Task ProviderFailure_IsLoggedWithoutChildText(HttpStatusCode status, string response, string errorCode)
    {
        const string utterance = "Cáo đang kiếm ai ở bìa rừng?";
        using var handler = new RecordingHandler(status, response);
        using var http = new HttpClient(handler);
        var logger = new ListLogger();
        var classifier = new OpenAiStorytellingIntentClassifier(http,
            Options.Create(new OpenAiOptions { ApiKey = "unit-test", IntentModel = "unit-model", ZeroDataRetentionConfirmed = true }),
            new DeterministicMediaOutboundPrivacyGuard(), logger);

        var result = await classifier.ClassifyAsync(new IntentClassificationRequest(utterance,
            [new IntentCandidate("c1", "qa", ["Cáo tìm ai?"])]));

        Assert.Null(result);
        var failure = Assert.Single(logger.Messages, message => message.Level == LogLevel.Warning);
        Assert.Contains(errorCode, failure.Text);
        Assert.DoesNotContain(logger.Messages, message => message.Text.Contains("bìa rừng") || message.Text.Contains("unit-test"));
    }

    private sealed class ListLogger : ILogger<OpenAiStorytellingIntentClassifier>
    {
        public List<(LogLevel Level, string Text)> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add((logLevel, formatter(state, exception)));
    }

    private sealed class RecordingHandler(HttpStatusCode status = HttpStatusCode.OK, string? response = null) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.openai.com/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (response is not null)
                return new HttpResponseMessage(status) { Content = new StringContent(response) };
            return new HttpResponseMessage(status)
            {
                Content = new StringContent("""
                    {"choices":[{"finish_reason":"stop","message":{"content":"{\"intent\":\"EXPLAIN\",\"candidateId\":\"c1\"}"}}]}
                    """)
            };
        }
    }
}
