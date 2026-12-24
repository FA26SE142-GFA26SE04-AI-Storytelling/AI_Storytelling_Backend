using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.ParentCommunitySeed;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class ParentCommunityStoriesApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string NotReady = "COMMUNITY_SHARE_SOURCE_NOT_READY";

    [Fact]
    public async Task Creates_private_draft_copy()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);

        var id = await ShareAsync(factory.ClientFor(parent), source.Id);

        await factory.WithDbAsync(async db =>
        {
            var share = await db.Stories.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal((StoryScope.Creator, StorySource.Manual, StoryStatus.Draft, StoryOutputMode.ReadingMediaOnly),
                (share.Scope, share.Source, share.Status, share.OutputMode));
            Assert.False(share.IsPublished);
            Assert.Null(share.ChildProfileId);
            Assert.Equal((source.Id, parent.Id, "reading"), (share.SourceStoryId!.Value, share.AuthorUserId, share.ExperienceMode));
            Assert.Equal((source.Title, Content, "vi", "6-8", 7, 2, source.Genre),
                (share.Title, share.Content, share.Language, share.AgeBand, share.TargetAge!.Value, share.ReadingLevel!.Value, share.Genre));
            var version = await db.StoryVersions.AsNoTracking().SingleAsync(x => x.StoryId == id);
            Assert.True(version.IsCurrent);
            Assert.Equal((parent.Id, Content, 1), (version.EditorUserId!.Value, version.Content, version.VersionNo));
            Assert.Equal(("Tôi tự viết", "Tôi giữ bản quyền"),
                (version.AuthoringMetadata.SourceDeclaration, version.AuthoringMetadata.RightsDeclaration));
        });
    }

    [Fact]
    public async Task Does_not_copy_private_or_media_data()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var source = await ApiSeed.ParentStoryAsync(factory, parent.Id, child.Id, StoryStatus.Ready);
        var before = await Snapshot(source.Id);

        var id = await ShareAsync(factory.ClientFor(parent), source.Id);

        await factory.WithDbAsync(async db =>
        {
            var share = await db.Stories.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("Truyện về chú ếch", share.Description);
            Assert.Null(share.CoverImageUrl);
            Assert.Null(share.WritingPurpose);
            Assert.Null(share.MoralLesson);
            Assert.Null((await db.StoryVersions.AsNoTracking().SingleAsync(x => x.StoryId == id)).Lesson);
            Assert.False(await db.Set<MediaAsset>().AnyAsync(x => x.StoryVersion!.StoryId == id));
        });
        Assert.Equal(before, await Snapshot(source.Id));

        Task<string> Snapshot(int storyId) => factory.WithDbAsync(async db =>
        {
            var story = await db.Stories.AsNoTracking().SingleAsync(x => x.Id == storyId);
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                story.Scope, story.Status, story.IsPublished, story.ChildProfileId, story.Title, story.Content,
                story.UpdatedAt, story.AuthoringRevisionToken, story.SourceStoryId
            });
        });
    }

    [Theory]
    [InlineData("other-owner", false)]
    [InlineData("creator-scope", false)]
    [InlineData("deleted", false)]
    [InlineData("other-child", false)]
    [InlineData("ai-not-ready", true)]
    [InlineData("rejected", true)]
    [InlineData("archived", true)]
    [InlineData("empty", true)]
    [InlineData("too-long", true)]
    public async Task Rejects_ineligible_source(string kind, bool conflict)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var stranger = await factory.AddUserAsync(UserRole.User);
        var strangerChild = await ApiSeed.ChildAsync(factory, stranger.Id);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var source = kind switch
        {
            "other-owner" => await EditorStoryAsync(factory, stranger.Id),
            "creator-scope" => await EditorStoryAsync(factory, parent.Id, x => x.Scope = StoryScope.Creator),
            "deleted" => await EditorStoryAsync(factory, parent.Id, x => x.IsDeleted = true),
            "other-child" => await ApiSeed.ParentStoryAsync(factory, parent.Id, strangerChild.Id, StoryStatus.Ready),
            "ai-not-ready" => await ApiSeed.ParentStoryAsync(factory, parent.Id, child.Id, StoryStatus.ContentReview),
            "rejected" => await EditorStoryAsync(factory, parent.Id, x => x.Status = StoryStatus.Rejected),
            "archived" => await EditorStoryAsync(factory, parent.Id, x => x.ArchivedAt = DateTime.UtcNow),
            "empty" => await EditorStoryAsync(factory, parent.Id, content: "  "),
            _ => await EditorStoryAsync(factory, parent.Id, content: new string('a', 200_001))
        };

        using var response = await factory.ClientFor(parent).PostAsJsonAsync(Url, Body(source.Id));

        await AssertErrorAsync(response, conflict ? HttpStatusCode.Conflict : HttpStatusCode.NotFound, conflict ? NotReady : null);
        Assert.False(await factory.WithDbAsync(db => db.Stories.AnyAsync(x => x.SourceStoryId == source.Id)));
    }

    [Fact]
    public async Task Second_share_returns_existing_id_even_when_trashed()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);
        var id = await ShareAsync(client, source.Id);

        using var second = await client.PostAsJsonAsync(Url, Body(source.Id));
        await AssertErrorAsync(second, HttpStatusCode.Conflict, "COMMUNITY_SHARE_EXISTS");

        using var trash = await client.PostAsync($"/api/v1/creator/stories/{id}/trash", null);
        Assert.Equal(HttpStatusCode.OK, trash.StatusCode);
        using var third = await client.PostAsJsonAsync(Url, Body(source.Id));
        await AssertErrorAsync(third, HttpStatusCode.Conflict, "COMMUNITY_SHARE_EXISTS");

        var items = (await DataAsync(await client.GetAsync($"{Url}?sourceStoryId={source.Id}"))).GetProperty("items");
        Assert.Equal(id, Assert.Single(items.EnumerateArray()).GetProperty("storyId").GetInt32());
        Assert.True(items[0].GetProperty("isTrashed").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Locked_share_blocks_new_copy(bool workspaceRemoved)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);
        var id = await ShareAsync(client, source.Id);
        await factory.WithDbAsync(db => db.Stories.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ArchivedAt, DateTime.UtcNow)
            .SetProperty(x => x.WorkspaceRemovedAt, workspaceRemoved ? DateTime.UtcNow : (DateTime?)null)));

        using var response = await client.PostAsJsonAsync(Url, Body(source.Id));

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "COMMUNITY_SHARE_LOCKED");
    }

    [Fact]
    public async Task Replay_returns_same_share_and_rejects_changed_body()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);
        using var first = await client.PostAsJsonAsync(Url, Body(source.Id, "op-1"));
        using var again = await client.PostAsJsonAsync(Url, Body(source.Id, "op-1"));
        Assert.Equal((await DataAsync(first, HttpStatusCode.Created)).GetProperty("storyId").GetInt32(),
            (await DataAsync(again, HttpStatusCode.Created)).GetProperty("storyId").GetInt32());

        using var changed = await client.PostAsJsonAsync(Url, Body(source.Id, "op-1", "Mô tả khác"));
        await AssertErrorAsync(changed, HttpStatusCode.Conflict);
        Assert.Equal(1, await factory.WithDbAsync(db => db.Stories.CountAsync(x => x.SourceStoryId == source.Id)));
    }

    [Fact]
    public async Task Contact_info_in_description_is_rejected()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);
        using var response = await factory.ClientFor(parent).PostAsJsonAsync(Url, Body(source.Id, description: "Gọi 0912345678"));
        await AssertErrorAsync(response, HttpStatusCode.Conflict, "PERSONAL_INFO_BLOCKED");
        Assert.False(await factory.WithDbAsync(db => db.Stories.AnyAsync(x => x.SourceStoryId == source.Id)));
    }

    [Theory]
    [InlineData("", "Tự viết", "Của tôi", "op")]
    [InlineData("Mô tả", "", "Của tôi", "op")]
    [InlineData("Mô tả", "Tự viết", " ", "op")]
    [InlineData("Mô tả", "Tự viết", "Của tôi", "")]
    public async Task Missing_fields_are_400(string description, string sourceText, string rights, string operationId)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);
        using var response = await factory.ClientFor(parent).PostAsJsonAsync(Url, new
        {
            sourceStoryId = source.Id, operationId, description, sourceDeclaration = sourceText, rightsDeclaration = rights
        });
        await AssertErrorAsync(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Description_can_be_fixed_before_submission()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        var id = await ShareAsync(client, (await EditorStoryAsync(factory, parent.Id)).Id);
        await factory.WithDbAsync(db => db.Stories.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "Gọi 0912345678")));

        using var contact = await client.PutAsJsonAsync($"{Url}/{id}/description", new { description = "Viết cho a@b.vn" });
        await AssertErrorAsync(contact, HttpStatusCode.Conflict, "PERSONAL_INFO_BLOCKED");
        foreach (var bad in new[] { " ", new string('a', 1001) })
        {
            using var invalid = await client.PutAsJsonAsync($"{Url}/{id}/description", new { description = bad });
            await AssertErrorAsync(invalid, HttpStatusCode.BadRequest);
        }

        await DataAsync(await client.PutAsJsonAsync($"{Url}/{id}/description", new { description = "  Chú ếch ngắm trăng  " }));

        Assert.Equal("Chú ếch ngắm trăng", await factory.WithDbAsync(db => db.Stories.Where(x => x.Id == id).Select(x => x.Description).SingleAsync()));
        Assert.False((await DataAsync(await client.GetAsync($"{Url}/{id}/personal-info"))).GetProperty("hasContactInfo").GetBoolean());
    }

    [Theory]
    [InlineData("other", HttpStatusCode.NotFound)]
    [InlineData("family", HttpStatusCode.NotFound)]
    [InlineData("published", HttpStatusCode.Conflict)]
    [InlineData("pending", HttpStatusCode.Conflict)]
    [InlineData("trashed", HttpStatusCode.Conflict)]
    [InlineData("locked", HttpStatusCode.Conflict)]
    public async Task Description_is_read_only_when_the_share_cannot_change(string state, HttpStatusCode expected)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        var source = await EditorStoryAsync(factory, parent.Id);
        var id = await ShareAsync(client, source.Id);
        await factory.WithDbAsync(async db =>
        {
            var story = await db.Stories.SingleAsync(x => x.Id == id);
            if (state == "published") story.IsPublished = true;
            else if (state == "trashed") story.TrashedAt = DateTime.UtcNow;
            else if (state == "locked") { story.ArchivedAt = DateTime.UtcNow; }
            else if (state == "pending")
                db.Add(new ModerationItem { ItemType = ModerationItemType.PublicStoryReview, StoryId = id, Status = ModerationItemStatus.Pending, CreatedByUserId = parent.Id });
        });
        var caller = state == "other" ? await factory.ClientForNewUserAsync(UserRole.User) : client;

        using var response = await caller.PutAsJsonAsync($"{Url}/{(state == "family" ? source.Id : id)}/description", new { description = "Mới" });

        await AssertErrorAsync(response, expected);
    }

    [Fact]
    public async Task Personal_info_lists_child_and_parent_names()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        await factory.WithDbAsync(db => db.Users.Where(x => x.Id == parent.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.FullName, "Trần Thị Hoa")));
        await ApiSeed.ChildAsync(factory, parent.Id);
        var source = await EditorStoryAsync(factory, parent.Id, content: "Bé Mây ngắm trăng cùng mẹ Trần Thị Hoa.");
        var client = factory.ClientFor(parent);
        var id = await ShareAsync(client, source.Id);

        var data = await DataAsync(await client.GetAsync($"{Url}/{id}/personal-info"));

        Assert.False(data.GetProperty("hasContactInfo").GetBoolean());
        Assert.Equal(["Bé Mây", "Trần Thị Hoa"],
            data.GetProperty("warnings").EnumerateArray().Select(x => x.GetProperty("text").GetString()!).ToArray());
        using var other = await (await factory.ClientForNewUserAsync(UserRole.User)).GetAsync($"{Url}/{id}/personal-info");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task Lists_only_own_shares()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var other = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        var id = await ShareAsync(client, (await EditorStoryAsync(factory, parent.Id)).Id);
        await ShareAsync(factory.ClientFor(other), (await EditorStoryAsync(factory, other.Id)).Id);

        var data = await DataAsync(await client.GetAsync(Url));

        Assert.Equal(1, data.GetProperty("totalCount").GetInt32());
        Assert.Equal(id, data.GetProperty("items")[0].GetProperty("storyId").GetInt32());
    }

    [Fact]
    public async Task Source_edited_or_deleted_keeps_share()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var source = await EditorStoryAsync(factory, parent.Id);
        var id = await ShareAsync(factory.ClientFor(parent), source.Id);
        await factory.WithDbAsync(async db =>
        {
            await db.StoryVersions.Where(x => x.StoryId == source.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, "Đã sửa"));
            Assert.Equal(Content, (await db.StoryVersions.AsNoTracking().SingleAsync(x => x.StoryId == id)).Content);
        });
        await factory.WithDbAsync(async db =>
        {
            db.StoryVersions.RemoveRange(db.StoryVersions.Where(x => x.StoryId == source.Id));
            await db.SaveChangesAsync();
            db.Stories.Remove(await db.Stories.SingleAsync(x => x.Id == source.Id));
        });
        var share = await factory.WithDbAsync(db => db.Stories.AsNoTracking().SingleAsync(x => x.Id == id));
        Assert.Null(share.SourceStoryId);
        Assert.Equal(Content, share.Content);
    }

    [Theory]
    [InlineData(UserRole.ContentCreator)]
    [InlineData(UserRole.Moderator)]
    public async Task Other_roles_are_forbidden(UserRole role)
    {
        using var response = await (await factory.ClientForNewUserAsync(role)).GetAsync(Url);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
