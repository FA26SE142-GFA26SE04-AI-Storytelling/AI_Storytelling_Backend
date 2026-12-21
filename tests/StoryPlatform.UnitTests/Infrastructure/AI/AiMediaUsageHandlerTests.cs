using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

/// <summary>Đọc số dùng Google báo về trong thân phản hồi của các lời gọi làm ảnh, giọng đọc và nghe lại.</summary>
public sealed class AiMediaUsageHandlerTests
{
    private const string ImageUrl =
        "https://aiplatform.googleapis.com/v1/projects/p/locations/global/publishers/google/models/gemini-3.1-flash-image:generateContent";

    private sealed class FakeRecorder(bool fail = false) : IAiMediaUsageRecorder
    {
        public List<AiMediaUsageEntry> Calls { get; } = [];

        public Task RecordAsync(AiMediaUsageEntry entry, CancellationToken cancellationToken = default)
        {
            if (fail) throw new InvalidOperationException("db down");
            Calls.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class StubInner(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            // Content chỉ đọc được một lần như phản hồi mạng thật.
            Task.FromResult(new HttpResponseMessage(status) { Content = new StreamContent(new OneShotStream(Encoding.UTF8.GetBytes(body))) });
    }

    private sealed class OneShotStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private static async Task<HttpResponseMessage> SendAsync(IAiMediaUsageRecorder recorder, string operation, string body,
        HttpStatusCode status = HttpStatusCode.OK, string url = ImageUrl)
    {
        var handler = new AiMediaUsageHandler(operation, recorder, NullLogger<AiMediaUsageHandler>.Instance)
        {
            InnerHandler = new StubInner(status, body)
        };
        using var invoker = new HttpMessageInvoker(handler);
        return await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, url), CancellationToken.None);
    }

    [Fact]
    public async Task Image_SplitsMediaTextAndThoughtTokens_AndUsesStoryContext()
    {
        var recorder = new FakeRecorder();
        using (AiUsageContext.Begin(7, 70, excludedFromBudget: true))
            await SendAsync(recorder, AiMediaOperations.Image, """
                {"usageMetadata":{"promptTokenCount":900,"candidatesTokenCount":1150,"thoughtsTokenCount":200,
                 "candidatesTokensDetails":[{"modality":"IMAGE","tokenCount":1120},{"modality":"TEXT","tokenCount":30}]}}
                """);

        Assert.Equal(new AiMediaUsageEntry(7, 70, "image", "gemini-3.1-flash-image", 200, 900, 230, 1120, 0),
            Assert.Single(recorder.Calls));
    }

    [Theory]
    [InlineData("image", 0, 500)]
    [InlineData("speech", 0, 500)]
    [InlineData("imageReview", 500, 0)]
    [InlineData("mediaPlanning", 500, 0)]
    [InlineData("storytelling", 500, 0)]
    public async Task WithoutModalityDetails_FallsBackByOperation(string operation, int text, int media)
    {
        var recorder = new FakeRecorder();
        await SendAsync(recorder, operation, """{"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":500}}""");

        var call = Assert.Single(recorder.Calls);
        Assert.Equal((null, 10, text, media), (call.StoryId, call.InputTokens, call.TextOutputTokens, call.MediaOutputTokens));
    }

    [Theory]
    [InlineData("12.500s", 13)]
    [InlineData("12s", 12)]
    public async Task WordTiming_RoundsBilledDurationUp(string duration, int seconds)
    {
        var recorder = new FakeRecorder();
        await SendAsync(recorder, AiMediaOperations.WordTiming, "{\"results\":[],\"metadata\":{\"totalBilledDuration\":\"" + duration + "\"}}",
            url: "https://speech.googleapis.com/v2/projects/p/locations/global/recognizers/_:recognize");

        var call = Assert.Single(recorder.Calls);
        Assert.Equal(("wordTiming", "speech-to-text", seconds, 0), (call.Operation, call.Model, call.BilledSeconds, call.InputTokens));
    }

    [Theory]
    [InlineData("image", "{}")]
    [InlineData("image", "not json")]
    [InlineData("image", """{"usageMetadata":{"promptTokenCount":0}}""")]
    [InlineData("image", """{"usageMetadata":"broken"}""")]
    [InlineData("image", """[]""")]
    [InlineData("wordTiming", """{"results":[]}""")]
    [InlineData("wordTiming", """{"metadata":{"totalBilledDuration":"abc"}}""")]
    public async Task NothingBilledOrUnreadable_RecordsNothing_AndKeepsBody(string operation, string body)
    {
        var recorder = new FakeRecorder();
        var response = await SendAsync(recorder, operation, body);

        Assert.Empty(recorder.Calls);
        Assert.Equal(body, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ErrorStatusWithUsage_IsRecorded()
    {
        var recorder = new FakeRecorder();
        await SendAsync(recorder, AiMediaOperations.ImageReview, """{"usageMetadata":{"promptTokenCount":5}}""", HttpStatusCode.BadRequest);
        Assert.Equal((400, 5), (recorder.Calls[0].HttpStatus, recorder.Calls[0].InputTokens));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProviderCanStillReadTheStreamAfterwards(bool recorderFails)
    {
        // HttpContent giữ lại một stream duy nhất: nếu handler đọc bằng stream thì provider chỉ còn stream đã ở cuối.
        const string body = """{"usageMetadata":{"promptTokenCount":5}}""";
        var response = await SendAsync(new FakeRecorder(recorderFails), AiMediaOperations.Speech, body);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        Assert.Equal(body, await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task LongModel_IsTruncatedTo100Characters()
    {
        var recorder = new FakeRecorder();
        await SendAsync(recorder, AiMediaOperations.Image, """{"usageMetadata":{"promptTokenCount":5}}""",
            url: $"https://ai.test/models/{new string('m', 200)}:generateContent");
        Assert.Equal(100, recorder.Calls[0].Model.Length);
    }
}
