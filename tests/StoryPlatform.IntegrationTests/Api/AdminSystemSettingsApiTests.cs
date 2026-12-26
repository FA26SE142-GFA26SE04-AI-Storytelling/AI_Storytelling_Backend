using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Trang cấu hình hệ thống qua HTTP thật: phân quyền, khóa phiên bản, lịch sử và audit trên SQLite.</summary>
public sealed class AdminSystemSettingsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Url = "/api/v1/admin/system-settings";

    [Fact]
    public async Task Admin_ListsUpdatesAndReadsHistory()
    {
        const string key = "Roadmap_MaxCategories";
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var client = factory.ClientFor(admin);

        Assert.Equal(22, (await AdminApi.GetDataAsync(client, Url)).GetArrayLength());
        var before = (await AdminApi.GetDataAsync(client, $"{Url}?search={key}"))[0];
        Assert.Equal((5, 1), (before.GetProperty("value").GetInt32(), before.GetProperty("version").GetInt32()));
        Assert.Equal("Moderator", before.GetProperty("affectedRoles")[0].GetProperty("code").GetString());

        var body = new { value = 7, version = 1, reason = "Lộ trình cần nhiều chủ đề hơn" };
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Url}/{key}", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Url}/{key}", body with { value = 8 })).StatusCode);

        var after = (await AdminApi.GetDataAsync(client, $"{Url}?search={key}"))[0];
        Assert.Equal((7, 2, 2), (after.GetProperty("value").GetInt32(), after.GetProperty("version").GetInt32(), after.GetProperty("historyCount").GetInt32()));

        var history = await AdminApi.GetDataAsync(client, $"{Url}/{key}/history");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        var latest = history.GetProperty("items")[0];
        Assert.Equal((5, 7, body.reason, admin.FullName), (latest.GetProperty("oldValue").GetInt32(), latest.GetProperty("newValue").GetInt32(),
            latest.GetProperty("reason").GetString(), latest.GetProperty("changedByName").GetString()));

        var audits = await factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(x => x.Action == "SystemSettingUpdated" && x.ActorUserId == admin.Id).ToListAsync());
        Assert.Contains("\"Value\":5", Assert.Single(audits).BeforeState);
        Assert.Contains("\"Value\":7", audits[0].AfterState);
    }

    [Theory]
    [InlineData("Moderation_ClaimTimeoutHours", 25, HttpStatusCode.BadRequest)]
    [InlineData("MinorRevision_ReminderDaysBefore", 14, HttpStatusCode.BadRequest)]
    [InlineData("Khong_CoKhoaNay", 3, HttpStatusCode.NotFound)]
    public async Task Admin_InvalidChange_IsRejected(string key, int value, HttpStatusCode expected)
    {
        var client = await factory.ClientForNewUserAsync(UserRole.Administrator);
        Assert.Equal(expected, (await client.PutAsJsonAsync($"{Url}/{key}", new { value, version = 1, reason = "Thử" })).StatusCode);
    }

    [Theory]
    [InlineData("Story_TrashRetentionDays", 6, 91, 30)]
    [InlineData("Subscription_RenewalReminderDaysBefore", -1, 15, 0)]
    public async Task Admin_NewSettings_RejectOutOfRange_ThenSave(string key, int tooLow, int tooHigh, int valid)
    {
        var client = await factory.ClientForNewUserAsync(UserRole.Administrator);
        Task<HttpResponseMessage> Put(int value) => client.PutAsJsonAsync($"{Url}/{key}", new { value, version = 1, reason = "Thử" });

        Assert.Equal(HttpStatusCode.BadRequest, (await Put(tooLow)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(tooHigh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(valid)).StatusCode);
    }

    [Fact]
    public async Task MaxConcurrentAiStories_ChangesTheCapacityApiImmediately()
    {
        const string key = "Story_MaxConcurrentAiStories";
        const string capacityUrl = "/api/v1/ai-generation/capacity";
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var creator = await factory.ClientForNewUserAsync(UserRole.ContentCreator);
        Assert.Equal(2, (await AdminApi.GetDataAsync(creator, capacityUrl)).GetProperty("limit").GetInt32());

        foreach (var value in new[] { 0, 6 })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"{Url}/{key}", new { value, version = 1, reason = "Thử" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Url}/{key}", new { value = 4, version = 1, reason = "Thử" })).StatusCode);

        Assert.Equal(4, (await AdminApi.GetDataAsync(creator, capacityUrl)).GetProperty("limit").GetInt32());
    }

    [Theory]
    [InlineData(UserRole.Moderator)]
    [InlineData(UserRole.User)]
    [InlineData(UserRole.ContentCreator)]
    public async Task OtherRoles_AreForbidden(UserRole role) =>
        await AssertDenied(await factory.ClientForNewUserAsync(role), HttpStatusCode.Forbidden);

    [Fact]
    public async Task Anonymous_IsUnauthorized() => await AssertDenied(factory.CreateClient(), HttpStatusCode.Unauthorized);

    private static async Task AssertDenied(HttpClient client, HttpStatusCode expected)
    {
        const string key = "Moderation_ClaimTimeoutHours";
        Assert.Equal(expected, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(expected, (await client.GetAsync($"{Url}/{key}/history")).StatusCode);
        Assert.Equal(expected, (await client.PutAsJsonAsync($"{Url}/{key}", new { value = 3, version = 1, reason = "Thử" })).StatusCode);
    }
}
