using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.Security;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.ParentCommunitySeed;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Thu nhập của phụ huynh tác giả, và việc xóa tài khoản khi còn truyện công khai hoặc số dư.</summary>
public sealed class ParentCommunityEarningsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Password = "Test@12345";
    private const string Period = "periodStart=2026-11-01&periodEnd=2026-11-30";

    private async Task<Story> ShareAsync(int parentId, bool published) => await factory.WithDbAsync(async db =>
    {
        var story = new Story
        {
            AuthorUserId = parentId, Title = "Bản chia sẻ", Scope = StoryScope.Creator, Source = StorySource.Manual, Language = "vi",
            AgeBand = "6-8", Status = StoryStatus.Ready, IsPublished = published, PublishedAt = published ? DateTime.UtcNow : null,
            ChildVisibleAt = published ? DateTime.UtcNow : null
        };
        db.Add(story);
        await db.SaveChangesAsync();
        db.Add(new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = story.Title, Content = "Ếch con." });
        return story;
    });

    private Task BalanceAsync(int parentId, long amount, bool bank = true) => factory.WithDbAsync(async db =>
    {
        db.Add(new CreatorBalanceEntry { CreatorUserId = parentId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = amount });
        if (bank)
            db.Add(new CreatorPayoutAccount { CreatorUserId = parentId, BankName = "VCB", AccountNumber = "123456789", AccountHolderName = "PHU HUYNH" });
        await Task.CompletedTask;
    });

    private async Task<(UserAccount User, HttpClient Client)> ParentAsync()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        using var scope = factory.Services.CreateScope();
        var hash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().HashPassword(Password);
        await factory.WithDbAsync(db => db.Users.Where(x => x.Id == parent.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.PasswordHash, hash)));
        return (parent, factory.ClientFor(parent));
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, bool forfeit = false, long? expected = null) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/Auth/me")
        {
            Content = JsonContent.Create(new { currentPassword = Password, deleteChildProfiles = true, forfeitBalance = forfeit, expectedForfeitVnd = expected })
        });

    [Fact]
    public async Task Parent_reads_only_own_statistics()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        var mine = await ShareAsync(parent.Id, published: true);
        var other = await ShareAsync((await factory.AddUserAsync(UserRole.User)).Id, published: true);

        foreach (var tab in new[] { "reading", "revenue" })
        {
            var data = await DataAsync(await client.GetAsync($"/api/v1/CreatorStatistics/{tab}?{Period}"));
            Assert.Equal(mine.Id, Assert.Single(data.GetProperty("stories").EnumerateArray()).GetProperty("storyId").GetInt32());
            using var foreign = await client.GetAsync($"/api/v1/CreatorStatistics/{tab}?{Period}&storyId={other.Id}");
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        }
        using var content = await client.GetAsync($"/api/v1/CreatorStatistics/content?{Period}");
        Assert.Equal(HttpStatusCode.Forbidden, content.StatusCode);
    }

    [Fact]
    public async Task Parent_with_only_unpublished_shares_keeps_balance_and_can_save_bank_account()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        await ShareAsync(parent.Id, published: false);
        await BalanceAsync(parent.Id, 250_000, bank: false);

        Assert.Equal(250_000, (await DataAsync(await client.GetAsync("/api/v1/creator-payouts/me"))).GetProperty("balanceVnd").GetInt64());
        await DataAsync(await client.PutAsJsonAsync("/api/v1/creator-payouts/me/account",
            new { bankName = "Vietcombank", accountNumber = "123456789", accountHolderName = "PHU HUYNH" }));

        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var due = await DataAsync(await admin.GetAsync("/api/v1/admin/creator-payouts/due"));
        var row = due.EnumerateArray().Single(x => x.GetProperty("creatorUserId").GetInt32() == parent.Id);
        Assert.Equal(("User", true), (row.GetProperty("accountRole").GetString(), row.GetProperty("hasPayoutAccount").GetBoolean()));
    }

    [Fact]
    public async Task Preview_shows_published_count_and_balance()
    {
        var (parent, client) = await ParentAsync();
        var empty = await DataAsync(await client.GetAsync("/api/v1/Auth/me/delete-preview"));
        Assert.Equal((0, 0L), (empty.GetProperty("publishedStoryCount").GetInt32(), empty.GetProperty("unpaidBalanceVnd").GetInt64()));

        await ShareAsync(parent.Id, published: true);
        await ShareAsync(parent.Id, published: false);
        await BalanceAsync(parent.Id, 70_000);
        var preview = await DataAsync(await client.GetAsync("/api/v1/Auth/me/delete-preview"));
        Assert.Equal((1, 70_000L), (preview.GetProperty("publishedStoryCount").GetInt32(), preview.GetProperty("unpaidBalanceVnd").GetInt64()));
    }

    [Fact]
    public async Task Positive_balance_requires_forfeit_confirmation()
    {
        var (parent, client) = await ParentAsync();
        var share = await ShareAsync(parent.Id, published: true);
        await BalanceAsync(parent.Id, 70_000);

        using var response = await DeleteAsync(client);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await factory.WithDbAsync(async db =>
        {
            Assert.False((await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == parent.Id)).IsDeleted);
            Assert.True((await db.Stories.AsNoTracking().SingleAsync(x => x.Id == share.Id)).IsPublished);
            Assert.True(await db.Set<CreatorPayoutAccount>().AnyAsync(x => x.CreatorUserId == parent.Id));
        });
    }

    /// <summary>Có thêm thu nhập sau khi phụ huynh xem số dư: không được bỏ phần chưa đồng ý.</summary>
    [Theory]
    [InlineData(50_000L)]
    [InlineData(null)]
    public async Task Forfeit_must_match_the_balance_the_parent_saw(long? expected)
    {
        var (parent, client) = await ParentAsync();
        await BalanceAsync(parent.Id, 70_000);

        using var response = await DeleteAsync(client, forfeit: true, expected);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "FORFEIT_BALANCE_CHANGED");
        await factory.WithDbAsync(async db =>
        {
            Assert.False((await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == parent.Id)).IsDeleted);
            Assert.True(await db.Set<CreatorPayoutAccount>().AnyAsync(x => x.CreatorUserId == parent.Id));
        });
    }

    [Fact]
    public async Task Deletion_unpublishes_shares_closes_reviews_and_removes_bank_details()
    {
        var (parent, client) = await ParentAsync();
        var published = await ShareAsync(parent.Id, published: true);
        await BalanceAsync(parent.Id, 70_000);
        var categoryId = await CategoryAsync(factory);
        var pendingId = await ShareForReviewAsync();
        var claimedId = await ShareForReviewAsync();
        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        await ClaimAndViewAsync(factory, moderator, claimedId);

        using var response = await DeleteAsync(client, forfeit: true, expected: 70_000);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        using var approve = await moderator.PostAsJsonAsync($"/api/v1/PublicStoryReview/{claimedId}/approve", new { });
        // Mục đã đóng nên không còn do moderator nhận: luật chung của hàng đợi trả 403.
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        await factory.WithDbAsync(async db =>
        {
            var stories = await db.Stories.AsNoTracking().Where(x => x.AuthorUserId == parent.Id && x.Scope == StoryScope.Creator).ToListAsync();
            Assert.Equal(3, stories.Count);
            Assert.All(stories, x => Assert.True(!x.IsPublished && x.ChildVisibleAt == null));
            Assert.NotNull(stories.Single(x => x.Id == published.Id).UnpublishedAt);
            Assert.Equal((ModerationItemStatus.Withdrawn, ModerationItemStatus.Closed), (await StatusAsync(pendingId), await StatusAsync(claimedId)));
            Assert.False(await db.CreditUsages.AnyAsync(x => x.UserId == parent.Id && x.Reason == CreditUsageReason.PublicSubmission && x.RefundedAt == null));
            Assert.False(await db.Set<CreatorPayoutAccount>().IgnoreQueryFilters().AnyAsync(x => x.CreatorUserId == parent.Id));
            Assert.Equal(70_000, await db.Set<CreatorBalanceEntry>().Where(x => x.CreatorUserId == parent.Id).SumAsync(x => x.AmountVnd));

            Task<ModerationItemStatus> StatusAsync(int id) => db.ModerationItems.Where(x => x.Id == id).Select(x => x.Status).SingleAsync();
        });

        async Task<int> ShareForReviewAsync()
        {
            var id = await ParentCommunitySeed.ShareAsync(client, (await EditorStoryAsync(factory, parent.Id)).Id);
            return await SubmitOkAsync(client, id, await MakeReadyAsync(factory, id), categoryId);
        }
    }

    [Theory]
    [InlineData(ParentIncomeWindowKind.Transition)]
    [InlineData(ParentIncomeWindowKind.Approved)]
    public async Task Deleting_account_removes_income_application_and_pen_name(ParentIncomeWindowKind kind)
    {
        var (parent, client) = await ParentAsync();
        await ShareAsync(parent.Id, published: true);
        var startsAt = DateTime.UtcNow.AddDays(-9);
        var approved = kind == ParentIncomeWindowKind.Approved;
        var applicationId = await factory.WithDbAsync(async db =>
        {
            if (approved) (await db.Users.SingleAsync(x => x.Id == parent.Id)).CommunityPenName = "Mẹ Sóc " + parent.Id;
            db.Add(Application(ParentIncomeApplicationStatus.Rejected));
            var latest = Application(approved ? ParentIncomeApplicationStatus.Approved : ParentIncomeApplicationStatus.Pending);
            db.Add(latest);
            db.Add(new ParentIncomeWindow
            {
                UserId = parent.Id, Kind = kind, StartsAt = startsAt, EndsAt = approved ? null : DateTime.UtcNow.AddDays(9)
            });
            await db.SaveChangesAsync();
            return latest.Id;
        });

        using var response = await DeleteAsync(client);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        await factory.WithDbAsync(async db =>
        {
            Assert.Null((await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == parent.Id)).CommunityPenName);
            var applications = await db.ParentIncomeApplications.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.ApplicantUserId == parent.Id).ToListAsync();
            Assert.Equal(2, applications.Count);
            Assert.All(applications, x => Assert.Equal((string.Empty, string.Empty), (x.PenName, x.Introduction)));
            // Khoảng được giữ để tính lại kỳ cũ cho đúng, chỉ ngừng tính từ lúc xóa.
            var window = await db.ParentIncomeWindows.AsNoTracking().SingleAsync(x => x.UserId == parent.Id);
            Assert.Equal(startsAt, window.StartsAt);
            Assert.True(window.EndsAt <= DateTime.UtcNow);
        });
        if (approved) return;
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var pending = await DataAsync(await admin.GetAsync("/api/v1/admin/parent-income-applications?status=Pending&pageSize=100"));
        Assert.DoesNotContain(pending.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetInt32() == applicationId);
        using var approve = await admin.PostAsync($"/api/v1/admin/parent-income-applications/{applicationId}/approve", null);
        Assert.Equal(HttpStatusCode.NotFound, approve.StatusCode);

        ParentIncomeApplication Application(ParentIncomeApplicationStatus status) => new()
        {
            ApplicantUserId = parent.Id, PenName = "Mẹ Sóc", Introduction = "Mình viết truyện ngắn cho con mỗi tối.",
            TermsVersion = "2026-12", TermsAcceptedAt = startsAt, Status = status
        };
    }

    [Fact]
    public async Task Account_without_shares_deletes_as_before()
    {
        var (parent, client) = await ParentAsync();
        using var response = await DeleteAsync(client);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(await factory.WithDbAsync(async db => (await db.Users.IgnoreQueryFilters().SingleAsync(x => x.Id == parent.Id)).IsDeleted));
    }
}
