using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.ParentCommunitySeed;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Phụ huynh không còn chia sẻ truyện: yêu cầu duyệt cũ còn sót cũng không đưa được truyện lên thư viện.</summary>
public sealed class ParentCommunityModerationApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    /// <summary>Bốn nơi truyện công khai lộ ra: thư viện, gợi ý cho bé, danh sách của bé, mở trực tiếp bằng id.</summary>
    private async Task AssertVisibleAsync(int storyId, bool expected, int? categoryId = null)
    {
        var family = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, family.Id);
        categoryId ??= await factory.WithDbAsync(db => db.Set<StoryCategory>().Where(x => x.StoryId == storyId)
            .Select(x => (int?)x.ContentCategoryId).FirstOrDefaultAsync());
        if (categoryId is int topic)
            await factory.WithDbAsync(async db => db.Add(new LearningProfileTopic
            {
                LearningProfileId = await db.LearningProfiles.Where(x => x.ChildProfileId == child.Id).Select(x => x.Id).SingleAsync(),
                Topic = await db.Set<ContentCategory>().Where(x => x.Id == topic).Select(x => x.DisplayName).SingleAsync(),
                Relation = TopicRelation.FavoriteTopic
            }));
        var client = factory.ClientFor(family);
        // orderBy lạ chỉ để đổi khóa cache 1 phút của thư viện.
        var library = await DataAsync(await client.GetAsync($"/api/v1/Story/community?pageSize=100&isDescending=true&orderBy={Guid.NewGuid():N}"));
        var recommended = (await DataAsync(await client.GetAsync($"/api/v1/Story/community/recommended?childProfileId={child.Id}&pageSize=100"))).GetProperty("stories");
        var childList = await DataAsync(await (await ChildClientAsync(factory, child.Id, family.Id)).GetAsync("/api/v1/child/reading/stories?source=library&pageSize=50"));
        using var direct = await client.GetAsync($"/api/v1/Story/community/{storyId}/media");

        Assert.Equal((expected, expected, expected, expected ? HttpStatusCode.OK : HttpStatusCode.NotFound),
            (Has(library, "id"), Has(recommended, "id"), Has(childList, "storyId"), direct.StatusCode));

        bool Has(System.Text.Json.JsonElement page, string key) =>
            page.GetProperty("items").EnumerateArray().Any(x => x.GetProperty(key).GetInt32() == storyId);
    }

    [Fact]
    public async Task Moderator_cannot_approve_a_parent_share()
    {
        var (storyId, itemId, categoryId) = await ReviewAsync();
        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        await ClaimAndViewAsync(factory, moderator, itemId);

        using var response = await ApproveAsync(moderator, itemId);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "AUTHOR_CANNOT_PUBLISH");
        Assert.Equal(ModerationItemStatus.Claimed, await factory.WithDbAsync(db =>
            db.ModerationItems.Where(x => x.Id == itemId).Select(x => x.Status).SingleAsync()));
        await AssertVisibleAsync(storyId, false, categoryId);
    }

    [Theory]
    [InlineData("reject", ModerationItemStatus.Rejected)]
    [InlineData("request-changes", ModerationItemStatus.ChangesRequested)]
    public async Task Moderator_can_still_close_a_parent_share_review(string action, ModerationItemStatus expected)
    {
        var (storyId, itemId, categoryId) = await ReviewAsync();
        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        await ClaimAndViewAsync(factory, moderator, itemId);

        await DataAsync(await moderator.PostAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/{action}", new
        {
            readingMediaOnlyVerified = true, reason = "Không phù hợp", rejectionReasons = new[] { "education_message" },
            generalNote = "Sửa mô tả", parts = new[] { new { partType = "metadata", note = "Rõ hơn" } }
        }));

        Assert.Equal(expected, await factory.WithDbAsync(db =>
            db.ModerationItems.Where(x => x.Id == itemId).Select(x => x.Status).SingleAsync()));
        await AssertVisibleAsync(storyId, false, categoryId);
    }

    [Fact]
    public async Task Creator_name_is_still_shown()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        await factory.WithDbAsync(async db => db.Add(new Story
        {
            AuthorUserId = creator.Id, Title = "Của creator", Scope = StoryScope.Creator, Source = StorySource.Manual,
            Status = StoryStatus.Ready, IsPublished = true, Language = "vi", AgeBand = "6-8"
        }));
        var data = await DataAsync(await (await factory.ClientForNewUserAsync(UserRole.User)).GetAsync($"/api/v1/Story/community?authorUserId={creator.Id}"));
        Assert.Equal(creator.FullName, data.GetProperty("items")[0].GetProperty("authorName").GetString());
    }

    [Fact]
    public async Task Old_publish_endpoint_does_not_expose_source()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var source = await ApiSeed.ParentStoryAsync(factory, parent.Id, child.Id, StoryStatus.Ready);
        var categoryId = await CategoryAsync(factory);
        await factory.WithDbAsync(async db => { db.Add(new StoryCategory { StoryId = source.Id, ContentCategoryId = categoryId, Source = TagSource.Creator }); await Task.CompletedTask; });

        using var publish = await factory.ClientFor(parent).PatchAsync($"/api/v1/Story/{source.Id}/publish", null);

        Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        await AssertVisibleAsync(source.Id, false, categoryId);
    }

    private async Task<(int StoryId, int ItemId, int CategoryId)> ReviewAsync()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var storyId = await ShareAsync(factory, parent.Id);
        var versionId = await MakeReadyAsync(factory, storyId);
        var categoryId = await CategoryAsync(factory);
        return (storyId, await PendingReviewAsync(factory, parent.Id, storyId, versionId, categoryId), categoryId);
    }
}
