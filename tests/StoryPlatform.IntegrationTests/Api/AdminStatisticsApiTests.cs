using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class AdminStatisticsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string BaseUrl = "/api/v1/AdminStatistics";
    private const string NovemberPeriod = "from=2026-11-01&to=2026-11-30";
    private const string RevenueUrl = BaseUrl + "/revenue?" + NovemberPeriod;

    [Theory]
    [InlineData("revenue")]
    [InlineData("users")]
    [InlineData("content")]
    [InlineData("creators")]
    [InlineData("credits")]
    public async Task Admin_CanCallEveryTab(string route)
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        var data = await AdminApi.GetDataAsync(admin, $"{BaseUrl}/{route}?{NovemberPeriod}");

        Assert.Equal("day", data.GetProperty("groupBy").GetString());
    }

    [Theory]
    [InlineData(UserRole.Moderator)]
    [InlineData(UserRole.ContentCreator)]
    [InlineData(UserRole.User)]
    public async Task NonAdmin_IsDenied(UserRole role)
    {
        using var client = await factory.ClientForNewUserAsync(role);

        using var response = await client.GetAsync(RevenueUrl);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_IsUnauthorized()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(RevenueUrl);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EndBeforeStart_Returns400WithMessage()
    {
        await AssertBadRequestAsync(
            $"{BaseUrl}/revenue?from=2026-11-30&to=2026-11-01",
            "PeriodEnd không được trước PeriodStart.");
    }

    [Fact]
    public async Task DayBucketsForOneYear_Returns400WithMessage()
    {
        await AssertBadRequestAsync(
            $"{BaseUrl}/revenue?from=2026-01-01&to=2026-12-31&groupBy=day",
            "Khoảng thời gian quá dài để xem theo đơn vị này, hãy chọn tuần hoặc tháng.");
    }

    [Fact]
    public async Task RepeatedArrayParams_AreBound()
    {
        const int readingPlanId = 2;
        const int creativePlanId = 3;
        const string url = BaseUrl + "/revenue?from=2031-11-01&to=2031-11-30";
        var paidAt = new DateTime(2031, 11, 15, 12, 0, 0, DateTimeKind.Utc);
        var payer = await factory.AddUserAsync(UserRole.User);
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        await factory.WithDbAsync(db =>
        {
            db.AddRange(
                PaidTransaction(readingPlanId, "SEPAYADMINSTATSREAD", 49000),
                PaidTransaction(creativePlanId, "SEPAYADMINSTATSCREATE", 99000));
            return Task.CompletedTask;
        });

        var bothPlans = await AdminApi.GetDataAsync(admin, $"{url}&planIds={readingPlanId}&planIds={creativePlanId}");
        var readingOnly = await AdminApi.GetDataAsync(admin, $"{url}&planIds={readingPlanId}");

        Assert.Equal(2m, PaidTransactions(bothPlans));
        Assert.Equal(1m, PaidTransactions(readingOnly));

        PaymentTransaction PaidTransaction(int planId, string code, int amount) => new()
        {
            PlanId = planId,
            PayerUserId = payer.Id,
            TransactionCode = code,
            Amount = amount,
            Status = PaymentStatus.Paid,
            PaidAt = paidAt,
            ExpiresAt = paidAt.AddMinutes(30)
        };
    }

    [Fact]
    public async Task Compare_ReturnsPreviousPeriod()
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        var data = await AdminApi.GetDataAsync(admin, $"{RevenueUrl}&compare=true");

        Assert.Equal(JsonValueKind.Object, data.GetProperty("previousPeriod").ValueKind);
    }

    private async Task AssertBadRequestAsync(string url, string expectedMessage)
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedMessage, body.GetProperty("message").GetString());
    }

    private static decimal PaidTransactions(JsonElement data) =>
        data.GetProperty("summary").GetProperty("paidTransactions").GetProperty("value").GetDecimal();
}
