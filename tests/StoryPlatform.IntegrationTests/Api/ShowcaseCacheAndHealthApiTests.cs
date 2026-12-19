using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

// Spec: docs/superpowers/specs/2026-12-18-showcase-cache-and-liveness-health-design.md

/// <summary>Showcase dùng IStoryService giả đếm số lần gọi; có hai origin CORS như prod.</summary>
public sealed class ShowcaseApiFactory : ApiFactory
{
    public const string ApexOrigin = "https://taletale.site";
    public int ShowcaseLoads => _counter.Value;
    private readonly CallCounter _counter = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Cors:AllowedOrigins:1", ApexOrigin);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll(d => d.ServiceType == typeof(IStoryService));
            services.AddScoped(_ => CountingStoryService.Create(_counter));
        });
    }

    public sealed class CallCounter
    {
        public int Value;
    }

    /// <summary>Chỉ cài <c>GetPublishedCreatorStoriesAsync</c>; hàm khác ném lỗi để lộ ra nếu bị gọi nhầm.</summary>
    public class CountingStoryService : DispatchProxy
    {
        public CallCounter Counter { get; set; } = new();

        public static IStoryService Create(CallCounter counter)
        {
            var proxy = DispatchProxy.Create<IStoryService, CountingStoryService>();
            ((CountingStoryService)(object)proxy).Counter = counter;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IStoryService.GetPublishedCreatorStoriesAsync))
                throw new NotSupportedException(targetMethod?.Name);
            Interlocked.Increment(ref Counter.Value);
            var filter = (StoryFilterRequestDto)args![0]!;
            var items = Enumerable.Range(1, filter.PageSize)
                .Select(i => new CommunityStoryDto { Id = i, Title = $"Truyện {i}", AgeBand = "6-8" })
                .ToList();
            return Task.FromResult(new PagedResult<CommunityStoryDto>
            {
                Items = items, PageIndex = 1, PageSize = filter.PageSize, TotalCount = items.Count
            });
        }
    }
}

public sealed class CommunityShowcaseOutputCacheTests
{
    private const string Url = "/api/v1/Story/community/showcase?pageSize=";

    private static HttpRequestMessage Get(int pageSize, string? origin = ApiFactory.AllowedOrigin, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Url + pageSize);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return request;
    }

    [Fact]
    public async Task Repeated_anonymous_call_is_served_from_cache()
    {
        using var factory = new ShowcaseApiFactory();
        var client = factory.CreateClient();

        var first = await client.SendAsync(Get(12));
        var second = await client.SendAsync(Get(12));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, factory.ShowcaseLoads);
    }

    [Fact]
    public async Task Different_page_size_gets_its_own_entry()
    {
        using var factory = new ShowcaseApiFactory();
        var client = factory.CreateClient();

        await client.SendAsync(Get(12));
        await client.SendAsync(Get(6));

        Assert.Equal(2, factory.ShowcaseLoads);
    }

    [Fact]
    public async Task Cors_header_matches_the_current_origin()
    {
        using var factory = new ShowcaseApiFactory();
        var client = factory.CreateClient();

        var www = await client.SendAsync(Get(12, ApiFactory.AllowedOrigin));
        var apex = await client.SendAsync(Get(12, ShowcaseApiFactory.ApexOrigin));

        Assert.Equal(ApiFactory.AllowedOrigin, CorsApiTests.Header(www, "Access-Control-Allow-Origin"));
        Assert.Equal(ShowcaseApiFactory.ApexOrigin, CorsApiTests.Header(apex, "Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Disallowed_origin_never_gets_a_cached_cors_header()
    {
        using var factory = new ShowcaseApiFactory();
        var client = factory.CreateClient();

        await client.SendAsync(Get(12, ApiFactory.AllowedOrigin));
        var evil = await client.SendAsync(Get(12, "https://evil.example"));

        Assert.Equal(HttpStatusCode.OK, evil.StatusCode);
        Assert.Null(CorsApiTests.Header(evil, "Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Requests_with_a_token_are_never_cached()
    {
        using var factory = new ShowcaseApiFactory();
        var user = await factory.AddUserAsync(UserRole.User);
        var token = factory.ClientFor(user).DefaultRequestHeaders.Authorization!.Parameter;
        var client = factory.CreateClient();

        await client.SendAsync(Get(12, bearer: token));
        await client.SendAsync(Get(12, bearer: token));

        Assert.Equal(2, factory.ShowcaseLoads);
    }
}

/// <summary>Factory có hai health check giả thay cho check media thật (không gọi mạng trong test).</summary>
public sealed class HealthCheckApiFactory : ApiFactory
{
    public int LivenessProbeRuns;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<HealthCheckServiceOptions>(options =>
            {
                foreach (var registration in options.Registrations.Where(r => r.Name == "media_services").ToList())
                    options.Registrations.Remove(registration);
            });
            services.AddHealthChecks()
                .AddCheck("probe", () =>
                {
                    Interlocked.Increment(ref LivenessProbeRuns);
                    throw new InvalidOperationException("must not run for /health");
                })
                .AddCheck("ready_probe", () => HealthCheckResult.Degraded("media down"), tags: ["ready"]);
        });
    }
}

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Health_is_liveness_only_and_runs_no_checks()
    {
        using var factory = new HealthCheckApiFactory();

        var response = await factory.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, factory.LivenessProbeRuns);
    }

    [Fact]
    public async Task Healthz_still_reports_degraded_ready_checks_as_503()
    {
        using var factory = new HealthCheckApiFactory();

        var response = await factory.CreateClient().GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
