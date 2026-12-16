using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>
/// Xóa hẳn bản nháp truyện AI của Creator trên toàn bộ mô hình EF và khóa ngoại thật: yêu cầu tạo truyện và job dàn ý
/// trỏ vòng vào nhau nên bước xóa phải gỡ liên kết trước rồi xóa đúng các bản ghi đó.
/// </summary>
public sealed class CreatorStoryTrashApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Url = "/api/v1/creator/stories";

    private sealed record Seeded(UserAccount Creator, int StoryId, int CreditUsageId);

    /// <summary>Truyện AI dừng ở bước duyệt dàn ý, đủ các bản ghi mà luồng tạo truyện thật ghi xuống.</summary>
    private async Task<Seeded> AiDraftAsync(bool withContent = false)
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        return await factory.WithDbAsync(async db =>
        {
            var story = new Story
            {
                AuthorUserId = creator.Id, Scope = StoryScope.Creator, Source = StorySource.Ai,
                Status = StoryStatus.OutlineReview, Title = "Thỏ Nâu", Language = "vi"
            };
            var lot = new CreditLot
            {
                UserId = creator.Id, CreditType = CreditType.AI, Source = CreditSource.AddOn, Total = 8, Remaining = 7
            };
            db.AddRange(story, lot);
            await db.SaveChangesAsync();

            var request = new StoryGenerationRequest
            {
                StoryId = story.Id, SubmittedByUserId = creator.Id, IdempotencyKey = $"trash-{story.Id}",
                InputFingerprint = "input", ContextFingerprint = "context", ContextSnapshotJson = "{}",
                AcceptedInputJson = "{}", Status = GenerationInputStatus.InputAccepted
            };
            var version = new StoryVersion
            {
                StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = "Thỏ Nâu", Content = "Nội dung"
            };
            var held = new CreditUsage
            {
                UserId = creator.Id, LotId = lot.Id, Amount = 1, StoryId = story.Id,
                Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000
            };
            db.AddRange(request, version, held);
            await db.SaveChangesAsync();

            var outline = new StoryGenerationJob
            {
                StoryId = story.Id, GenerationRequestId = request.Id, StoryVersionId = version.Id,
                RequestedByUserId = creator.Id, Operation = GenerationJobOperation.GenerateOutline,
                Status = GenerationJobStatus.Completed, StartedAt = DateTime.UtcNow, CompletedAt = DateTime.UtcNow
            };
            db.Add(outline);
            await db.SaveChangesAsync();
            request.HandoffJobId = outline.Id;
            db.Add(new StoryAiTokenUsage
            {
                StoryId = story.Id, GenerationJobId = outline.Id, CreditUsageId = held.Id,
                Endpoint = "api/ai/outline", HttpStatus = 200, InputTokens = 4760
            });

            if (withContent)
            {
                db.Add(new StoryGenerationJob
                {
                    StoryId = story.Id, GenerationRequestId = request.Id, ParentJobId = outline.Id,
                    BaseStoryVersionId = version.Id, StoryVersionId = version.Id, RequestedByUserId = creator.Id,
                    Operation = GenerationJobOperation.GenerateContent, Status = GenerationJobStatus.Completed,
                    StartedAt = DateTime.UtcNow, CompletedAt = DateTime.UtcNow
                });
                var scene = new StoryScene { StoryVersionId = version.Id, TextRangeEnd = 8, SceneText = "Nội dung" };
                db.Add(scene);
                await db.SaveChangesAsync();
                db.Add(new StorySegment { StorySceneId = scene.Id, SegmentOrder = 1, EndOffset = 8, TextContent = "Nội dung" });
            }

            return new Seeded(creator, story.Id, held.Id);
        });
    }

    private Task AssertPurgedAsync(Seeded seeded) => factory.WithDbAsync(async db =>
    {
        Assert.False(await db.Stories.IgnoreQueryFilters().AnyAsync(s => s.Id == seeded.StoryId));
        Assert.False(await db.Set<StoryGenerationRequest>().IgnoreQueryFilters().AnyAsync(r => r.StoryId == seeded.StoryId));
        Assert.False(await db.Set<StoryGenerationJob>().IgnoreQueryFilters().AnyAsync(j => j.StoryId == seeded.StoryId));
        Assert.False(await db.StoryVersions.IgnoreQueryFilters().AnyAsync(v => v.StoryId == seeded.StoryId));
        // Lịch sử lượt vẫn còn và vẫn là đã trừ, chỉ không trỏ tới truyện nữa.
        var usage = await db.Set<CreditUsage>().SingleAsync(u => u.Id == seeded.CreditUsageId);
        Assert.Null(usage.StoryId);
        Assert.NotNull(usage.ConsumedAt);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteFromTrash_AiDraft_RemovesStoryAndKeepsChargedCredit(bool withContent)
    {
        var seeded = await AiDraftAsync(withContent);
        var client = factory.ClientFor(seeded.Creator);
        var trashed = await client.PostAsync($"{Url}/{seeded.StoryId}/trash", null);
        Assert.True(trashed.StatusCode == HttpStatusCode.OK, await trashed.Content.ReadAsStringAsync());

        var deleted = await client.DeleteAsync($"{Url}/trash/{seeded.StoryId}");

        Assert.True(deleted.StatusCode == HttpStatusCode.OK, await deleted.Content.ReadAsStringAsync());
        await AssertPurgedAsync(seeded);
    }

    [Fact]
    public async Task PurgeExpired_AiDraftsStuckByEarlierFailure_AreAllRemoved()
    {
        var first = await AiDraftAsync();
        var second = await AiDraftAsync();
        foreach (var seeded in new[] { first, second })
        {
            var trashed = await factory.ClientFor(seeded.Creator).PostAsync($"{Url}/{seeded.StoryId}/trash", null);
            Assert.True(trashed.StatusCode == HttpStatusCode.OK, await trashed.Content.ReadAsStringAsync());
            // Lần xóa trước đã đánh dấu bắt đầu xóa rồi lỗi.
            await factory.WithDbAsync(async db =>
                (await db.Stories.SingleAsync(s => s.Id == seeded.StoryId)).TrashPurgeStartedAt = DateTime.UtcNow);
        }

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IStoryTrashExpirationService>()
                .PurgeExpiredAsync(DateTime.UtcNow.AddDays(16));

        await AssertPurgedAsync(first);
        await AssertPurgedAsync(second);
    }
}
