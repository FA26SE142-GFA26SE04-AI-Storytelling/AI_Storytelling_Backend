using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.ParentCommunitySeed;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Phụ huynh đăng ký nhận thu nhập và Admin xử lý, qua API thật.</summary>
public sealed class ParentIncomeApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string MineUrl = "/api/v1/parent/income-enrollment";
    private const string AdminUrl = "/api/v1/admin/parent-income-applications";
    private const string AccountUrl = "/api/v1/admin/parent-income-accounts";
    private const string DefaultName = "Phụ huynh";

    private static object Form(string penName) => new
    {
        penName, introduction = "Mình viết truyện ngắn cho con mỗi tối trước khi ngủ.", rightsConfirmed = true,
        termsVersion = "2026-12", termsAccepted = true
    };

    private static string NewPenName() => "Mẹ Sóc " + Random.Shared.Next(100_000, 999_999);

    private async Task<(UserAccount User, HttpClient Client, int StoryId)> ParentWithShareAsync()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var storyId = await factory.WithDbAsync(async db =>
        {
            var story = new Story
            {
                AuthorUserId = parent.Id, Title = "Bản chia sẻ", Scope = StoryScope.Creator, Source = StorySource.Manual, Language = "vi",
                AgeBand = "6-8", Status = StoryStatus.Ready, IsPublished = true, PublishedAt = DateTime.UtcNow
            };
            db.Add(story);
            await db.SaveChangesAsync();
            return story.Id;
        });
        return (parent, factory.ClientFor(parent), storyId);
    }

    private static async Task<int> SubmitAsync(HttpClient parent, string penName)
    {
        var mine = await DataAsync(await parent.PostAsJsonAsync(MineUrl, Form(penName)), HttpStatusCode.Created);
        Assert.Equal("Pending", mine.GetProperty("status").GetString());
        return mine.GetProperty("latestApplication").GetProperty("id").GetInt32();
    }

    private static async Task<string> StatusAsync(HttpClient parent) =>
        (await DataAsync(await parent.GetAsync(MineUrl))).GetProperty("status").GetString()!;

    [Fact]
    public async Task Enrollment_runs_from_application_to_suspension_and_back()
    {
        var (parent, client, storyId) = await ParentWithShareAsync();
        var adminUser = await factory.AddUserAsync(UserRole.Administrator);
        var admin = factory.ClientFor(adminUser);
        var penName = NewPenName();

        var id = await SubmitAsync(client, penName);
        var pending = await DataAsync(await admin.GetAsync($"{AdminUrl}?status=Pending&pageSize=100"));
        Assert.Contains(pending.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetInt32() == id);
        var detail = await DataAsync(await admin.GetAsync($"{AdminUrl}/{id}"));
        Assert.Equal(storyId, Assert.Single(detail.GetProperty("publishedStories").EnumerateArray()).GetProperty("storyId").GetInt32());

        await DataAsync(await admin.PostAsync($"{AdminUrl}/{id}/approve", null));
        var approved = await DataAsync(await client.GetAsync(MineUrl));
        Assert.Equal(("Approved", penName), (approved.GetProperty("status").GetString(), approved.GetProperty("penName").GetString()));
        Assert.DoesNotContain(adminUser.Username, approved.GetRawText());

        await DataAsync(await admin.PostAsJsonAsync($"{AccountUrl}/{parent.Id}/suspend", new { reason = "Lượt đọc bất thường" }));
        var suspended = await DataAsync(await client.GetAsync(MineUrl));
        Assert.Equal(("Suspended", "Lượt đọc bất thường"),
            (suspended.GetProperty("status").GetString(), suspended.GetProperty("suspendedReason").GetString()));
        Assert.DoesNotContain(adminUser.Username, suspended.GetRawText());

        await DataAsync(await admin.PostAsync($"{AccountUrl}/{parent.Id}/resume", null));
        Assert.Equal("Approved", await StatusAsync(client));

        var types = await factory.WithDbAsync(db => db.Notifications.AsNoTracking().Where(x => x.RecipientUserId == parent.Id)
            .OrderBy(x => x.Id).Select(x => x.Type).ToListAsync());
        Assert.Equal([NotificationType.ParentIncomeApproved, NotificationType.ParentIncomeSuspended, NotificationType.ParentIncomeResumed], types);
    }

    [Fact]
    public async Task Pen_name_replaces_the_default_author_only_after_approval()
    {
        var (parent, client, _) = await ParentWithShareAsync();
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var reader = await factory.ClientForNewUserAsync(UserRole.User);
        var penName = NewPenName();

        var id = await SubmitAsync(client, penName);
        await AssertAuthorAsync(DefaultName);
        await DataAsync(await admin.PostAsync($"{AdminUrl}/{id}/approve", null));
        await AssertAuthorAsync(penName);

        async Task AssertAuthorAsync(string expected)
        {
            var library = await DataAsync(await reader.GetAsync($"/api/v1/Story/community?authorUserId={parent.Id}"));
            Assert.Equal(expected, Assert.Single(library.GetProperty("items").EnumerateArray()).GetProperty("authorName").GetString());
            Assert.DoesNotContain(parent.Username, library.GetRawText());
        }
    }

    [Fact]
    public async Task Rejected_parent_sees_the_reason_and_can_apply_again()
    {
        var (_, client, _) = await ParentWithShareAsync();
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var id = await SubmitAsync(client, NewPenName());

        await AssertErrorAsync(await admin.PostAsJsonAsync($"{AdminUrl}/{id}/reject", new { reason = " " }), HttpStatusCode.BadRequest);
        await DataAsync(await admin.PostAsJsonAsync($"{AdminUrl}/{id}/reject", new { reason = "Giới thiệu chưa rõ" }));

        var mine = await DataAsync(await client.GetAsync(MineUrl));
        Assert.Equal(("Rejected", true, "Giới thiệu chưa rõ"), (mine.GetProperty("status").GetString(), mine.GetProperty("canApply").GetBoolean(),
            mine.GetProperty("latestApplication").GetProperty("rejectionReason").GetString()));
        await SubmitAsync(client, NewPenName());
    }

    [Fact]
    public async Task Parent_without_a_published_story_gets_the_stable_code()
    {
        var client = await factory.ClientForNewUserAsync(UserRole.User);
        await AssertErrorAsync(await client.PostAsJsonAsync(MineUrl, Form(NewPenName())), HttpStatusCode.Conflict, "INCOME_PUBLISHED_STORY_REQUIRED");
    }

    [Fact]
    public async Task Bad_admin_requests_are_reported_clearly()
    {
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        await AssertErrorAsync(await admin.PostAsync($"{AdminUrl}/999999/approve", null), HttpStatusCode.NotFound);
        await AssertErrorAsync(await admin.PostAsync($"{AccountUrl}/999999/resume", null), HttpStatusCode.NotFound);
        await AssertErrorAsync(await admin.GetAsync($"{AdminUrl}?status=Unknown"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Other_accounts_cannot_use_the_parent_api()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var childId = await factory.WithDbAsync(async db =>
        {
            var child = new ChildProfile { OwnerUserId = parent.Id, Nickname = "Khoai", AgeBand = AgeBand.Age_6_8, Status = ChildProfileStatus.Active };
            db.Add(child);
            await db.SaveChangesAsync();
            return child.Id;
        });
        foreach (var (client, status) in new[]
                 {
                     (await ChildClientAsync(factory, childId, parent.Id), HttpStatusCode.Forbidden),
                     (await factory.ClientForNewUserAsync(UserRole.ContentCreator), HttpStatusCode.Forbidden),
                     (await factory.ClientForNewUserAsync(UserRole.Moderator), HttpStatusCode.Forbidden),
                     (factory.CreateClient(), HttpStatusCode.Unauthorized)
                 })
        {
            Assert.Equal(status, (await client.GetAsync(MineUrl)).StatusCode);
            Assert.Equal(status, (await client.PostAsJsonAsync(MineUrl, Form(NewPenName()))).StatusCode);
        }
    }

    [Fact]
    public async Task Parents_cannot_use_the_admin_api()
    {
        var (parent, client, _) = await ParentWithShareAsync();
        var id = await SubmitAsync(client, NewPenName());

        foreach (var response in new[]
                 {
                     await client.GetAsync(AdminUrl), await client.GetAsync($"{AdminUrl}/{id}"),
                     await client.PostAsync($"{AdminUrl}/{id}/approve", null),
                     await client.PostAsJsonAsync($"{AdminUrl}/{id}/reject", new { reason = "x" }),
                     await client.PostAsJsonAsync($"{AccountUrl}/{parent.Id}/suspend", new { reason = "x" }),
                     await client.PostAsync($"{AccountUrl}/{parent.Id}/resume", null)
                 })
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Pending", await StatusAsync(client));
    }
}
