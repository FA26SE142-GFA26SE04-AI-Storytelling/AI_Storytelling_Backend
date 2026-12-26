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

/// <summary>Số dư phụ huynh còn lại sau khi gỡ tính năng chia sẻ: vẫn nhận được tiền, và phải đồng ý bỏ khi xóa tài khoản.</summary>
public sealed class ParentCommunityEarningsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Password = "Test@12345";
    private const string Period = "periodStart=2026-11-01&periodEnd=2026-11-30";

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
    public async Task Parent_keeps_balance_and_can_save_bank_account()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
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
    public async Task Preview_shows_balance_but_no_story_count()
    {
        var (parent, client) = await ParentAsync();
        Assert.Equal(0, (await DataAsync(await client.GetAsync("/api/v1/Auth/me/delete-preview"))).GetProperty("unpaidBalanceVnd").GetInt64());

        await BalanceAsync(parent.Id, 70_000);
        var preview = await DataAsync(await client.GetAsync("/api/v1/Auth/me/delete-preview"));
        Assert.Equal(70_000, preview.GetProperty("unpaidBalanceVnd").GetInt64());
        Assert.False(preview.TryGetProperty("publishedStoryCount", out _));
    }

    [Fact]
    public async Task Positive_balance_requires_forfeit_confirmation()
    {
        var (parent, client) = await ParentAsync();
        await BalanceAsync(parent.Id, 70_000);

        using var response = await DeleteAsync(client);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await factory.WithDbAsync(async db =>
        {
            Assert.False((await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == parent.Id)).IsDeleted);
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
    public async Task Deletion_removes_bank_details_and_keeps_ledger()
    {
        var (parent, client) = await ParentAsync();
        await BalanceAsync(parent.Id, 70_000);

        using var response = await DeleteAsync(client, forfeit: true, expected: 70_000);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        await factory.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<CreatorPayoutAccount>().IgnoreQueryFilters().AnyAsync(x => x.CreatorUserId == parent.Id));
            Assert.Equal(70_000, await db.Set<CreatorBalanceEntry>().Where(x => x.CreatorUserId == parent.Id).SumAsync(x => x.AmountVnd));
            var audit = await db.AuditLogs.AsNoTracking().SingleAsync(x => x.ActorUserId == parent.Id && x.Action == "PayoutBalanceForfeited");
            Assert.Contains("\"forfeitedVnd\":70000", audit.AfterState);
        });
    }

    [Theory]
    [InlineData(ParentIncomeWindowKind.Transition)]
    [InlineData(ParentIncomeWindowKind.Approved)]
    public async Task Deleting_account_removes_income_application_and_pen_name(ParentIncomeWindowKind kind)
    {
        var (parent, client) = await ParentAsync();
        var startsAt = DateTime.UtcNow.AddDays(-9);
        var approved = kind == ParentIncomeWindowKind.Approved;
        await factory.WithDbAsync(async db =>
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
        ParentIncomeApplication Application(ParentIncomeApplicationStatus status) => new()
        {
            ApplicantUserId = parent.Id, PenName = "Mẹ Sóc", Introduction = "Mình viết truyện ngắn cho con mỗi tối.",
            TermsVersion = "2026-12", TermsAcceptedAt = startsAt, Status = status
        };
    }

    [Fact]
    public async Task Account_without_balance_deletes_as_before()
    {
        var (parent, client) = await ParentAsync();
        using var response = await DeleteAsync(client);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(await factory.WithDbAsync(async db => (await db.Users.IgnoreQueryFilters().SingleAsync(x => x.Id == parent.Id)).IsDeleted));
    }
}
