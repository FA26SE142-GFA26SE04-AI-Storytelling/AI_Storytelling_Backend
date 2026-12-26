using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Phụ huynh không còn chia sẻ truyện: API chia sẻ đã mất và mọi API của Creator đều đóng, kể cả với bản chia sẻ cũ.</summary>
public sealed class ParentCommunityAccessApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Url = "/api/v1/creator/stories";

    private Task<Story> ShareAsync(int parentId) => factory.WithDbAsync(async db =>
    {
        var story = new Story
        {
            AuthorUserId = parentId, Scope = StoryScope.Creator, Source = StorySource.Manual, Status = StoryStatus.Draft,
            OutputMode = StoryOutputMode.ReadingMediaOnly, ExperienceMode = "reading", Title = "Chú ếch", Language = "vi", ReadingLevel = 2
        };
        db.Stories.Add(story);
        await db.SaveChangesAsync();
        var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = "Chú ếch", Content = "Ếch con ngắm trăng." };
        version.AuthoringMetadata.StoryId = story.Id;
        db.StoryVersions.Add(version);
        await db.SaveChangesAsync();
        return story;
    });

    [Theory]
    [InlineData("POST", Url + "/manual")]
    [InlineData("GET", Url)]
    [InlineData("POST", Url + "/{0}/imports/preview")]
    [InlineData("POST", Url + "/{0}/imports/confirm")]
    [InlineData("POST", Url + "/{0}/manual/learning/quiz/generate")]
    [InlineData("POST", Url + "/{0}/findings/1/ai-suggestions")]
    [InlineData("POST", "/api/v1/PublicStorySubmission/submit")]
    [InlineData("POST", "/api/v1/PublicStorySubmission/1/withdraw")]
    [InlineData("GET", Url + "/{0}")]
    [InlineData("GET", Url + "/{0}/history")]
    [InlineData("GET", Url + "/{0}/history/compare?from=1&to=2")]
    [InlineData("POST", Url + "/{0}/manual/confirm-content")]
    [InlineData("POST", Url + "/{0}/manual/versions")]
    [InlineData("GET", Url + "/{0}/content/versions")]
    [InlineData("GET", Url + "/{0}/content/versions/1")]
    [InlineData("POST", Url + "/{0}/content/restore")]
    [InlineData("POST", Url + "/{0}/media/illustration-beats/1/generate")]
    [InlineData("POST", Url + "/{0}/media/segments/1/generate")]
    [InlineData("GET", Url + "/{0}/publication")]
    [InlineData("GET", Url + "/{0}/findings")]
    [InlineData("PUT", Url + "/{0}/findings/1/response")]
    [InlineData("POST", Url + "/{0}/removal-requests")]
    [InlineData("POST", Url + "/{0}/revisions")]
    [InlineData("GET", "/api/v1/creator/content-reports")]
    [InlineData("GET", Url + "/trash")]
    [InlineData("POST", Url + "/{0}/trash")]
    [InlineData("DELETE", Url + "/trash/{0}")]
    [InlineData("POST", Url + "/{0}/restore")]
    [InlineData("GET", "/api/v1/CreatorStatistics/reading?periodStart=2026-11-01&periodEnd=2026-11-30")]
    [InlineData("GET", "/api/v1/CreatorStatistics/revenue?periodStart=2026-11-01&periodEnd=2026-11-30")]
    public async Task Parent_cannot_call_closed_creator_endpoints(string method, string template)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var share = await ShareAsync(parent.Id);
        using var request = new HttpRequestMessage(new HttpMethod(method), string.Format(template, share.Id));
        if (method is "POST" or "PUT") request.Content = JsonContent.Create(new { });

        using var response = await factory.ClientFor(parent).SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Service_rejects_parent_creating_creator_draft()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICreatorAuthoringService>();

        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateDraftAsync(parent.Id,
            new CreateCreatorDraftRequest { OperationId = "op-1", Title = "Thử" }));

        Assert.False(await factory.WithDbAsync(db => db.Stories.AnyAsync(x => x.AuthorUserId == parent.Id)));
    }

    [Theory]
    [InlineData("GET", "/api/v1/parent/community-stories")]
    [InlineData("POST", "/api/v1/parent/community-stories")]
    [InlineData("GET", "/api/v1/parent/community-stories/quota")]
    [InlineData("GET", "/api/v1/parent/income-enrollment")]
    [InlineData("GET", "/api/v1/admin/parent-income-applications")]
    public async Task Sharing_and_income_enrollment_api_is_gone(string method, string url)
    {
        foreach (var role in new[] { UserRole.User, UserRole.Administrator })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            if (method == "POST") request.Content = JsonContent.Create(new { });
            using var response = await (await factory.ClientForNewUserAsync(role)).SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Child_token_cannot_open_payout()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var client = await ParentCommunitySeed.ChildClientAsync(factory, child.Id, parent.Id);

        using var response = await client.GetAsync("/api/v1/creator-payouts/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
