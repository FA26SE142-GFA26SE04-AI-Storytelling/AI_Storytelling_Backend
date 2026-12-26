using System.Net;
using System.Net.Http.Json;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Trang quản lý trợ lý kể chuyện qua HTTP thật: phân quyền, bật/tắt kèm lý do, khóa phiên bản.</summary>
public sealed class AdminTaleOperationsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Url = "/api/v1/admin/tale-operations";
    private const string Switch = "/api/v1/admin/system-settings/Tale_Enabled";

    [Fact]
    public async Task Admin_TurnsTaleOff_WithAReason_AndSeesWhoAndWhy()
    {
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var client = factory.ClientFor(admin);
        var before = await AdminApi.GetDataAsync(client, $"{Url}?period=7d");
        // Môi trường test không mở Tale ở cấu hình deploy.
        Assert.Equal(("NotDeployed", true, 1, "7d"), (before.GetProperty("state").GetString(), before.GetProperty("enabled").GetBoolean(),
            before.GetProperty("version").GetInt32(), before.GetProperty("period").GetString()));
        Assert.Equal(0, before.GetProperty("turns").GetInt32());

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Switch, new { value = 0, version = 1, reason = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Switch, new { value = 2, version = 1, reason = "Thử" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Switch, new { value = 0, version = 1, reason = "Tale đáp sai nhiều" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(Switch, new { value = 0, version = 1, reason = "Người sửa sau" })).StatusCode);

        var after = await AdminApi.GetDataAsync(client, Url);
        Assert.Equal((false, 2), (after.GetProperty("enabled").GetBoolean(), after.GetProperty("version").GetInt32()));
        Assert.Equal((admin.FullName, "Tale đáp sai nhiều"), (after.GetProperty("lastChange").GetProperty("changedByName").GetString(),
            after.GetProperty("lastChange").GetProperty("reason").GetString()));
        Assert.Equal(2, (await AdminApi.GetDataAsync(client, $"{Switch}/history")).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task UnknownPeriod_IsBadRequest() =>
        Assert.Equal(HttpStatusCode.BadRequest,
            (await (await factory.ClientForNewUserAsync(UserRole.Administrator)).GetAsync($"{Url}?period=1y")).StatusCode);

    [Theory]
    [InlineData(UserRole.Moderator)]
    [InlineData(UserRole.User)]
    [InlineData(UserRole.ContentCreator)]
    public async Task OtherRoles_AreForbidden(UserRole role)
    {
        var client = await factory.ClientForNewUserAsync(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Switch, new { value = 0, version = 1, reason = "Thử" })).StatusCode);
    }

    [Fact]
    public async Task Anonymous_IsUnauthorized() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Url)).StatusCode);
}
