using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.AuthApiTests;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>API soạn truyện: chỉ chủ truyện vào được, và chỉ khi role còn quyền soạn truyện.</summary>
public sealed class StoryAuthoringPermissionApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<(UserAccount Owner, ChildProfile Child, Story Story)> FamilyStoryAsync()
    {
        var owner = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, owner.Id);
        return (owner, child, await ApiSeed.ParentStoryAsync(factory, owner.Id, child.Id, StoryStatus.ContentReview));
    }

    [Theory]
    [InlineData("review")]
    [InlineData("review/story")]
    [InlineData("review/validation")]
    public async Task Review_reads_are_limited_to_the_story_owner(string path)
    {
        var (owner, _, story) = await FamilyStoryAsync();
        var url = $"/api/v1/stories/{story.Id}/{path}";

        Assert.Equal(HttpStatusCode.OK, (await factory.ClientFor(owner).GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await factory.ClientForNewUserAsync(UserRole.User)).GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await factory.ClientForNewUserAsync(UserRole.ContentCreator)).GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Auto_publish_check_ignores_strangers_and_works_for_the_owner()
    {
        var (owner, child, story) = await FamilyStoryAsync();
        await factory.WithDbAsync(async db =>
        {
            var policy = await db.SafetyPolicies.SingleAsync(x => x.ChildProfileId == child.Id);
            policy.ParentalGateEnabled = false;
            policy.RequiredApprovalMode = ApprovalMode.AutoPublishOnThreshold;
            await db.SaveChangesAsync();
        });
        var ownerClient = factory.ClientFor(owner);
        var url = $"/api/v1/stories/{story.Id}/review/auto-publish-check";
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsync($"/api/v1/stories/{story.Id}/review/story/complete", null)).StatusCode);

        var stranger = await (await factory.ClientForNewUserAsync(UserRole.User)).PostAsync(url, null);

        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Equal(StoryStatus.ContentReview, await factory.WithDbAsync(db =>
            db.Stories.Where(x => x.Id == story.Id).Select(x => x.Status).SingleAsync()));
        Assert.False(await HasMediaJobAsync(story.Id));

        // Chủ truyện gọi thì tự duyệt chạy thật: dữ liệu trên đủ điều kiện, người lạ bị chặn không phải do thiếu điều kiện.
        var own = await ownerClient.PostAsync(url, null);
        Assert.True(own.StatusCode == HttpStatusCode.OK, await own.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Object, (await ReadJsonAsync(own)).GetProperty("data").ValueKind);
        Assert.True(await HasMediaJobAsync(story.Id));
    }

    private static string[] SharedUrls(int storyId) =>
    [
        $"/api/v1/stories/{storyId}/outline", $"/api/v1/stories/{storyId}/review/story",
        $"/api/v1/stories/{storyId}/generation/progress", $"/api/v1/stories/{storyId}/ai-budget"
    ];

    private static string AssistanceUrl(int storyId) => $"/api/v1/creator/stories/{storyId}/assistance-tasks";

    private async Task<(UserAccount Author, Story Story)> CreatorStoryAsync()
    {
        var author = await factory.AddUserAsync(UserRole.ContentCreator);
        return (author, await factory.WithDbAsync(async db =>
        {
            var story = new Story
            {
                AuthorUserId = author.Id, Scope = StoryScope.Creator, Source = StorySource.Ai,
                Status = StoryStatus.ContentReview, Title = "Mèo con", Language = "vi"
            };
            db.Stories.Add(story);
            await db.SaveChangesAsync();
            return story;
        }));
    }

    [Fact]
    public async Task Revoking_parent_story_author_blocks_the_owner()
    {
        var (owner, _, story) = await FamilyStoryAsync();
        await AssertBlockedOnlyWhileRevokedAsync(RoleCodes.User, Permissions.Parent.StoryAuthor,
            factory.ClientFor(owner), SharedUrls(story.Id));
    }

    [Fact]
    public async Task Revoking_creator_studio_blocks_the_author()
    {
        var (author, story) = await CreatorStoryAsync();
        await AssertBlockedOnlyWhileRevokedAsync(RoleCodes.ContentCreator, Permissions.Creator.Studio,
            factory.ClientFor(author), [.. SharedUrls(story.Id), AssistanceUrl(story.Id)]);
    }

    [Fact]
    public async Task Parent_cannot_open_creator_assistance()
    {
        var (_, story) = await CreatorStoryAsync();
        var parent = await factory.ClientForNewUserAsync(UserRole.User);

        Assert.Equal(HttpStatusCode.Forbidden, (await parent.GetAsync(AssistanceUrl(story.Id))).StatusCode);
    }

    private async Task AssertBlockedOnlyWhileRevokedAsync(string role, string permission, HttpClient client, string[] urls)
    {
        using (var scope = factory.Services.CreateScope())
            await new PermissionCatalogSeeder(scope.ServiceProvider.GetRequiredService<IUnitOfWork>()).SeedAsync(CancellationToken.None);
        var defaults = DefaultRolePermissions.Map[role].ToList();

        foreach (var url in urls) Assert.NotEqual(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        await SaveGrantsAsync(role, defaults.Where(code => code != permission));
        try
        {
            var open = new List<string>();
            foreach (var url in urls)
            {
                var status = (await client.GetAsync(url)).StatusCode;
                if (status != HttpStatusCode.Forbidden) open.Add($"{url}: {status}");
            }
            Assert.Empty(open);
        }
        finally
        {
            // Các test trong class dùng chung một database.
            await SaveGrantsAsync(role, defaults);
        }
        foreach (var url in urls) Assert.NotEqual(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
    }

    private async Task SaveGrantsAsync(string role, IEnumerable<string> codes)
    {
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var saved = await admin.PutAsJsonAsync($"/api/v1/admin/roles/{role}/permissions", new { permissionCodes = codes.ToList() });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    private Task<bool> HasMediaJobAsync(int storyId) => factory.WithDbAsync(db => db.Set<StoryGenerationJob>()
        .AnyAsync(job => job.StoryId == storyId && job.Operation == GenerationJobOperation.GenerateMediaPackage));
}
