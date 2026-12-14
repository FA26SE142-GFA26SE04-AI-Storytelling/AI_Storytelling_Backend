using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Outline.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using Store = StoryPlatform.UnitTests.OutlineServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests.Features.Outline;

/// <summary>Ngân sách token mỗi lượt: chặn thử lại sau hard block, chốt lượt khi từ chối dàn ý.</summary>
public sealed partial class OutlineServiceBranchTests
{
    private const string HardBlock = "MODERATION_HARD_BLOCK";

    [Fact]
    public async Task RetryInitial_AfterHardBlock_Throws409InputChangeRequired()
    {
        var store = OutlineServiceTests.Seed();
        var failed = store.Items<StoryGenerationJob>().Single();
        failed.Status = GenerationJobStatus.Failed;
        failed.ErrorCode = HardBlock;

        var error = await Assert.ThrowsAsync<ConflictException>(() => Service(store).RetryInitialAsync(1, 1, Retry("retry-key-0001")));

        Assert.Equal("OUTLINE_INPUT_CHANGE_REQUIRED", error.ErrorCode);
        Assert.Single(store.Items<StoryGenerationJob>());
    }

    [Theory]
    [InlineData("OUTLINE_GRAY_ZONE_UNRESOLVED")]
    [InlineData("OUTLINE_GENERATION_FAILED")]
    public async Task RetryInitial_AfterGrayZoneOrTechnicalFailure_IsAllowed(string errorCode)
    {
        var store = OutlineServiceTests.Seed();
        var failed = store.Items<StoryGenerationJob>().Single();
        failed.Status = GenerationJobStatus.Failed;
        failed.ErrorCode = errorCode;

        await Service(store).RetryInitialAsync(1, 1, Retry("retry-key-0001"));

        Assert.Contains(store.Items<StoryGenerationJob>(), job => job.OperationKey == "retry-key-0001");
    }

    [Fact]
    public async Task Regenerate_AfterHardBlockedRegeneration_Throws409InputChangeRequired()
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Seed(FailedRegeneration(50, HardBlock));

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.RegenerateAsync(1, 1, 1, Regenerate("regen-key-0001")));

        Assert.Equal("OUTLINE_INPUT_CHANGE_REQUIRED", error.ErrorCode);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), job => job.OperationKey == "regen-key-0001");
    }

    [Fact]
    public async Task Regenerate_AfterTechnicalFailure_IsAllowed()
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Seed(FailedRegeneration(50, "OUTLINE_GENERATION_FAILED"));

        await service.RegenerateAsync(1, 1, 1, Regenerate("regen-key-0001"));

        Assert.Contains(store.Items<StoryGenerationJob>(), job => job.OperationKey == "regen-key-0001");
    }

    [Fact]
    public async Task Regenerate_HardBlockOlderThanLatestOutlineJob_IsAllowed()
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Seed(FailedRegeneration(50, HardBlock));
        store.Seed(new StoryGenerationJob
        {
            Id = 51, StoryId = 1, RequestedByUserId = 1, Operation = GenerationJobOperation.RegenerateOutline,
            Status = GenerationJobStatus.Cancelled, OperationKey = "older-cancel-0001"
        });

        await service.RegenerateAsync(1, 1, 1, Regenerate("regen-key-0001"));

        Assert.Contains(store.Items<StoryGenerationJob>(), job => job.OperationKey == "regen-key-0001");
    }

    [Fact]
    public async Task Reject_BelowThreshold_Refunds()
    {
        var (store, service, _, _) = await ReadyAsync();
        var (lot, usage) = SeedBudgetedHold(store, usedTokens: 29999);

        await service.RejectAsync(1, 1, 1, new RejectOutlineRequestDto { Reason = "Không phù hợp" });

        Assert.NotNull(usage.RefundedAt);
        Assert.Null(usage.ConsumedAt);
        Assert.Equal(1, lot.Remaining);
    }

    [Fact]
    public async Task Reject_AtOrAboveThreshold_Consumes()
    {
        var (store, service, _, _) = await ReadyAsync();
        var (lot, usage) = SeedBudgetedHold(store, usedTokens: 30000);

        await service.RejectAsync(1, 1, 1, new RejectOutlineRequestDto { Reason = "Không phù hợp" });

        Assert.NotNull(usage.ConsumedAt);
        Assert.Null(usage.RefundedAt);
        Assert.Equal(0, lot.Remaining);
        Assert.Equal(StoryStatus.Rejected, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Reject_LegacyHold_StillRefunds()
    {
        var (store, service, _, _) = await ReadyAsync();
        var (lot, usage) = SeedBudgetedHold(store, usedTokens: 999999);
        usage.TokenBudget = null;

        await service.RejectAsync(1, 1, 1, new RejectOutlineRequestDto { Reason = "Không phù hợp" });

        Assert.NotNull(usage.RefundedAt);
        Assert.Equal(1, lot.Remaining);
    }

    private static StoryGenerationJob FailedRegeneration(int id, string errorCode) => new()
    {
        Id = id, StoryId = 1, RequestedByUserId = 1, Operation = GenerationJobOperation.RegenerateOutline,
        Stage = JobStage.OutlineFailed, Status = GenerationJobStatus.Failed, ErrorCode = errorCode,
        OperationKey = $"failed-regen-{id}"
    };

    /// <summary>Truyện 1 đang giữ 1 lượt, ngân sách 100000 token, đã dùng <paramref name="usedTokens"/>.</summary>
    private static (CreditLot Lot, CreditUsage Usage) SeedBudgetedHold(Store store, int usedTokens)
    {
        var lot = new CreditLot { Id = 900, UserId = 1, Total = 1, Remaining = 0, CreditType = CreditType.AI };
        var usage = new CreditUsage
        {
            Id = 901, UserId = 1, LotId = lot.Id, Amount = 1, StoryId = 1,
            Reason = CreditUsageReason.StoryRequest, TokenBudget = 100000
        };
        store.Seed(lot);
        store.Seed(usage);
        store.Seed(new StoryAiTokenUsage
        {
            Id = 902, StoryId = 1, CreditUsageId = usage.Id, Endpoint = "api/ai/outline", HttpStatus = 200,
            InputTokens = usedTokens, OutputTokens = 0
        });
        return (lot, usage);
    }
}
