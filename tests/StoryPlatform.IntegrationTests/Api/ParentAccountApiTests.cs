using System.Text.Json;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class ParentAccountApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task ParentsWithChildren_AreFilteredAndSorted_AndDetailHidesChildNames()
    {
        var two = await factory.AddUserAsync(UserRole.User);
        var one = await factory.AddUserAsync(UserRole.User);
        var none = await factory.AddUserAsync(UserRole.User);
        await ApiSeed.ChildAsync(factory, two.Id);
        await ApiSeed.ChildAsync(factory, two.Id);
        await ApiSeed.ChildAsync(factory, one.Id);
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        var with = await AdminApi.GetDataAsync(admin, "/api/v1/admin/parents?hasChildren=true");
        var without = await AdminApi.GetDataAsync(admin, "/api/v1/admin/parents?hasChildren=false");
        var detail = await AdminApi.GetDataAsync(admin, $"/api/v1/admin/parents/{two.Id}");

        Assert.Equal([two.Id, one.Id], Ids(with));
        Assert.Equal([none.Id], Ids(without));
        Assert.Equal(2, detail.GetProperty("childProfiles").GetArrayLength());
        Assert.DoesNotContain("Bé Mây", detail.GetRawText());
        Assert.DoesNotContain("nickname", detail.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    private static int[] Ids(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetInt32()).ToArray();
}
