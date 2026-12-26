using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.ParentCommunitySeed;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Quy tắc của người dùng: truyện phụ huynh chỉ lên thư viện sau khi moderator bấm duyệt.</summary>
public sealed class ParentCommunityModerationApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private sealed record Share(UserAccount Parent, HttpClient Client, int SourceId, int Id, int VersionId, int CategoryId);

    private async Task<Share> ReadyShareAsync(string content = Content)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        var source = await EditorStoryAsync(factory, parent.Id, content: content);
        var id = await ShareAsync(client, source.Id);
        return new Share(parent, client, source.Id, id, await MakeReadyAsync(factory, id), await CategoryAsync(factory));
    }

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
    public async Task Requires_consent()
    {
        var share = await ReadyShareAsync();
        using var response = await SubmitAsync(share.Client, share.Id, share.VersionId, share.CategoryId, consent: false);
        await AssertErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.False(await factory.WithDbAsync(db => db.ModerationItems.AnyAsync(x => x.StoryId == share.Id)));
    }

    [Theory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("content")]
    public async Task Contact_info_blocks_submission(string field)
    {
        var share = await ReadyShareAsync();
        await factory.WithDbAsync(async db =>
        {
            var story = await db.Stories.SingleAsync(x => x.Id == share.Id);
            var version = await db.StoryVersions.SingleAsync(x => x.Id == share.VersionId);
            if (field == "title") version.Title = "Gọi 0912345678";
            else if (field == "description") story.Description = "Gọi 0912345678";
            else version.Content += " Viết thư cho a@b.vn.";
        });
        using var response = await SubmitAsync(share.Client, share.Id, share.VersionId, share.CategoryId, acknowledge: true);
        await AssertErrorAsync(response, HttpStatusCode.Conflict, "PERSONAL_INFO_BLOCKED");
    }

    [Fact]
    public async Task Names_need_acknowledgement_and_audit_hides_them()
    {
        var share = await ReadyShareAsync("Bé Mây ngắm trăng tròn.");
        await ApiSeed.ChildAsync(factory, share.Parent.Id);

        using var blocked = await SubmitAsync(share.Client, share.Id, share.VersionId, share.CategoryId);
        await AssertErrorAsync(blocked, HttpStatusCode.Conflict, "PERSONAL_INFO_ACKNOWLEDGEMENT_REQUIRED");
        using var accepted = await SubmitAsync(share.Client, share.Id, share.VersionId, share.CategoryId, acknowledge: true);
        await DataAsync(accepted);

        var audits = await factory.WithDbAsync(db => db.AuditLogs.AsNoTracking().Where(x => x.ActorUserId == share.Parent.Id)
            .Select(x => x.AfterState).ToListAsync());
        Assert.Contains(audits, x => x!.Contains("\"consentToPublish\":true") && x.Contains("\"personalInfoWarningCount\":1"));
        Assert.DoesNotContain(audits, x => System.Text.RegularExpressions.Regex.Unescape(x ?? "").Contains("Bé Mây"));
    }

    [Fact]
    public async Task Creates_normal_priority_review_item_and_notifies_moderator()
    {
        var moderator = await factory.AddUserAsync(UserRole.Moderator);
        var share = await ReadyShareAsync();
        await factory.WithDbAsync(db => db.Users.Where(x => x.Id == share.Parent.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatorTier, CreatorTier.Partner)));

        var itemId = await SubmitOkAsync(share.Client, share.Id, share.VersionId, share.CategoryId);

        await factory.WithDbAsync(async db =>
        {
            var item = await db.ModerationItems.AsNoTracking().SingleAsync(x => x.Id == itemId);
            Assert.Equal((ModerationItemType.PublicStoryReview, ModerationItemStatus.Pending, share.Parent.Id),
                (item.ItemType, item.Status, item.CreatedByUserId));
            Assert.Equal(ModerationQueuePolicy.GetPriority(ModerationItemType.PublicStoryReview, false, false), item.Priority);
            Assert.True(await db.Set<Notification>().AnyAsync(x => x.RecipientUserId == moderator.Id && x.Type == NotificationType.PublicStoryReviewRequested));
        });
    }

    [Fact]
    public async Task Each_submit_path_accepts_only_its_own_role()
    {
        var share = await ReadyShareAsync();
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IPublicStorySubmissionService>();
        var request = new SubmitPublicStoryRequestDto { StoryId = share.Id, StoryVersionId = share.VersionId, ContentCategoryIds = [share.CategoryId] };

        await Assert.ThrowsAsync<ForbiddenException>(() => service.SubmitAsync(share.Parent.Id, request));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.SubmitForEventAsync(share.Parent.Id, request, true, 1));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.SubmitForParentAsync(creator.Id, request, new(true, true)));
    }

    [Fact]
    public async Task Other_parent_cannot_submit_or_withdraw()
    {
        var share = await ReadyShareAsync();
        var other = await factory.ClientForNewUserAsync(UserRole.User);
        using var submit = await SubmitAsync(other, share.Id, share.VersionId, share.CategoryId);
        Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);
        var itemId = await SubmitOkAsync(share.Client, share.Id, share.VersionId, share.CategoryId);
        using var withdraw = await other.PostAsync($"/api/v1/PublicStorySubmission/{itemId}/withdraw", null);
        Assert.Equal(HttpStatusCode.Forbidden, withdraw.StatusCode);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("Pending")]
    [InlineData("Claimed")]
    [InlineData("ChangesRequested")]
    [InlineData("Rejected")]
    [InlineData("Withdrawn")]
    public async Task Share_is_hidden_until_approved(string state)
    {
        var share = await ReadyShareAsync();
        if (state != "Draft")
        {
            var itemId = await SubmitOkAsync(share.Client, share.Id, share.VersionId, share.CategoryId);
            var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
            if (state == "Withdrawn")
                await DataAsync(await share.Client.PostAsync($"/api/v1/PublicStorySubmission/{itemId}/withdraw", null));
            else if (state != "Pending")
                await ClaimAndViewAsync(factory, moderator, itemId);
            if (state == "ChangesRequested")
                await DataAsync(await moderator.PostAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/request-changes", new
                {
                    readingMediaOnlyVerified = true, generalNote = "Sửa mô tả", parts = new[] { new { partType = "metadata", note = "Rõ hơn" } }
                }));
            if (state == "Rejected")
                await DataAsync(await moderator.PostAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/reject", new
                {
                    readingMediaOnlyVerified = true, reason = "Không phù hợp", rejectionReasons = new[] { "education_message" }
                }));
            Assert.Equal(state, await factory.WithDbAsync(db => db.ModerationItems.Where(x => x.Id == itemId).Select(x => x.Status.ToString()).SingleAsync()));
        }

        await AssertVisibleAsync(share.Id, false, share.CategoryId);
    }

    [Fact]
    public async Task Moderator_approval_publishes_with_masked_author()
    {
        var share = await ReadyShareAsync();
        var itemId = await SubmitOkAsync(share.Client, share.Id, share.VersionId, share.CategoryId);
        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);

        await ApproveAsync(factory, moderator, itemId);

        await AssertVisibleAsync(share.Id, true);
        var reader = await factory.ClientForNewUserAsync(UserRole.User);
        var library = await DataAsync(await reader.GetAsync($"/api/v1/Story/community?authorUserId={share.Parent.Id}"));
        Assert.Equal("Phụ huynh", Assert.Single(library.GetProperty("items").EnumerateArray()).GetProperty("authorName").GetString());
        Assert.DoesNotContain(share.Parent.Username, library.GetRawText());
        var published = await moderator.GetStringAsync($"/api/v1/PublishedContentReview?source=PublicLibrary&pageSize=100");
        Assert.Contains(share.Parent.Username, published);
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
    public async Task Parent_cannot_approve_or_publish()
    {
        var share = await ReadyShareAsync();
        var itemId = await SubmitOkAsync(share.Client, share.Id, share.VersionId, share.CategoryId);

        using var approve = await share.Client.PostAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/approve", new { });
        using var publish = await share.Client.PatchAsync($"/api/v1/Story/{share.Id}/publish", null);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.NotFound), (approve.StatusCode, publish.StatusCode));
        await AssertVisibleAsync(share.Id, false, share.CategoryId);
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

    /// <summary>Danh sách của phụ huynh: đang chờ gỡ, đang đăng, có yêu cầu duyệt đang mở.</summary>
    private static async Task<(bool RemovalPending, bool Published, bool InReview)> RemovalStateAsync(HttpClient client)
    {
        var row = Assert.Single((await DataAsync(await client.GetAsync("/api/v1/parent/community-stories"))).GetProperty("items").EnumerateArray());
        return (row.GetProperty("removalPending").GetBoolean(), row.GetProperty("isPublished").GetBoolean(),
            row.GetProperty("openReviewItemId").ValueKind != System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task Revision_leaves_library_until_reapproved()
    {
        var share = await ReadyShareAsync();
        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        await ApproveAsync(factory, moderator, await SubmitOkAsync(share.Client, share.Id, share.VersionId, share.CategoryId));
        var root = $"/api/v1/creator/stories/{share.Id}";

        using var early = await share.Client.PostAsJsonAsync($"{root}/revisions", new { sourceVersionId = share.VersionId });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        var removal = await DataAsync(await share.Client.PostAsJsonAsync($"{root}/removal-requests", new { reason = "Muốn sửa phần kết" }));
        var itemId = removal.GetProperty("itemId").GetInt32();
        Assert.Equal((true, true, false), await RemovalStateAsync(share.Client));
        var claim = await DataAsync(await moderator.PostAsync($"/api/v1/ModerationQueue/{itemId}/claim", null));
        await DataAsync(await moderator.PostAsJsonAsync($"/api/v1/moderation/public-story-removals/{itemId}/decision",
            new { approve = true, reason = "Gỡ để sửa", rowVersion = claim.GetProperty("rowVersion").GetInt32() }));
        Assert.Equal((false, false, false), await RemovalStateAsync(share.Client));
        await DataAsync(await share.Client.PostAsJsonAsync($"{root}/revisions", new { sourceVersionId = share.VersionId }));
        await AssertVisibleAsync(share.Id, false, share.CategoryId);

        var newVersionId = await MakeReadyAsync(factory, share.Id);
        await factory.WithDbAsync(db => db.StoryVersions.Where(x => x.Id == newVersionId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, "Ếch con về nhà.")));
        await AssertVisibleAsync(share.Id, false, share.CategoryId);
        await ApproveAsync(factory, moderator, await SubmitOkAsync(share.Client, share.Id, newVersionId, share.CategoryId));
        await AssertVisibleAsync(share.Id, true);
    }

    [Fact]
    public async Task Parent_gets_two_submissions_per_month_and_withdraw_refunds()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        await ApiSeed.ChildAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);
        var categoryId = await CategoryAsync(factory);
        var aiBefore = await client.GetStringAsync("/api/v1/TokenQuota/me");
        var quota = await DataAsync(await client.GetAsync($"{Url}/quota"));
        Assert.Equal((2, 2), (quota.GetProperty("monthlyAllowance").GetInt32(), quota.GetProperty("remaining").GetInt32()));
        Assert.Equal(aiBefore, await client.GetStringAsync("/api/v1/TokenQuota/me"));

        var shares = new List<(int Id, int VersionId)>();
        for (var i = 0; i < 3; i++)
        {
            var id = await ShareAsync(client, (await EditorStoryAsync(factory, parent.Id)).Id);
            shares.Add((id, await MakeReadyAsync(factory, id)));
        }
        var first = await SubmitOkAsync(client, shares[0].Id, shares[0].VersionId, categoryId);
        await SubmitOkAsync(client, shares[1].Id, shares[1].VersionId, categoryId);
        using var third = await SubmitAsync(client, shares[2].Id, shares[2].VersionId, categoryId);
        await AssertErrorAsync(third, HttpStatusCode.Conflict);
        Assert.Contains("mua thêm lượt ở trang Nâng cấp gói", System.Text.RegularExpressions.Regex.Unescape(await third.Content.ReadAsStringAsync()));
        Assert.False(await factory.WithDbAsync(db => db.ModerationItems.AnyAsync(x => x.StoryId == shares[2].Id)));

        await DataAsync(await client.PostAsync($"/api/v1/PublicStorySubmission/{first}/withdraw", null));
        await SubmitOkAsync(client, shares[2].Id, shares[2].VersionId, categoryId);
        Assert.Equal(0, (await DataAsync(await client.GetAsync($"{Url}/quota"))).GetProperty("remaining").GetInt32());
    }
}
