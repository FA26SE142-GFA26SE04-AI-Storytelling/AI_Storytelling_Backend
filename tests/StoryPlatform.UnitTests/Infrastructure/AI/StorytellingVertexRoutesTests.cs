using System.Net;
using Microsoft.Extensions.Options;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

/// <summary>Cổng "global" từng mất 10–20 giây mỗi lần gọi trong khi cổng "us" chỉ 1 giây: Tale phải tự đi cổng còn nhanh.</summary>
public class StorytellingVertexRoutesTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Google(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private readonly Clock _clock = new();
    private static IOptions<VertexOptions> Vertex => Options.Create(new VertexOptions { UseVertex = true, ProjectId = "p", Location = "global" });

    private StorytellingVertexRoutes Routes(params string[] fallbacks) =>
        new(Vertex, Options.Create(new StorytellingIntentOptions { FallbackLocations = fallbacks }), _clock);

    [Fact]
    public void WhileACallIsStuck_TheSecondTryTakesAnotherRoute()
    {
        var routes = Routes("us", "eu");
        Assert.Equal("global", routes.Start().Location);
        Assert.Equal("global", routes.Start().Location);
        _clock.Now += StorytellingVertexRoutes.StuckAfter;
        Assert.Equal("us", routes.Start().Location);
    }

    [Fact]
    public void ASlowRouteRests_ThenIsTriedAgain()
    {
        var routes = Routes("us");
        var slow = routes.Start();
        _clock.Now += StorytellingVertexRoutes.SlowAfter;
        routes.Finish(slow.Call, null);
        Assert.Equal("us", routes.Start().Location);
        _clock.Now += StorytellingVertexRoutes.RestFor;
        Assert.Equal("global", routes.Start().Location);
    }

    [Fact]
    public void ACallCancelledEarly_SaysNothingAboutTheRoute()
    {
        var routes = Routes("us");
        routes.Finish(routes.Start().Call, null);
        Assert.Equal("global", routes.Start().Location);
    }

    /// <summary>"global" treo 5 giây, "us" chỉ hơi chậm 2 giây: không được quay về "global".</summary>
    [Fact]
    public void WhenEveryRouteWasSlow_TheLeastSlowIsUsed_ButNeverTheOneStillStuck()
    {
        var routes = Routes("us");
        var hung = routes.Start();
        _clock.Now += TimeSpan.FromSeconds(5);
        routes.Finish(hung.Call, null);
        var slower = routes.Start();
        _clock.Now += StorytellingVertexRoutes.SlowAfter;
        routes.Finish(slower.Call, true);

        Assert.Equal("us", routes.Start().Location);
        _clock.Now += StorytellingVertexRoutes.StuckAfter;
        Assert.Equal("global", routes.Start().Location);
        Assert.Equal("global", Routes().Start().Location);
    }

    [Fact]
    public async Task ARefusedCall_SendsTheNextOneToTheOtherAddress_SameModel()
    {
        var asked = new List<string>();
        var client = new HttpClient(new StorytellingVertexRouteHandler(Routes("us"), Vertex)
        {
            InnerHandler = new Google(request =>
            {
                asked.Add(request.RequestUri!.ToString());
                return new HttpResponseMessage(asked.Count == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
            })
        });
        for (var at = 0; at < 2; at++) await client.PostAsync(VertexUrlResolver.Resolve(Vertex.Value, new GeminiOptions(), "m"), null);

        Assert.Equal(
        [
            "https://aiplatform.googleapis.com/v1/projects/p/locations/global/publishers/google/models/m:generateContent",
            "https://aiplatform.us.rep.googleapis.com/v1/projects/p/locations/us/publishers/google/models/m:generateContent"
        ], asked);
    }
}
