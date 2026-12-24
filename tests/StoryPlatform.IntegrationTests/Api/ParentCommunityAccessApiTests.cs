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

/// <summary>Phụ huynh chỉ quản lý được bản chia sẻ của mình, không có quyền studio của Creator.</summary>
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
    public async Task Parent_cannot_call_closed_creator_endpoints(string method, string template)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var share = await ShareAsync(parent.Id);
        using var request = new HttpRequestMessage(new HttpMethod(method), string.Format(template, share.Id));
        if (method == "POST") request.Content = JsonContent.Create(new { });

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

    [Fact]
    public async Task Parent_can_only_manage_own_creator_scope_story()
    {
        var owner = await factory.AddUserAsync(UserRole.User);
        var share = await ShareAsync(owner.Id);
        var mine = factory.ClientFor(owner);
        var other = await factory.ClientForNewUserAsync(UserRole.User);
        string[] reads = [$"{Url}/{share.Id}", $"{Url}/{share.Id}/publication", $"{Url}/{share.Id}/content/versions", $"{Url}/{share.Id}/history"];

        foreach (var url in reads)
        {
            using var ok = await mine.GetAsync(url);
            Assert.True(ok.StatusCode == HttpStatusCode.OK, $"{url}: {await ok.Content.ReadAsStringAsync()}");
            using var denied = await other.GetAsync(url);
            Assert.True(denied.StatusCode == HttpStatusCode.NotFound, $"{url}: {(int)denied.StatusCode}");
        }

        var versionId = await factory.WithDbAsync(db => db.StoryVersions.Where(x => x.StoryId == share.Id).Select(x => x.Id).SingleAsync());
        using var save = await other.PostAsJsonAsync($"{Url}/{share.Id}/manual/versions",
            new { operationId = "op-x", revisionToken = "x", baseVersionId = versionId, title = "Đổi", content = "Đổi" });
        using var revision = await other.PostAsJsonAsync($"{Url}/{share.Id}/revisions", new { sourceVersionId = versionId });
        using var trash = await other.PostAsync($"{Url}/{share.Id}/trash", null);
        Assert.All([save, revision, trash], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));

        using var trashed = await mine.PostAsync($"{Url}/{share.Id}/trash", null);
        Assert.True(trashed.StatusCode == HttpStatusCode.OK, await trashed.Content.ReadAsStringAsync());
    }
}
