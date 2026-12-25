using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>
/// Luồng 2, 2f qua HTTP thật: Creator chỉ thấy và chỉ mua được Gói Creator; khi Paid được cộng lượt AI và lượt gửi duyệt.
/// </summary>
public sealed class CreatorPackApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const int ReadingPlanId = 2;
    private const int CreatorPackPlanId = 5;

    [Fact]
    public async Task Creator_BuysMonthlyPlan_ThenAddOn_SeesPlanAndCredits()
    {
        var (monthlyId, addOnId) = await AddCreatorPlansAsync();
        var creator = factory.ClientFor(await factory.AddUserAsync(UserRole.ContentCreator));

        var plans = (await AdminApi.GetDataAsync(creator, "/api/v1/Payment/plans")).EnumerateArray().ToList();
        Assert.DoesNotContain(plans, plan => plan.GetProperty("planType").GetString() == "CreatorPack");
        Assert.Equal("New", plans.Single(plan => plan.GetProperty("id").GetInt32() == monthlyId).GetProperty("changeType").GetString());
        Assert.False(plans.Single(plan => plan.GetProperty("id").GetInt32() == addOnId).GetProperty("isPurchasable").GetBoolean());

        var before = await AdminApi.GetDataAsync(creator, "/api/v1/TokenQuota/creator/me");
        Assert.Equal((2, 5), (Total(before, "aiCredits"), Total(before, "submitCredits")));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("plan").ValueKind);

        Assert.Equal(HttpStatusCode.Forbidden, (await BuyAsync(creator, ReadingPlanId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await BuyAsync(creator, CreatorPackPlanId)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await BuyAsync(creator, addOnId)).StatusCode);

        var monthly = await AdminApi.PostDataAsync(creator, "/api/v1/Payment/transactions", new { planId = monthlyId }, HttpStatusCode.Created);
        await SendWebhookAsync(monthly, 129000);
        await SendWebhookAsync(monthly, 129000);   // gửi lại: không cộng hai lần
        var addOn = await AdminApi.PostDataAsync(creator, "/api/v1/Payment/transactions", new { planId = addOnId }, HttpStatusCode.Created);
        await SendWebhookAsync(addOn, 19000);

        var after = await AdminApi.GetDataAsync(creator, "/api/v1/TokenQuota/creator/me");
        Assert.Equal(("Gói Creator", "CreatorMonthly"),
            (after.GetProperty("plan").GetProperty("planName").GetString(), after.GetProperty("plan").GetProperty("planType").GetString()));
        Assert.Equal("2+3+0+0=5", Balance(after, "aiCredits"));
        Assert.Equal("5+10+5+0=20", Balance(after, "submitCredits"));

        var history = await AdminApi.GetDataAsync(creator, "/api/v1/Payment/transactions/me");
        Assert.Equal(["AddOn:Paid", "CreatorMonthly:Paid"], history.GetProperty("items").EnumerateArray()
            .Select(item => $"{item.GetProperty("planType").GetString()}:{item.GetProperty("status").GetString()}").Order());
    }

    [Fact]
    public async Task Creator_OldPackPendingBeforeSwitch_StillGetsNonExpiringCredits()
    {
        var account = await factory.AddUserAsync(UserRole.ContentCreator);
        var creator = factory.ClientFor(account);
        var code = "SEPAY" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var id = await factory.WithDbAsync(async db =>
        {
            var pending = new PaymentTransaction
            {
                PlanId = CreatorPackPlanId, PayerUserId = account.Id, TransactionCode = code, Amount = 99000, AiCredits = 6,
                SubmitCredits = 20, Status = PaymentStatus.Pending, ExpiresAt = DateTime.UtcNow.AddMinutes(10)
            };
            db.PaymentTransactions.Add(pending);
            await db.SaveChangesAsync();
            return pending.Id;
        });

        await SendWebhookAsync(JsonSerializer.SerializeToElement(new { transactionCode = code, id }), 99000);

        var quota = await AdminApi.GetDataAsync(creator, "/api/v1/TokenQuota/creator/me");
        Assert.Equal(JsonValueKind.Null, quota.GetProperty("plan").ValueKind);
        Assert.Equal(("2+0+0+6=8", "5+0+0+20=25"), (Balance(quota, "aiCredits"), Balance(quota, "submitCredits")));
        Assert.True(await factory.WithDbAsync(db => db.CreditLots
            .Where(lot => lot.PaymentId == id).AllAsync(lot => lot.ExpiresAt == null)));
    }

    // Database test lấy gói từ HasData (bản trước migration AddMonthlyPlanLineup) nên tự thêm gói mới.
    private Task<(int MonthlyId, int AddOnId)> AddCreatorPlansAsync() => factory.WithDbAsync(async db =>
    {
        var monthly = new SubscriptionPlan
        {
            Name = "Gói Creator", PlanType = PlanType.CreatorMonthly, Audience = PlanAudience.Creator,
            PriceVnd = 129000, AiCredits = 3, SubmitCredits = 10
        };
        var addOn = new SubscriptionPlan
        {
            Name = "Thêm lượt gửi duyệt", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 19000, SubmitCredits = 5
        };
        db.SubscriptionPlans.AddRange(monthly, addOn);
        await db.SaveChangesAsync();
        return (monthly.Id, addOn.Id);
    });

    private static Task<HttpResponseMessage> BuyAsync(HttpClient client, int planId) =>
        client.PostAsJsonAsync("/api/v1/Payment/transactions", new { planId });

    /// <summary>Miễn phí tháng + trong gói + mua thêm + mua một lần trước đây = tổng.</summary>
    private static string Balance(JsonElement quota, string kind)
    {
        int Value(string name) => quota.GetProperty(kind).GetProperty(name).GetInt32();
        return $"{Value("monthlyRemaining")}+{Value("planRemaining")}+{Value("addOnRemaining")}+{Value("purchasedRemaining")}={Value("totalRemaining")}";
    }

    [Fact]
    public async Task Parent_NeitherSeesNorBuysCreatorPlans()
    {
        var (monthlyId, _) = await AddCreatorPlansAsync();
        var parent = await factory.ClientForNewUserAsync(UserRole.User);

        var plans = await AdminApi.GetDataAsync(parent, "/api/v1/Payment/plans");
        Assert.DoesNotContain(plans.EnumerateArray(), plan => plan.GetProperty("audience").GetString() == "Creator");
        Assert.Equal(HttpStatusCode.Forbidden, (await BuyAsync(parent, monthlyId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.GetAsync("/api/v1/TokenQuota/creator/me")).StatusCode);
    }

    [Fact]
    public async Task CreatorNotYetApproved_CannotBuyACreatorPlan()
    {
        var (monthlyId, _) = await AddCreatorPlansAsync();
        var pending = await factory.AddUserAsync(UserRole.ContentCreator, status: AccountStatus.Registered);

        var response = await factory.ClientFor(pending).PostAsJsonAsync("/api/v1/Payment/transactions", new { planId = monthlyId });

        // Tài khoản chưa Active bị chặn ngay ở bước xác thực (401); dịch vụ thanh toán còn tự chặn thêm (403).
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        Assert.Equal(0, await factory.WithDbAsync(db => db.PaymentTransactions.CountAsync(item => item.PayerUserId == pending.Id)));
    }

    private static int Total(JsonElement quota, string kind) =>
        quota.GetProperty(kind).GetProperty("totalRemaining").GetInt32();

    private async Task SendWebhookAsync(JsonElement transaction, int amount)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/Payment/webhook/sepay")
        {
            Content = JsonContent.Create(new
            {
                content = $"CK {transaction.GetProperty("transactionCode").GetString()}",
                transferAmount = amount,
                referenceCode = $"FT-CP-{transaction.GetProperty("id").GetInt32()}"
            })
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Apikey {ApiFactory.WebhookApiKey}");
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().SendAsync(request)).StatusCode);
    }
}
