using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.Security;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>
/// Ngân sách token mỗi lượt tạo truyện AI qua HTTP thật: chủ truyện xem được ngân sách và dùng thêm 1 lượt khi đã hết.
/// </summary>
public sealed class StoryAiBudgetApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string Url(int storyId) => $"/api/v1/stories/{storyId}/ai-budget";

    private sealed record Seeded(UserAccount Owner, Story Story, CreditUsage Held);

    /// <summary>Truyện của phụ huynh đang giữ 1 lượt với ngân sách 10000 token, đã dùng <paramref name="usedTokens"/>.</summary>
    private async Task<Seeded> ParentStoryAsync(int usedTokens, int spareCredits = 1, int? tokenBudget = 10000)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var story = await ApiSeed.ParentStoryAsync(factory, parent.Id, child.Id, StoryStatus.OutlineReview);
        return new Seeded(parent, story, await HoldAsync(parent.Id, story.Id, usedTokens, spareCredits, tokenBudget));
    }

    private async Task<Seeded> CreatorStoryAsync(int usedTokens, int spareCredits = 1)
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var story = await factory.WithDbAsync(async db =>
        {
            var created = new Story
            {
                AuthorUserId = creator.Id, Scope = StoryScope.Creator, Source = StorySource.Ai,
                Status = StoryStatus.OutlineReview, Title = "Mèo con", Language = "vi"
            };
            db.Stories.Add(created);
            await db.SaveChangesAsync();
            return created;
        });
        return new Seeded(creator, story, await HoldAsync(creator.Id, story.Id, usedTokens, spareCredits, 10000));
    }

    private Task<CreditUsage> HoldAsync(int userId, int storyId, int usedTokens, int spareCredits, int? tokenBudget) =>
        factory.WithDbAsync(async db =>
        {
            var lot = new CreditLot
            {
                UserId = userId, CreditType = CreditType.AI, Source = CreditSource.AddOn,
                Total = spareCredits + 1, Remaining = spareCredits, ExpiresAt = DateTime.UtcNow.AddDays(30)
            };
            db.Add(lot);
            await db.SaveChangesAsync();
            var held = new CreditUsage
            {
                UserId = userId, LotId = lot.Id, Amount = 1, StoryId = storyId,
                Reason = CreditUsageReason.StoryRequest, TokenBudget = tokenBudget
            };
            db.Add(held);
            await db.SaveChangesAsync();
            if (usedTokens > 0)
            {
                db.Add(new StoryAiTokenUsage
                {
                    StoryId = storyId, CreditUsageId = held.Id, Endpoint = "api/ai/outline", HttpStatus = 200,
                    InputTokens = usedTokens
                });
                await db.SaveChangesAsync();
            }
            return held;
        });

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    [Fact]
    public async Task Get_OwnerParent_ReturnsBudget()
    {
        var seeded = await ParentStoryAsync(usedTokens: 2500);

        var data = await DataAsync(await factory.ClientFor(seeded.Owner).GetAsync(Url(seeded.Story.Id)));

        Assert.Equal((true, 10000, 2500L, 25, false, true),
            (data.GetProperty("hasBudget").GetBoolean(), data.GetProperty("budgetTokens").GetInt32(),
                data.GetProperty("usedTokens").GetInt64(), data.GetProperty("usedPercent").GetInt32(),
                data.GetProperty("exhausted").GetBoolean(), data.GetProperty("refundOnAbandon").GetBoolean()));
    }

    [Fact]
    public async Task Get_CreatorAuthor_ReturnsBudget()
    {
        var seeded = await CreatorStoryAsync(usedTokens: 4000);
        await AddJobsAsync(seeded, 1, GenerationJobStatus.Completed);

        var data = await DataAsync(await factory.ClientFor(seeded.Owner).GetAsync(Url(seeded.Story.Id)));

        Assert.Equal((40, false), (data.GetProperty("usedPercent").GetInt32(), data.GetProperty("refundOnAbandon").GetBoolean()));
    }

    private Task AddJobsAsync(Seeded seeded, int count, GenerationJobStatus status) => factory.WithDbAsync(async db =>
    {
        for (var i = 0; i < count; i++)
            db.Add(new StoryGenerationJob
            {
                StoryId = seeded.Story.Id, RequestedByUserId = seeded.Owner.Id, Operation = GenerationJobOperation.GenerateOutline,
                Status = status, StartedAt = DateTime.UtcNow, CompletedAt = DateTime.UtcNow,
                FailureSource = status == GenerationJobStatus.Failed ? GenerationFailureSource.System : null
            });
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Get_AfterFiveSystemFailures_ReturnsRetryTimeAndRefund()
    {
        var seeded = await ParentStoryAsync(usedTokens: 0);
        await AddJobsAsync(seeded, 5, GenerationJobStatus.Failed);

        var data = await DataAsync(await factory.ClientFor(seeded.Owner).GetAsync(Url(seeded.Story.Id)));

        Assert.True(data.GetProperty("refundOnAbandon").GetBoolean());
        var minutes = (data.GetProperty("retryAvailableAt").GetDateTime().ToUniversalTime() - DateTime.UtcNow).TotalMinutes;
        Assert.InRange(minutes, 55, 60.1);
    }

    [Fact]
    public async Task Get_OtherParent_IsForbidden_AndOtherCreator_IsNotFound()
    {
        var parentStory = await ParentStoryAsync(usedTokens: 0);
        var creatorStory = await CreatorStoryAsync(usedTokens: 0);

        var otherParent = await factory.ClientForNewUserAsync(UserRole.User);
        var otherCreator = await factory.ClientForNewUserAsync(UserRole.ContentCreator);

        Assert.Equal(HttpStatusCode.Forbidden, (await otherParent.GetAsync(Url(parentStory.Story.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherParent.PostAsync(Url(parentStory.Story.Id) + "/top-up", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherCreator.GetAsync(Url(creatorStory.Story.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherParent.GetAsync(Url(999999))).StatusCode);
    }

    [Fact]
    public async Task Get_NoToken_Returns401()
    {
        var seeded = await ParentStoryAsync(usedTokens: 0);

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Url(seeded.Story.Id))).StatusCode);
    }

    [Fact]
    public async Task ChildToken_IsRejected()
    {
        var seeded = await ParentStoryAsync(usedTokens: 0);
        var childProfileId = seeded.Story.ChildProfileId!.Value;
        // Phiên trẻ hợp lệ, để chứng minh chính policy mặc định chặn token trẻ (403), không phải do phiên sai (401).
        await factory.WithDbAsync(async db =>
        {
            var credential = new ChildAccessCredential
            {
                ChildProfileId = childProfileId, AvatarId = "avatar-default", CreatedByUserId = seeded.Owner.Id
            };
            db.ChildAccessCredentials.Add(credential);
            await db.SaveChangesAsync();
            db.ChildSessions.Add(new ChildSession
            {
                ChildProfileId = childProfileId, SessionKey = "child-session", LastActivityAt = DateTime.UtcNow,
                EntryMethod = ChildEntryMethod.EasyLogin, ChildAccessCredentialId = credential.Id
            });
        });
        string token;
        using (var scope = factory.Services.CreateScope())
            token = scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>().GenerateChildAccessToken(childProfileId, "child-session");
        var child = factory.CreateClient();
        child.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync(Url(seeded.Story.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsync(Url(seeded.Story.Id) + "/top-up", null)).StatusCode);
    }

    [Theory]
    [InlineData(10000, 0, true)]
    [InlineData(10000, 1, false)]
    [InlineData(4000, 0, false)]
    public async Task Get_OutOfCredits_OnlyWhenExhaustedAndNoCreditLeft(int usedTokens, int spareCredits, bool expected)
    {
        var seeded = await ParentStoryAsync(usedTokens, spareCredits);

        var data = await DataAsync(await factory.ClientFor(seeded.Owner).GetAsync(Url(seeded.Story.Id)));

        Assert.Equal(expected, data.GetProperty("outOfCredits").GetBoolean());
    }

    /// <summary>Creator chưa được cấp hạn mức tháng: xem ngân sách phải tính cả hạn mức đó, không báo hết lượt oan.</summary>
    [Fact]
    public async Task Get_CreatorMonthlyAllowanceNotGrantedYet_IsNotOutOfCredits()
    {
        var seeded = await CreatorStoryAsync(usedTokens: 10000, spareCredits: 0);

        var data = await DataAsync(await factory.ClientFor(seeded.Owner).GetAsync(Url(seeded.Story.Id)));

        Assert.True(data.GetProperty("exhausted").GetBoolean());
        Assert.False(data.GetProperty("outOfCredits").GetBoolean());
    }

    [Fact]
    public async Task TopUp_Exhausted_Returns200WithFreshBudget()
    {
        var seeded = await ParentStoryAsync(usedTokens: 10000);

        var data = await DataAsync(await factory.ClientFor(seeded.Owner).PostAsync(Url(seeded.Story.Id) + "/top-up", null));

        Assert.Equal((true, 0L, false), (data.GetProperty("hasBudget").GetBoolean(), data.GetProperty("usedTokens").GetInt64(),
            data.GetProperty("exhausted").GetBoolean()));
        var (old, held, remaining) = await factory.WithDbAsync(async db =>
        {
            var usages = db.Set<CreditUsage>().Where(usage => usage.StoryId == seeded.Story.Id).OrderBy(usage => usage.Id).ToList();
            var lot = await db.Set<CreditLot>().FindAsync(seeded.Held.LotId);
            return (usages[0], usages.Single(usage => usage.ConsumedAt == null && usage.RefundedAt == null), lot!.Remaining);
        });
        Assert.NotNull(old.ConsumedAt);
        Assert.NotEqual(old.Id, held.Id);
        Assert.Equal(0, remaining);
    }

    [Fact]
    public async Task TopUp_NotApplicable_Returns409WithCode()
    {
        var seeded = await ParentStoryAsync(usedTokens: 0, tokenBudget: null);

        var response = await factory.ClientFor(seeded.Owner).PostAsync(Url(seeded.Story.Id) + "/top-up", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("AI_TOKEN_BUDGET_NOT_APPLICABLE", body.GetRawText());
    }

    [Fact]
    public async Task TopUp_OutOfCredits_Returns409AndKeepsOldHold()
    {
        var seeded = await ParentStoryAsync(usedTokens: 10000, spareCredits: 0);

        var response = await factory.ClientFor(seeded.Owner).PostAsync(Url(seeded.Story.Id) + "/top-up", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var held = await factory.WithDbAsync(db => Task.FromResult(
            db.Set<CreditUsage>().Where(usage => usage.StoryId == seeded.Story.Id).ToList()));
        Assert.Null(Assert.Single(held).ConsumedAt);
    }
}
