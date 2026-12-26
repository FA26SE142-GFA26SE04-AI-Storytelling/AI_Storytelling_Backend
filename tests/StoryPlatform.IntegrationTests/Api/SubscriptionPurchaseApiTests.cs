using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Common.Security;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>
/// Luồng 2 đợt 1 qua HTTP thật: xem gói → tạo giao dịch → webhook SePay → chu kỳ gói và sổ lượt → lịch sử.
/// Gói Đọc (2), Gói Sáng tạo (3) và Add-on (4) đến từ seed HasData.
/// </summary>
public sealed class SubscriptionPurchaseApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const int ReadingPlanId = 2;
    private const int CreativePlanId = 3;
    private const int AddOnPlanId = 4;

    [Fact]
    public async Task Parent_BuysCreativeThenAddOn_GetsCycleAndCredits_AndSeesOnlyOwnHistory()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);

        var plans = await GetDataAsync(client, "/api/v1/Payment/plans");
        Assert.Equal(
            ["Reading:49000:0:True", "Creative:99000:4:True", "AddOn:29000:2:False"],
            plans.EnumerateArray().Select(plan =>
                $"{plan.GetProperty("planType").GetString()}:{plan.GetProperty("priceVnd").GetInt32()}:" +
                $"{plan.GetProperty("aiCredits").GetInt32()}:{plan.GetProperty("isPurchasable").GetBoolean()}"));

        // Chưa có gói thì chưa mua được Add-on.
        Assert.Equal(HttpStatusCode.Conflict, (await CreateTransactionAsync(client, AddOnPlanId)).StatusCode);

        var creative = await CreatePendingAsync(client, CreativePlanId);
        Assert.Equal((99000, "Pending"), (creative.GetProperty("amount").GetInt32(), creative.GetProperty("status").GetString()));
        // Mỗi tài khoản chỉ có 1 giao dịch gói chờ thanh toán.
        Assert.Equal(HttpStatusCode.Conflict, (await CreateTransactionAsync(client, ReadingPlanId)).StatusCode);

        await SendWebhookAsync(creative, 99000, "FT-CREATIVE");

        var quota = await GetDataAsync(client, "/api/v1/TokenQuota/me");
        Assert.Equal("Creative", quota.GetProperty("plan").GetProperty("planType").GetString());
        Assert.Equal((4, 0, 4), Credits(quota));
        var cycleEnd = quota.GetProperty("plan").GetProperty("endAt").GetDateTime();
        Assert.Equal(
            quota.GetProperty("plan").GetProperty("startAt").GetDateTime().AddMonths(1), cycleEnd);

        var addOn = await CreatePendingAsync(client, AddOnPlanId);
        await SendWebhookAsync(addOn, 29000, "FT-ADDON");

        quota = await GetDataAsync(client, "/api/v1/TokenQuota/me");
        Assert.Equal((4, 2, 6), Credits(quota));
        Assert.Equal(cycleEnd, quota.GetProperty("plan").GetProperty("endAt").GetDateTime());

        // Webhook gửi lại cho giao dịch đã Paid không cộng thêm.
        await SendWebhookAsync(creative, 99000, "FT-CREATIVE");
        await SendWebhookAsync(addOn, 29000, "FT-ADDON");
        Assert.Equal((4, 2, 6), Credits(await GetDataAsync(client, "/api/v1/TokenQuota/me")));

        var history = await GetDataAsync(client, "/api/v1/Payment/transactions/me");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            ["AddOn:Paid", "Creative:Paid"],
            history.GetProperty("items").EnumerateArray().Select(item =>
                $"{item.GetProperty("planType").GetString()}:{item.GetProperty("status").GetString()}"));
        Assert.All(
            history.GetProperty("items").EnumerateArray(),
            item => Assert.Equal(JsonValueKind.Null, item.GetProperty("qrCodeUrl").ValueKind));

        var otherParent = await factory.ClientForNewUserAsync(UserRole.User);
        var otherHistory = await GetDataAsync(otherParent, "/api/v1/Payment/transactions/me");
        Assert.Equal(0, otherHistory.GetProperty("totalCount").GetInt32());

        await factory.WithDbAsync(async db =>
        {
            var subscription = await db.UserSubscriptions.SingleAsync(item => item.UserId == parent.Id);
            Assert.Equal((SubscriptionStatus.Active, CreativePlanId), (subscription.Status, subscription.PlanId));
            var addOnPayment = await db.PaymentTransactions.SingleAsync(item => item.PayerUserId == parent.Id && item.PlanId == AddOnPlanId);
            var lots = await db.CreditLots.Where(lot => lot.UserId == parent.Id).OrderBy(lot => lot.Id).ToListAsync();
            Assert.Equal(
                [(CreditSource.Cycle, 4, (DateTime?)subscription.EndAt), (CreditSource.AddOn, 2, (DateTime?)addOnPayment.PaidAt!.Value.AddDays(90))],
                lots.Select(lot => (lot.Source, lot.Remaining, lot.ExpiresAt)));
        });
    }

    [Fact]
    public async Task PurchaseAddOn_WithQuantity_GrantsAllCredits()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        await SendWebhookAsync(await CreatePendingAsync(client, ReadingPlanId), 49000, "FT-QTY-READ");
        var planId = await factory.WithDbAsync(async db =>
        {
            var plan = new SubscriptionPlan
            {
                Name = "Thêm truyện AI theo số lượng", PlanType = PlanType.AddOn, PriceVnd = 45000, AiCredits = 1, MaxQuantity = 20,
                QuantityDiscounts = """[{"minQuantity":3,"discountPercent":5}]"""
            };
            db.SubscriptionPlans.Add(plan);
            await db.SaveChangesAsync();
            return plan.Id;
        });
        try
        {
            var response = await client.PostAsJsonAsync("/api/v1/Payment/transactions", new { planId, quantity = 3 });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var payment = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            Assert.Equal((128000, 3, 5), (payment.GetProperty("amount").GetInt32(),
                payment.GetProperty("quantity").GetInt32(), payment.GetProperty("discountPercent").GetInt32()));

            await SendWebhookAsync(payment, 128000, "FT-QTY-AI");
            await SendWebhookAsync(payment, 128000, "FT-QTY-AI");

            Assert.Equal((0, 3, 3), Credits(await GetDataAsync(client, "/api/v1/TokenQuota/me")));
        }
        finally
        {
            // Test khác trong lớp so đúng danh sách gói đang bán.
            await factory.WithDbAsync(async db =>
            {
                (await db.SubscriptionPlans.SingleAsync(plan => plan.Id == planId)).IsActive = false;
                await db.SaveChangesAsync();
            });
        }
    }

    [Fact]
    public async Task PurchaseSubmitAddOn_WithQuantity_IncreasesParentQuota()
    {
        const string quotaUrl = "/api/v1/parent/community-stories/quota";
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        await SendWebhookAsync(await CreatePendingAsync(client, ReadingPlanId), 49000, "FT-SUBMIT-READ");
        var planId = await factory.WithDbAsync(async db =>
        {
            var plan = new SubscriptionPlan
            {
                Name = "Thêm lượt gửi duyệt theo số lượng", PlanType = PlanType.AddOn, PriceVnd = 19000, SubmitCredits = 5, MaxQuantity = 5,
                QuantityDiscounts = """[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]"""
            };
            db.SubscriptionPlans.Add(plan);
            await db.SaveChangesAsync();
            return plan.Id;
        });
        try
        {
            var before = await GetDataAsync(client, quotaUrl);
            Assert.Equal((2, 0, JsonValueKind.Null), (before.GetProperty("remaining").GetInt32(),
                before.GetProperty("purchasedRemaining").GetInt32(), before.GetProperty("purchasedExpiresAt").ValueKind));
            var aiBefore = await client.GetStringAsync("/api/v1/TokenQuota/me");

            var response = await client.PostAsJsonAsync("/api/v1/Payment/transactions", new { planId, quantity = 3 });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var payment = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            Assert.Equal(54000, payment.GetProperty("amount").GetInt32());
            await SendWebhookAsync(payment, 54000, "FT-SUBMIT");
            await SendWebhookAsync(payment, 54000, "FT-SUBMIT");

            var after = await GetDataAsync(client, quotaUrl);
            var paidAt = await factory.WithDbAsync(async db => (await db.PaymentTransactions
                .SingleAsync(item => item.PayerUserId == parent.Id && item.PlanId == planId)).PaidAt!.Value);
            Assert.Equal((17, 15), (after.GetProperty("remaining").GetInt32(), after.GetProperty("purchasedRemaining").GetInt32()));
            Assert.Equal(paidAt.AddDays(90), after.GetProperty("purchasedExpiresAt").GetDateTime(), TimeSpan.FromSeconds(1));
            Assert.Equal(aiBefore, await client.GetStringAsync("/api/v1/TokenQuota/me"));
        }
        finally
        {
            // Test khác trong lớp so đúng danh sách gói đang bán.
            await factory.WithDbAsync(async db =>
            {
                (await db.SubscriptionPlans.SingleAsync(plan => plan.Id == planId)).IsActive = false;
                await db.SaveChangesAsync();
            });
        }
    }

    [Fact]
    public async Task Parent_RenewsEarly_NextCycleIsScheduledRightAfterCurrentOne()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        await SendWebhookAsync(await CreatePendingAsync(client, ReadingPlanId), 49000, "FT-READ-1");

        await SendWebhookAsync(await CreatePendingAsync(client, ReadingPlanId), 49000, "FT-READ-2");

        var quota = await GetDataAsync(client, "/api/v1/TokenQuota/me");
        var plan = quota.GetProperty("plan");
        var next = quota.GetProperty("nextPlan");
        Assert.Equal(("Reading", "Reading"), (plan.GetProperty("planType").GetString(), next.GetProperty("planType").GetString()));
        Assert.Equal(plan.GetProperty("endAt").GetDateTime(), next.GetProperty("startAt").GetDateTime());
        Assert.Equal(0, quota.GetProperty("totalRemaining").GetInt32());
    }

    [Fact]
    public async Task Child_WhenReadingCycleExhausted_OpensLibraryStoryUsingScheduledCycle()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        using var parentClient = factory.ClientFor(parent);
        await SendWebhookAsync(await CreatePendingAsync(parentClient, ReadingPlanId), 49000, "FT-READ-OPEN-1");
        await SendWebhookAsync(await CreatePendingAsync(parentClient, ReadingPlanId), 49000, "FT-READ-OPEN-2");

        const string qrCode = "qr-reading-cycle-renewal";
        var storyId = await factory.WithDbAsync(async db =>
        {
            var active = await db.UserSubscriptions.SingleAsync(cycle =>
                cycle.UserId == parent.Id && cycle.Status == SubscriptionStatus.Active);
            var payment = await db.PaymentTransactions.SingleAsync(item => item.Id == active.PaymentId);
            payment.NewLibraryStoriesLimit = 1;
            payment.LibraryLimitRule = LibraryLimitRule.Opens;
            var credential = new ChildAccessCredential
            {
                ChildProfileId = child.Id, CreatedByUserId = parent.Id, AvatarId = "avatar-fox",
                EasyLoginSecretHash = TokenHasher.Hash(qrCode), EasyLoginCreatedAt = DateTime.UtcNow
            };
            var story = new Story
            {
                AuthorUserId = creator.Id, Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = StoryStatus.Ready, IsPublished = true, PublishedAt = DateTime.UtcNow,
                OutputMode = StoryOutputMode.ReadingMediaOnly, Title = "Truyện thư viện", AgeBand = "6-8", Language = "vi"
            };
            db.ChildAccessCredentials.Add(credential);
            db.Stories.Add(story);
            await db.SaveChangesAsync();

            var version = new StoryVersion
            {
                StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = story.Title, Content = "Nội dung đọc."
            };
            version.AuthoringMetadata.StoryId = story.Id;
            db.StoryVersions.Add(version);
            await db.SaveChangesAsync();
            db.ReadingSessions.Add(new ReadingSession
            {
                ChildProfileId = child.Id, StoryId = story.Id, StoryVersionId = version.Id,
                ChildAccessCredentialId = credential.Id, Status = SessionStatus.Completed,
                StartedAt = active.StartAt, CompletedAt = DateTime.UtcNow
            });
            return story.Id;
        });

        using var childClient = factory.CreateClient();
        var login = await childClient.PostAsJsonAsync("/api/v1/ChildAccessCredential/easylogin/login", new { secret = qrCode });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var data = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        childClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            data.GetProperty("accessToken").GetString());

        var response = await childClient.PostAsJsonAsync("/api/v1/child/reading/sessions", new { storyId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await factory.WithDbAsync(async db =>
        {
            var cycles = await db.UserSubscriptions.Where(cycle => cycle.UserId == parent.Id)
                .OrderBy(cycle => cycle.Id).ToListAsync();
            Assert.Equal(new[] { SubscriptionStatus.Superseded, SubscriptionStatus.Active }, cycles.Select(cycle => cycle.Status));
            Assert.Equal(1, await db.ReadingSessions.CountAsync(session =>
                session.ChildProfileId == child.Id && session.StartedAt >= cycles[1].StartAt));
        });
    }

    [Fact]
    public async Task Parent_UpgradesReadingToCreative_TakesEffectImmediately()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        await SendWebhookAsync(await CreatePendingAsync(client, ReadingPlanId), 49000, "FT-UP-1");

        await SendWebhookAsync(await CreatePendingAsync(client, CreativePlanId), 99000, "FT-UP-2");

        var quota = await GetDataAsync(client, "/api/v1/TokenQuota/me");
        Assert.Equal("Creative", quota.GetProperty("plan").GetProperty("planType").GetString());
        Assert.Equal(JsonValueKind.Null, quota.GetProperty("nextPlan").ValueKind);
        Assert.Equal((4, 0, 4), Credits(quota));
        await factory.WithDbAsync(async db => Assert.Equal(
            [SubscriptionStatus.Superseded, SubscriptionStatus.Active],
            await db.UserSubscriptions.Where(item => item.UserId == parent.Id).OrderBy(item => item.Id)
                .Select(item => item.Status).ToListAsync()));
    }

    [Fact]
    public async Task Webhook_ForExpiredPendingTransaction_Returns200_DoesNotApplyPlan_AdminCanMarkPaid()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var pending = await CreatePendingAsync(factory.ClientFor(parent), CreativePlanId);
        var id = pending.GetProperty("id").GetInt32();
        await factory.WithDbAsync(async db =>
        {
            var payment = await db.PaymentTransactions.SingleAsync(item => item.Id == id);
            payment.ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        });
        await SendWebhookAsync(pending, 99000, "FT-LATE");
        await factory.WithDbAsync(async db =>
        {
            Assert.Equal(PaymentStatus.Expired, (await db.PaymentTransactions.SingleAsync(item => item.Id == id)).Status);
            Assert.False(await db.UserSubscriptions.AnyAsync(item => item.UserId == parent.Id));
            Assert.True(await db.AuditLogs.AnyAsync(log => log.Action == "PaymentLateTransfer" && log.EntityId == id));
        });
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
        await AdminApi.PostDataAsync(admin, $"/api/v1/Payment/transactions/{id}/mark-paid", new { }, HttpStatusCode.OK);
        await factory.WithDbAsync(async db =>
        {
            Assert.Equal(PaymentStatus.Paid, (await db.PaymentTransactions.SingleAsync(item => item.Id == id)).Status);
            Assert.True(await db.UserSubscriptions.AnyAsync(item => item.UserId == parent.Id));
        });
    }

    [Fact]
    public async Task WrongAmount_LeavesAccountOnFreeTier()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var client = factory.ClientFor(parent);
        var creative = await CreatePendingAsync(client, CreativePlanId);

        await SendWebhookAsync(creative, 90000, "FT-MISMATCH");

        var quota = await GetDataAsync(client, "/api/v1/TokenQuota/me");
        Assert.Equal(JsonValueKind.Null, quota.GetProperty("plan").ValueKind);
        Assert.Equal(0, quota.GetProperty("totalRemaining").GetInt32());
        var history = await GetDataAsync(client, "/api/v1/Payment/transactions/me");
        Assert.Equal("MismatchAmount", history.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(UserRole.Administrator)]
    [InlineData(UserRole.ContentCreator)]
    public async Task MyQuota_IsParentOnly(UserRole role)
    {
        var client = await factory.ClientForNewUserAsync(role);

        var response = await client.GetAsync("/api/v1/TokenQuota/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task RemovedQuotaConfigEndpoints_AreGone()
    {
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        var response = await admin.GetAsync("/api/v1/TokenQuota/config");

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
    }

    private static (int Cycle, int AddOn, int Total) Credits(JsonElement quota) => (
        quota.GetProperty("cycleCredits").GetInt32(),
        quota.GetProperty("addOnCredits").GetInt32(),
        quota.GetProperty("totalRemaining").GetInt32());

    private static Task<HttpResponseMessage> CreateTransactionAsync(HttpClient client, int planId) =>
        client.PostAsJsonAsync("/api/v1/Payment/transactions", new { planId });

    private static async Task<JsonElement> CreatePendingAsync(HttpClient client, int planId)
    {
        var response = await CreateTransactionAsync(client, planId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private static async Task<JsonElement> GetDataAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private async Task SendWebhookAsync(JsonElement transaction, int amount, string referenceCode)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/Payment/webhook/sepay")
        {
            Content = JsonContent.Create(new
            {
                content = $"CK {transaction.GetProperty("transactionCode").GetString()} thanh toan",
                transferAmount = amount,
                referenceCode
            })
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Apikey {ApiFactory.WebhookApiKey}");

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
