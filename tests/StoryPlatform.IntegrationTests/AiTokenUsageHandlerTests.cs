using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.IntegrationTests;

/// <summary>
/// Core đọc 2 header token của AI API và ghi vào truyện đang chạy (ngân sách token mỗi lượt).
/// </summary>
public sealed class AiTokenUsageHandlerTests
{
    private sealed record Recorded(int? StoryId, int? JobId, string Endpoint, int Status, int Input, int Output);

    private sealed class FakeRecorder(bool fail = false) : IStoryAiTokenRecorder
    {
        public List<Recorded> Calls { get; } = [];

        public Task RecordAsync(int? storyId, int? generationJobId, string endpoint, int httpStatus,
            int inputTokens, int outputTokens, CancellationToken cancellationToken = default)
        {
            if (fail) throw new InvalidOperationException("db down");
            Calls.Add(new Recorded(storyId, generationJobId, endpoint, httpStatus, inputTokens, outputTokens));
            return Task.CompletedTask;
        }
    }

    private sealed class StubInner(HttpStatusCode status, string? input, string? output) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
            if (input is not null) response.Headers.TryAddWithoutValidation("X-AI-Input-Tokens", input);
            if (output is not null) response.Headers.TryAddWithoutValidation("X-AI-Output-Tokens", output);
            return Task.FromResult(response);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        FakeRecorder recorder, HttpStatusCode status, string? input, string? output, string path = "/api/ai/outline")
    {
        var handler = new AiTokenUsageHandler(recorder, NullLogger<AiTokenUsageHandler>.Instance)
        {
            InnerHandler = new StubInner(status, input, output)
        };
        using var invoker = new HttpMessageInvoker(handler);
        return await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://ai.test" + path), CancellationToken.None);
    }

    [Fact]
    public async Task RecordsUsage_WhenContextAndHeadersPresent()
    {
        var recorder = new FakeRecorder();
        using (AiUsageContext.Begin(7, 70))
        {
            var response = await SendAsync(recorder, HttpStatusCode.OK, "1500", "400");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(new Recorded(7, 70, "api/ai/outline", 200, 1500, 400), Assert.Single(recorder.Calls));
    }

    [Fact]
    public async Task RecordsUsage_OnErrorStatus()
    {
        var recorder = new FakeRecorder();
        using (AiUsageContext.Begin(7, null))
        {
            await SendAsync(recorder, HttpStatusCode.InternalServerError, "900", "0", "/api/ai/story-content");
        }

        Assert.Equal(new Recorded(7, null, "api/ai/story-content", 500, 900, 0), Assert.Single(recorder.Calls));
    }

    [Fact]
    public async Task NoUsageContext_RecordsStorylessRow()
    {
        // Lời gọi ngoài job tạo truyện (Gợi ý, hỗ trợ viết...) vẫn tốn token: ghi dòng không gắn truyện.
        var recorder = new FakeRecorder();
        await SendAsync(recorder, HttpStatusCode.OK, "100", "50", "/api/ai/creator-assistance");
        Assert.Equal(new Recorded(null, null, "api/ai/creator-assistance", 200, 100, 50), Assert.Single(recorder.Calls));
    }

    [Theory]
    [InlineData("abc", "400", 0, 400)]
    [InlineData(null, "400", 0, 400)]
    [InlineData("-5", "10", 0, 10)]
    public async Task InvalidOrMissingHeader_CountsAsZero(string? input, string? output, int expectedInput, int expectedOutput)
    {
        var recorder = new FakeRecorder();
        using (AiUsageContext.Begin(7, 70))
        {
            await SendAsync(recorder, HttpStatusCode.OK, input, output);
        }

        var call = Assert.Single(recorder.Calls);
        Assert.Equal((expectedInput, expectedOutput), (call.Input, call.Output));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("abc", "xyz")]
    [InlineData("0", "0")]
    public async Task SkipsRecording_WhenTotalIsZero(string? input, string? output)
    {
        var recorder = new FakeRecorder();
        using (AiUsageContext.Begin(7, 70))
        {
            await SendAsync(recorder, HttpStatusCode.OK, input, output);
        }

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task RecorderFailure_DoesNotThrow()
    {
        using (AiUsageContext.Begin(7, 70))
        {
            var response = await SendAsync(new FakeRecorder(fail: true), HttpStatusCode.OK, "10", "5");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task LongEndpoint_IsTruncatedTo100Characters()
    {
        var recorder = new FakeRecorder();
        using (AiUsageContext.Begin(7, 70))
        {
            await SendAsync(recorder, HttpStatusCode.OK, "1", "1", "/api/ai/" + new string('x', 200));
        }

        Assert.Equal(100, Assert.Single(recorder.Calls).Endpoint.Length);
    }

    [Fact]
    public void NestedContext_RestoresPreviousOnDispose()
    {
        Assert.Null(AiUsageContext.Current);
        using (AiUsageContext.Begin(1, 10))
        {
            using (AiUsageContext.Begin(2, null))
            {
                Assert.Equal((2, (int?)null), AiUsageContext.Current);
            }

            Assert.Equal((1, (int?)10), AiUsageContext.Current);
        }

        Assert.Null(AiUsageContext.Current);
    }
}
