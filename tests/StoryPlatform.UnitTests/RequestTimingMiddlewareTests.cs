using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging;
using StoryPlatform.Api.Middleware;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class RequestTimingMiddlewareTests
{
    private readonly RecordingLoggerFactory _logs = new();
    private readonly ManualTimestampClock _clock = new();

    [Fact]
    public async Task Logs_method_route_status_and_duration()
    {
        await RunAsync(Request("GET", "/api/v1/x/5", "api/v1/x/{id:int}"), _ => { _clock.Advance(143); return Task.CompletedTask; });

        var entry = Assert.Single(_logs.Entries);
        Assert.Equal("RequestTiming", entry.Category);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("RequestTiming Method=GET Route=api/v1/x/{id:int} Status=200 DurationMs=143", entry.Message);
    }

    [Fact]
    public async Task Never_logs_the_real_path_or_query()
    {
        var context = Request("GET", "/api/v1/x/98765", "api/v1/x/{id:int}");
        context.Request.QueryString = new QueryString("?token=secret-value");

        await RunAsync(context);

        var message = Assert.Single(_logs.Entries).Message;
        Assert.DoesNotContain("98765", message);
        Assert.DoesNotContain("secret-value", message);
    }

    [Fact]
    public async Task Unmatched_request_hides_its_path()
    {
        await RunAsync(Request("GET", "/wp-admin/98765"));

        var message = Assert.Single(_logs.Entries).Message;
        Assert.Contains("Route=(unmatched)", message);
        Assert.DoesNotContain("wp-admin", message);
    }

    [Theory]
    [InlineData("OPTIONS", "/api/v1/x")]
    [InlineData("GET", "/health")]
    [InlineData("GET", "/healthz")]
    [InlineData("GET", "/hubs/notifications")]
    [InlineData("GET", "/swagger/index.html")]
    public async Task Skips_preflight_health_hubs_and_swagger(string method, string path)
    {
        var called = false;

        await RunAsync(Request(method, path), _ => { called = true; return Task.CompletedTask; });

        Assert.True(called);
        Assert.Empty(_logs.Entries);
    }

    [Fact]
    public async Task Similar_prefix_is_still_logged()
    {
        await RunAsync(Request("GET", "/healthy-stories"));

        Assert.Single(_logs.Entries);
    }

    [Fact]
    public async Task Unknown_method_is_logged_as_other()
    {
        await RunAsync(Request("X-98765", "/api/v1/x"));

        var message = Assert.Single(_logs.Entries).Message;
        Assert.Contains("Method=OTHER", message);
        Assert.DoesNotContain("98765", message);
    }

    [Fact]
    public async Task Exception_is_logged_as_500_and_rethrown()
    {
        var failure = new InvalidOperationException("boom");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(Request("GET", "/api/v1/x"), _ => throw failure));

        Assert.Same(failure, thrown);
        Assert.Contains("Status=500", Assert.Single(_logs.Entries).Message);
    }

    [Fact]
    public async Task Aborted_before_response_is_499()
    {
        var context = Request("GET", "/api/v1/x");
        context.RequestAborted = new CancellationToken(true);

        await RunAsync(context);

        Assert.Contains("Status=499", Assert.Single(_logs.Entries).Message);
    }

    [Fact]
    public async Task Aborted_after_response_started_keeps_status()
    {
        var context = Request("GET", "/api/v1/x");
        context.Features.Set<IHttpResponseFeature>(new StartedResponse());
        context.RequestAborted = new CancellationToken(true);

        await RunAsync(context);

        Assert.Contains("Status=200", Assert.Single(_logs.Entries).Message);
    }

    private Task RunAsync(HttpContext context, RequestDelegate? next = null) =>
        new RequestTimingMiddleware(next ?? (_ => Task.CompletedTask), _logs, _clock).InvokeAsync(context);

    private static DefaultHttpContext Request(string method, string path, string? route = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (route is not null)
            context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0, null, null));
        return context;
    }

    private sealed class StartedResponse : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private sealed class ManualTimestampClock : TimeProvider
    {
        private long _milliseconds;
        public void Advance(long milliseconds) => _milliseconds += milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;
    }

    private sealed class RecordingLoggerFactory : ILoggerFactory
    {
        public List<(string Category, LogLevel Level, string Message)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Recorder(categoryName, Entries);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        private sealed class Recorder(string category, List<(string, LogLevel, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => entries.Add((category, logLevel, formatter(state, exception)));
        }
    }
}
