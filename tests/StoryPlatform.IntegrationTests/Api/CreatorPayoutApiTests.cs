using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>
/// Luồng 5, 5h qua HTTP thật (JWT, phân quyền, EF trên SQLite): Creator nhập thông tin nhận tiền, Admin thấy Creator trong
/// danh sách chi, đánh dấu Đã chi rồi huỷ lần chi; số dư là tổng các bút toán.
/// </summary>
public sealed class CreatorPayoutApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Creator_EntersPayoutAccount_AdminMarksPaidThenCancels()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        await SeedEarningAsync(creator.Id, 655_000);
        var creatorClient = factory.ClientFor(creator);
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        // Chưa nhập thông tin nhận tiền: có lời nhắc; Admin vẫn thấy trong danh sách chi nhưng được đánh dấu thiếu tài khoản.
        var mine = await AdminApi.GetDataAsync(creatorClient, "/api/v1/creator-payouts/me");
        Assert.Equal(655_000, mine.GetProperty("balanceVnd").GetInt64());
        Assert.False(mine.GetProperty("hasPayoutAccount").GetBoolean());
        Assert.False(string.IsNullOrEmpty(mine.GetProperty("reminder").GetString()));
        var missing = (await AdminApi.GetDataAsync(admin, "/api/v1/admin/creator-payouts/due")).EnumerateArray()
            .Single(row => row.GetProperty("creatorUserId").GetInt32() == creator.Id);
        Assert.False(missing.GetProperty("hasPayoutAccount").GetBoolean());
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("bankName").ValueKind);
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("accountNumber").ValueKind);

        Assert.Equal(HttpStatusCode.BadRequest, (await creatorClient.PutAsJsonAsync("/api/v1/creator-payouts/me/account",
            new { bankName = "Vietcombank", accountNumber = "12ab", accountHolderName = "LE VAN A" })).StatusCode);
        var saved = await creatorClient.PutAsJsonAsync("/api/v1/creator-payouts/me/account",
            new { bankName = "Vietcombank", accountNumber = "0011 0000 12345", accountHolderName = "LE VAN A" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var due = (await AdminApi.GetDataAsync(admin, "/api/v1/admin/creator-payouts/due")).EnumerateArray()
            .Single(row => row.GetProperty("creatorUserId").GetInt32() == creator.Id);
        Assert.Equal(655_000, due.GetProperty("balanceVnd").GetInt64());
        Assert.True(due.GetProperty("hasPayoutAccount").GetBoolean());
        Assert.Equal("0011000012345", due.GetProperty("accountNumber").GetString());

        var today = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(
            $"/api/v1/admin/creator-payouts/creators/{creator.Id}/mark-paid",
            new
            {
                amountVnd = 655_000, bankTransactionCode = "", transferredOn = today,
                expectedBankName = "Vietcombank", expectedAccountNumber = "0011000012345",
                expectedAccountHolderName = "LE VAN A"
            })).StatusCode);
        var paid = await AdminApi.PostDataAsync(admin, $"/api/v1/admin/creator-payouts/creators/{creator.Id}/mark-paid",
            new
            {
                amountVnd = 655_000, bankTransactionCode = "FT26321999", transferredOn = today,
                expectedBankName = "Vietcombank", expectedAccountNumber = "0011000012345",
                expectedAccountHolderName = "LE VAN A"
            }, HttpStatusCode.OK);
        var payoutId = paid.GetProperty("payoutId").GetInt32();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(
            $"/api/v1/admin/creator-payouts/creators/{creator.Id}/mark-paid",
            new
            {
                amountVnd = 655_000, bankTransactionCode = "FT26321999", transferredOn = today,
                expectedBankName = "Vietcombank", expectedAccountNumber = "0011000012345",
                expectedAccountHolderName = "LE VAN A"
            })).StatusCode);

        mine = await AdminApi.GetDataAsync(creatorClient, "/api/v1/creator-payouts/me");
        Assert.Equal(0, mine.GetProperty("balanceVnd").GetInt64());
        var history = Assert.Single(mine.GetProperty("payouts").EnumerateArray());
        Assert.Equal(("FT26321999", 655_000L),
            (history.GetProperty("bankTransactionCode").GetString(), history.GetProperty("amountVnd").GetInt64()));

        await AdminApi.PostDataAsync(admin, $"/api/v1/admin/creator-payouts/{payoutId}/cancel",
            new { reason = "Ngân hàng trả lại tiền" }, HttpStatusCode.OK);
        var overview = await AdminApi.GetDataAsync(admin, $"/api/v1/admin/creator-payouts/creators/{creator.Id}");
        Assert.Equal(655_000, overview.GetProperty("balanceVnd").GetInt64());
        Assert.Equal("Cancelled", Assert.Single(overview.GetProperty("payouts").EnumerateArray()).GetProperty("status").GetString());
        Assert.True(await factory.WithDbAsync(db => Task.FromResult(
            db.AuditLogs.Count(log => log.Action == "CreatorPayoutMarkedPaid" || log.Action == "CreatorPayoutCancelled"
                                      || log.Action == "CreatorPayoutAccountUpdated") >= 3)));
    }

    [Fact]
    public async Task OnlyCreatorsSeeTheirOwnBalance_AndOnlyAdministratorsRecordPayouts()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var creatorClient = factory.ClientFor(creator);
        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);

        // Phụ huynh nay xem được số dư của mình vì có thu nhập từ truyện chia sẻ; kiểm duyệt viên thì không.
        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.GetAsync("/api/v1/creator-payouts/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await creatorClient.GetAsync("/api/v1/admin/creator-payouts/due")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await creatorClient.GetAsync($"/api/v1/admin/creator-payouts/creators/{creator.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.PostAsJsonAsync(
            $"/api/v1/admin/creator-payouts/creators/{creator.Id}/mark-paid",
            new { amountVnd = 1, bankTransactionCode = "X", transferredOn = "2026-11-17" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/v1/creator-payouts/me")).StatusCode);
    }

    [Fact]
    public async Task Creator_ChangesPayoutAccountAfterAdminReadDue_StaleRequestConflicts_CurrentRequestHeld()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        await SeedEarningAsync(creator.Id, 655_000);
        var creatorClient = factory.ClientFor(creator);
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        const string accountUrl = "/api/v1/creator-payouts/me/account";
        const string dueUrl = "/api/v1/admin/creator-payouts/due";
        var markPaidUrl = $"/api/v1/admin/creator-payouts/creators/{creator.Id}/mark-paid";

        Assert.Equal(HttpStatusCode.OK, (await creatorClient.PutAsJsonAsync(accountUrl,
            new { bankName = "Vietcombank", accountNumber = "0011000012345", accountHolderName = "LE VAN A" })).StatusCode);
        var original = (await AdminApi.GetDataAsync(admin, dueUrl)).EnumerateArray()
            .Single(row => row.GetProperty("creatorUserId").GetInt32() == creator.Id);
        Assert.Equal(HttpStatusCode.OK, (await creatorClient.PutAsJsonAsync(accountUrl,
            new { bankName = "Vietcombank", accountNumber = "0011000054321", accountHolderName = "LE VAN A" })).StatusCode);

        var request = new
        {
            amountVnd = original.GetProperty("balanceVnd").GetInt64(),
            bankTransactionCode = "FT26321998",
            transferredOn = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd"),
            expectedBankName = original.GetProperty("bankName").GetString(),
            expectedAccountNumber = original.GetProperty("accountNumber").GetString(),
            expectedAccountHolderName = original.GetProperty("accountHolderName").GetString()
        };
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(markPaidUrl, request)).StatusCode);

        var current = (await AdminApi.GetDataAsync(admin, dueUrl)).EnumerateArray()
            .Single(row => row.GetProperty("creatorUserId").GetInt32() == creator.Id);
        var held = await admin.PostAsJsonAsync(markPaidUrl, request with
        {
            expectedAccountNumber = current.GetProperty("accountNumber").GetString()
        });
        Assert.Equal(HttpStatusCode.Conflict, held.StatusCode);
        var error = await held.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("tạm giữ chi trả đến", error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task CreatorPayoutHold_FirstEntryCanBePaid_ChangedAccountCanBePaidAfterHoldDisabled()
    {
        const string accountUrl = "/api/v1/creator-payouts/me/account";
        const string dueUrl = "/api/v1/admin/creator-payouts/due";
        const string settingsUrl = "/api/v1/Payment/admin/settings";
        var first = await factory.AddUserAsync(UserRole.ContentCreator);
        var changed = await factory.AddUserAsync(UserRole.ContentCreator);
        await SeedEarningAsync(first.Id, 300_000);
        await SeedEarningAsync(changed.Id, 300_000);
        using var firstClient = factory.ClientFor(first);
        using var changedClient = factory.ClientFor(changed);
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        var account = new { bankName = "ACB", accountNumber = "123456789", accountHolderName = "TEST CREATOR" };
        var payment = new
        {
            amountVnd = 300_000, bankTransactionCode = "TEST-FIRST",
            transferredOn = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd"),
            expectedBankName = account.bankName, expectedAccountNumber = account.accountNumber,
            expectedAccountHolderName = account.accountHolderName
        };
        Assert.Equal(HttpStatusCode.OK, (await firstClient.PutAsJsonAsync(accountUrl, account)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync(
            $"/api/v1/admin/creator-payouts/creators/{first.Id}/mark-paid", payment)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await changedClient.PutAsJsonAsync(accountUrl, account)).StatusCode);
        var updated = account with { accountNumber = "987654321" };
        Assert.Equal(HttpStatusCode.OK, (await changedClient.PutAsJsonAsync(accountUrl, updated)).StatusCode);
        var due = Assert.Single((await AdminApi.GetDataAsync(admin, dueUrl)).EnumerateArray(),
            row => row.GetProperty("creatorUserId").GetInt32() == changed.Id);
        Assert.True(due.TryGetProperty("holdUntil", out var holdUntil));
        Assert.True(holdUntil.TryGetDateTime(out _));

        var markPaid = $"/api/v1/admin/creator-payouts/creators/{changed.Id}/mark-paid";
        var updatedPayment = payment with { expectedAccountNumber = updated.accountNumber, bankTransactionCode = "TEST-CHANGED" };
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(markPaid, updatedPayment)).StatusCode);

        var settings = (await AdminApi.GetDataAsync(admin, settingsUrl)).EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value);
        try
        {
            settings["payoutAccountChangeHoldDays"] = JsonSerializer.SerializeToElement(0);
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(settingsUrl, settings)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync(markPaid, updatedPayment)).StatusCode);
        }
        finally
        {
            settings["payoutAccountChangeHoldDays"] = JsonSerializer.SerializeToElement(3);
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(settingsUrl, settings)).StatusCode);
        }
    }

    [Fact]
    public async Task CloseNow_StoresPeriodClosedNoticeForOtherAdmins_NotForTheActor()
    {
        var actor = await factory.AddUserAsync(UserRole.Administrator);
        var other = await factory.AddUserAsync(UserRole.Administrator);
        using var actorClient = factory.ClientFor(actor);
        using var otherClient = factory.ClientFor(other);

        var closed = await AdminApi.PostDataAsync(actorClient, "/api/v1/admin/creator-payouts/periods/close-now", new { },
            HttpStatusCode.OK);

        var notice = Assert.Single((await AdminApi.GetDataAsync(otherClient, "/api/v1/Notification")).EnumerateArray(),
            n => n.GetProperty("type").GetString() == nameof(NotificationType.CreatorEarningPeriodClosed));
        var payload = JsonDocument.Parse(notice.GetProperty("payload").GetString()!).RootElement;
        Assert.Equal(closed.GetProperty("id").GetInt32(), payload.GetProperty("periodId").GetInt32());
        Assert.Equal("Admin", payload.GetProperty("closedBy").GetString());
        Assert.Equal(actor.Id, payload.GetProperty("closedByUserId").GetInt32());
        Assert.DoesNotContain((await AdminApi.GetDataAsync(actorClient, "/api/v1/Notification")).EnumerateArray(),
            n => n.GetProperty("type").GetString() == nameof(NotificationType.CreatorEarningPeriodClosed));
    }

    private Task SeedEarningAsync(int creatorUserId, long amount) =>
        factory.WithDbAsync(async db =>
        {
            db.CreatorBalanceEntries.Add(new CreatorBalanceEntry
            {
                CreatorUserId = creatorUserId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = amount, ValidReads = 30
            });
            await db.SaveChangesAsync();
        });
}
