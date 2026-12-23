using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

// Spec: docs/superpowers/specs/2026-12-23-request-timing-log-design.md

/// <summary>Mức log mặc định là Warning như production; thu mọi mục log được phép hiện.</summary>
public class RequestTimingApiFactory : ApiFactory
{
    public LogCapture Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.ConfigureTestServices(services => services.AddLogging(logging => logging.AddProvider(Logs)));
    }

    public sealed class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<(string Category, string Message)> _entries = new();

        public string[] Of(string category) =>
            _entries.Where(entry => entry.Category == category).Select(entry => entry.Message).ToArray();

        public void Clear() => _entries.Clear();
        public ILogger CreateLogger(string categoryName) => new Sink(categoryName, _entries);
        public void Dispose() { }

        private sealed class Sink(string category, ConcurrentQueue<(string, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => entries.Enqueue((category, formatter(state, exception)));
        }
    }
}

public sealed class DisabledRequestTimingApiFactory : RequestTimingApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("RequestTiming:Enabled", "false");
    }
}

public sealed class RequestTimingApiTests(RequestTimingApiFactory factory) : IClassFixture<RequestTimingApiFactory>
{
    private const string Showcase = "/api/v1/Story/community/showcase?pageSize=3";

    [Fact]
    public async Task Anonymous_request_is_logged_once_in_production_level()
    {
        using var client = StartClean();

        using var response = await client.GetAsync(Showcase);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = Assert.Single(await TimingsAsync(1));
        Assert.StartsWith("RequestTiming Method=GET Route=api/v1/Story/community/showcase Status=200 DurationMs=", message);
        Assert.DoesNotContain("pageSize", message);
    }

    [Fact]
    public async Task Cached_response_is_logged_too()
    {
        using var client = StartClean();

        using var first = await client.GetAsync(Showcase);
        using var second = await client.GetAsync(Showcase);

        Assert.Equal(2, (await TimingsAsync(2)).Length);
    }

    [Fact]
    public async Task Unauthorized_request_logs_final_status_and_route()
    {
        using var client = StartClean();

        using var response = await client.GetAsync("/api/v1/child/reading/stories");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Route=api/v1/child/reading/stories Status=401", Assert.Single(await TimingsAsync(1)));
    }

    [Fact]
    public async Task Business_error_logs_the_translated_status()
    {
        using var client = StartClean();

        using var response = await client.PostAsJsonAsync("/api/v1/Auth/login",
            new { email = "nobody@example.test", password = "Wrong@12345" });

        Assert.InRange((int)response.StatusCode, 400, 499);
        var message = Assert.Single(await TimingsAsync(1));
        Assert.Contains($"Status={(int)response.StatusCode} ", message);
        Assert.DoesNotContain("nobody", message);
    }

    [Fact]
    public void Other_information_logs_stay_hidden()
    {
        using var client = StartClean();

        factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Other").LogInformation("hidden");

        Assert.Empty(factory.Logs.Of("Other"));
    }

    [Fact]
    public async Task Can_be_disabled()
    {
        using var disabled = new DisabledRequestTimingApiFactory();
        using var client = disabled.CreateClient();

        using var response = await client.GetAsync(Showcase);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(disabled.Logs.Of("RequestTiming"));
    }

    private HttpClient StartClean()
    {
        var client = factory.CreateClient();
        factory.Logs.Clear();
        return client;
    }

    // Client có thể nhận phản hồi trước khi middleware ngoài cùng ghi xong log.
    private async Task<string[]> TimingsAsync(int expected)
    {
        for (var i = 0; i < 100 && factory.Logs.Of("RequestTiming").Length < expected; i++) await Task.Delay(50);
        return factory.Logs.Of("RequestTiming");
    }
}
