using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StoryPlatform.AI.Application.Abstractions.LLM;
using StoryPlatform.AI.Infrastructure.LLM.Gemini;
using Xunit;

namespace StoryPlatform.AI.UnitTests;

public sealed class LlmTokenUsageTests
{
    [Fact]
    public void Add_SumsAcrossCalls_AndTreatsNegativeAsZero()
    {
        var counter = LlmTokenUsage.BeginRequest();

        LlmTokenUsage.Add(100, 20);
        LlmTokenUsage.Add(50, 5);
        LlmTokenUsage.Add(-10, -3);

        Assert.Equal(150, counter.InputTokens);
        Assert.Equal(25, counter.OutputTokens);
    }

    [Fact]
    public async Task Add_WithoutRequest_IsIgnored()
    {
        await Task.Run(() => LlmTokenUsage.Add(10, 10));
        Assert.Null(await Task.Run(() => LlmTokenUsage.Current));
    }

    [Fact]
    public async Task Requests_KeepSeparateCounters()
    {
        static async Task<LlmTokenUsageCounter> Run(int tokens)
        {
            var counter = LlmTokenUsage.BeginRequest();
            await Task.Yield();
            LlmTokenUsage.Add(tokens, tokens);
            await Task.WhenAll(Task.Run(() => LlmTokenUsage.Add(1, 0)), Task.Run(() => LlmTokenUsage.Add(1, 0)));
            return counter;
        }

        var results = await Task.WhenAll(Task.Run(() => Run(100)), Task.Run(() => Run(7)));

        Assert.Equal((102, 100), (results[0].InputTokens, results[0].OutputTokens));
        Assert.Equal((9, 7), (results[1].InputTokens, results[1].OutputTokens));
    }

    [Fact]
    public async Task GeminiClient_AddsUsage_EvenWhenOutputIsRejected()
    {
        using var handler = new StubHandler("""{"candidates":[],"usageMetadata":{"promptTokenCount":640,"candidatesTokenCount":32,"thoughtsTokenCount":8}}""");
        var client = new GeminiLlmClient(new HttpClient(handler), Options.Create(new GeminiOptions
        {
            ApiKey = "offline-test-key", Model = "test-model", Endpoint = "https://example.invalid/v1beta"
        }));
        var counter = LlmTokenUsage.BeginRequest();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GenerateStructuredAsync("test", "story_outline", JsonSerializer.SerializeToElement(new { type = "object" })));

        Assert.Equal((640, 40), (counter.InputTokens, counter.OutputTokens));
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }
}
