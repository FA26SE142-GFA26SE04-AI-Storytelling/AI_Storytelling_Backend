using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Opt-in browser fixture. The synthetic account and workers exist only inside the loopback test host.</summary>
public sealed class FamilyAiBrowserFixture : IStartupFilter
{
    public string FrontendOrigin => "http://127.0.0.1:55440";
    public object? Session { get; set; }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, following) =>
        {
            var path = context.Request.Path;
            if (!path.StartsWithSegments("/__family-fixture")) { await following(); return; }
            if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
            { context.Response.StatusCode = 404; return; }

            if (path == "/__family-fixture/session" && HttpMethods.IsGet(context.Request.Method) &&
                context.Request.Headers.Origin.ToString() == FrontendOrigin && Session is not null)
            {
                context.Response.Headers.AccessControlAllowOrigin = FrontendOrigin;
                context.Response.Headers.CacheControl = "no-store";
                await context.Response.WriteAsJsonAsync(Session);
                return;
            }
            if (path == "/__family-fixture/tick" && HttpMethods.IsPost(context.Request.Method) && !context.Request.Headers.ContainsKey("Origin"))
            {
                var services = context.RequestServices;
                var ct = context.RequestAborted;
                if (await services.GetRequiredService<IOutlineJobProcessor>().ProcessNextAsync(ct)) await context.Response.WriteAsync("outline", ct);
                else if (await services.GetRequiredService<IContentGenerationJobProcessor>().ProcessNextAsync(ct)) await context.Response.WriteAsync("content", ct);
                else if (await services.GetRequiredService<ParentStoryPackageProcessor>().ProcessNextAsync(ct)) await context.Response.WriteAsync("package", ct);
                else await context.Response.WriteAsync("idle", ct);
                return;
            }
            context.Response.StatusCode = 404;
        });
        next(app);
    };
}

public sealed class FamilyAiEdgeFixtureFact : FactAttribute
{
    public FamilyAiEdgeFixtureFact()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TALETALE_FAMILY_EDGE_RUN_DIRECTORY")))
            Skip = "Explicit loopback Edge fixture only.";
    }
}

public sealed class ParentFamilyAiEdgeHost
{
    [FamilyAiEdgeFixtureFact]
    public async Task Start_loopback_browser_fixture()
    {
        var directory = Environment.GetEnvironmentVariable("TALETALE_FAMILY_EDGE_RUN_DIRECTORY")!;
        var browser = new FamilyAiBrowserFixture();
        using var factory = new ParentPackagesApiFactory { BrowserFixture = browser };
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 55439));
        var parent = await factory.AddUserAsync(UserRole.User, "family_edge_fixture");
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var children = await ParentFamilyAiStoryApiTests.SeedAudienceAsync(factory, parent.Id, admin.Id);
        using var client = factory.ClientFor(parent);
        var storyId = await ParentFamilyAiStoryApiTests.ExerciseFamilyAsync(factory, client, parent.Id, children,
            Console.WriteLine, stopBeforeDelivery: true);
        using var login = await client.PostAsJsonAsync("/api/v1/Auth/login", new { identifier = parent.Username, password = ApiFactory.Password });
        login.EnsureSuccessStatusCode();
        var auth = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        browser.Session = new { storyId, accessToken = auth.GetProperty("accessToken").GetString(),
            refreshToken = auth.GetProperty("refreshToken").GetString(), user = auth.GetProperty("user") };
        await File.WriteAllTextAsync(Path.Combine(directory, "ready"), "http://127.0.0.1:55439");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(35));
        while (!File.Exists(Path.Combine(directory, "stop"))) await Task.Delay(250, deadline.Token);
    }
}
