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
    private const string OverviewUrl = BaseUrl + "/overview?" + NovemberPeriod;
    private const string LearningUrl = BaseUrl + "/learning?" + NovemberPeriod;
    private const string AiSafetyUrl = BaseUrl + "/ai-safety?" + NovemberPeriod;

    [Fact]
    public async Task AiCost_AdminOk_OthersForbidden()
    {
        const string url = BaseUrl + "/ai-cost?" + NovemberPeriod;
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{url}&compare=true&scopes=Parent&scopes=Creator");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(13, data.GetProperty("summary").EnumerateObject().Count());
        Assert.Equal(5, data.GetProperty("budgetUsage").GetArrayLength());
        Assert.Equal(["system", "user", "unknown"],
            data.GetProperty("failuresBySource").EnumerateArray().Select(row => row.GetProperty("key").GetString()));
        Assert.False(data.GetProperty("currentBudget").TryGetProperty("refundMaxUsedPercent", out _));
        Assert.Equal(30, data.GetProperty("previousSeries").GetArrayLength());
        Assert.Equal(250000, data.GetProperty("currentBudget").GetProperty("tokenBudgetPerCredit").GetInt32());

        foreach (var role in new[] { UserRole.Moderator, UserRole.User })
        {
            using var other = await factory.ClientForNewUserAsync(role);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(url)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task AiErrors_AdminOk_OthersForbidden_InvalidStepIs400()
    {
        const string url = BaseUrl + "/ai-errors?" + NovemberPeriod;
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync(
            $"{url}&compare=true&scopes=Parent&steps=Idea&steps=SafetyCheck&sources=System&sources=User");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(4, data.GetProperty("summary").EnumerateObject().Count());
        Assert.Equal(3, data.GetProperty("bySource").GetArrayLength());
        Assert.Equal(7, data.GetProperty("byStep").GetArrayLength());
        Assert.Equal(JsonValueKind.Array, data.GetProperty("rows").ValueKind);
        Assert.Equal(30, data.GetProperty("previousSeries").GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{url}&steps=Nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(BaseUrl + "/ai-errors")).StatusCode);

        foreach (var role in new[] { UserRole.Moderator, UserRole.User })
        {
            using var other = await factory.ClientForNewUserAsync(role);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(url)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task AiSafety_Admin_Returns200()
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{AiSafetyUrl}&compare=true&scopes=Parent&scopes=Creator");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var data = body.GetProperty("data");
        Assert.Equal(6, data.GetProperty("summary").EnumerateObject().Count());
        Assert.Equal(5, data.GetProperty("pipeline").GetArrayLength());
        Assert.Equal(6, data.GetProperty("byReportReason").GetArrayLength());
        Assert.Equal(30, data.GetProperty("previousSeries").GetArrayLength());
    }

    [Fact]
    public async Task AiSafety_Moderator_Returns403()
    {
        using var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        using var response = await moderator.GetAsync(AiSafetyUrl);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Learning_Admin_Returns200()
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{LearningUrl}&compare=true&ageBands=Age_6_8&ageBands=Age_9_10&storySources=Ai");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var data = body.GetProperty("data");
        Assert.Equal(5, data.GetProperty("summary").EnumerateObject().Count());
        Assert.Equal(5, data.GetProperty("byFeeling").GetArrayLength());
        Assert.Equal(4, data.GetProperty("quizScoreBands").GetArrayLength());
        Assert.Equal(30, data.GetProperty("previousSeries").GetArrayLength());
    }

    [Fact]
    public async Task Learning_Moderator_Returns403()
    {
        using var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        using var response = await moderator.GetAsync(LearningUrl);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Learning_InvalidAgeBand_Returns400()
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{LearningUrl}&ageBands=InvalidAgeBand");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Overview_Admin_Returns200()
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{OverviewUrl}&compare=true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var data = body.GetProperty("data");
        Assert.Equal(5, data.GetProperty("summary").EnumerateObject().Count());
        Assert.Equal(4, data.GetProperty("funnel").GetArrayLength());
        Assert.Equal(30, data.GetProperty("previousSeries").GetArrayLength());
        Assert.False(data.TryGetProperty("attention", out _));
    }

    [Fact]
    public async Task Overview_Moderator_Returns403()
    {
        using var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        using var response = await moderator.GetAsync(OverviewUrl);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Overview_NoToken_Returns401()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(OverviewUrl);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Overview_ToBeforeFrom_Returns400()
    {
        await AssertBadRequestAsync(
            $"{BaseUrl}/overview?from=2026-11-30&to=2026-11-01",
            "PeriodEnd không được trước PeriodStart.");
    }

    [Theory]
    [InlineData("users")]
    [InlineData("content")]
    [InlineData("credits")]
    public async Task OldRoutes_Return404(string route)
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{BaseUrl}/{route}?{NovemberPeriod}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("overview")]
    [InlineData("learning")]
    [InlineData("ai-safety")]
    [InlineData("revenue")]
    [InlineData("creators")]
    [InlineData("meta")]
    public async Task NewRoutes_Admin_Return200(string route)
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        var url = route == "meta" ? $"{BaseUrl}/{route}" : $"{BaseUrl}/{route}?{NovemberPeriod}";
        using var response = await admin.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (route != "meta")
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("day", body.GetProperty("data").GetProperty("groupBy").GetString());
        }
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

    [Fact]
    public async Task Revenue_Transactions_AdminSeesPayerName()
    {
        const string url = BaseUrl + "/revenue?from=2032-01-01&to=2032-01-31";
        var paidAt = new DateTime(2032, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var payer = await factory.AddUserAsync(UserRole.User);
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        await factory.WithDbAsync(db =>
        {
            db.Add(new PaymentTransaction
            {
                PlanId = 2, PayerUserId = payer.Id, TransactionCode = "SEPAYADMINSTATSLIST",
                Amount = 49000, Status = PaymentStatus.Paid, CreatedAt = paidAt, PaidAt = paidAt,
                ExpiresAt = paidAt.AddMinutes(30)
            });
            return Task.CompletedTask;
        });

        using var response = await admin.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var transactions = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("transactions");
        Assert.True(transactions.GetProperty("payersVisible").GetBoolean());
        Assert.Equal(1, transactions.GetProperty("totalCount").GetInt32());
        var row = Assert.Single(transactions.GetProperty("items").EnumerateArray());
        Assert.StartsWith("2032-01-15", row.GetProperty("paidAt").GetString());
        Assert.Equal(49000, row.GetProperty("amountVnd").GetInt32());
        Assert.Equal(string.IsNullOrWhiteSpace(payer.FullName) ? payer.Username : payer.FullName,
            row.GetProperty("payerName").GetString());
    }

    [Fact]
    public async Task Revenue_OldStatusesParam_IsIgnored()
    {
        const string url = BaseUrl + "/revenue?from=2031-12-01&to=2031-12-31";
        var paidAt = new DateTime(2031, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        var payer = await factory.AddUserAsync(UserRole.User);
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        await factory.WithDbAsync(db =>
        {
            db.Add(new PaymentTransaction
            {
                PlanId = 2, PayerUserId = payer.Id, TransactionCode = "SEPAYADMINSTATSLEGACY",
                Amount = 49000, Status = PaymentStatus.Paid, CreatedAt = paidAt, PaidAt = paidAt,
                ExpiresAt = paidAt.AddMinutes(30)
            });
            return Task.CompletedTask;
        });

        var baseline = await AdminApi.GetDataAsync(admin, url);
        using var response = await admin.GetAsync($"{url}&statuses=Pending");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1m, PaidTransactions(baseline));
        Assert.Equal(baseline.GetProperty("summary").GetRawText(),
            body.GetProperty("data").GetProperty("summary").GetRawText());
    }

    [Fact]
    public async Task Meta_Admin_Returns200()
    {
        using var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        using var response = await admin.GetAsync($"{BaseUrl}/meta");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var data = body.GetProperty("data");
        Assert.True(DateOnly.TryParseExact(data.GetProperty("dataStartDate").GetString(), "yyyy-MM-dd", out var start));
        Assert.True(DateOnly.TryParseExact(data.GetProperty("today").GetString(), "yyyy-MM-dd", out var today));
        Assert.True(start <= today);
    }

    [Fact]
    public async Task Meta_Moderator_Returns403()
    {
        using var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        using var response = await moderator.GetAsync($"{BaseUrl}/meta");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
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
