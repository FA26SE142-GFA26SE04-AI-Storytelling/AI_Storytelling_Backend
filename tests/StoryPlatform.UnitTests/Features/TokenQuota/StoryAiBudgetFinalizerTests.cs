using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.GenerationFailures;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.BackgroundServices;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.UnitTests.Features.TokenQuota;

/// <summary>
/// Ngân sách token mỗi lượt: job AI lỗi thì giữ lượt cho các lần thử lại; dàn ý ban đầu bị hard block thì chốt lượt.
/// Lượt cũ (không có ngân sách) vẫn được trả như trước.
/// </summary>
public sealed class StoryAiBudgetFinalizerTests
{
    private static CreatorManualMediaPersistenceTests.Db Db(SqliteConnection connection) => new(
        new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);

    private static async Task<SqliteConnection> SeedAsync(GenerationJobOperation operation, int? tokenBudget, int usedTokens)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("pg_advisory_xact_lock", (long _) => 0L);
        await using var db = Db(connection);
        await db.Database.EnsureCreatedAsync();
        db.Stories.Add(new Story { Id = 1, AuthorUserId = 10, Status = StoryStatus.Draft,
            AiActivityMode = AiActivityMode.FullCreation, AiActivityStartedAt = DateTime.UtcNow.AddMinutes(-1) });
        db.StoryVersions.Add(new StoryVersion { Id = 10, StoryId = 1, IsCurrent = true });
        db.StoryGenerationJobs.Add(new StoryGenerationJob { Id = 1, StoryId = 1, BaseStoryVersionId = 10,
            Operation = operation, Status = GenerationJobStatus.Processing, ConcurrencyToken = "owner", StartedAt = DateTime.UtcNow });
        db.Set<CreditLot>().Add(new CreditLot { Id = 20, UserId = 10, Total = 1, Remaining = 0 });
        db.Set<CreditUsage>().Add(new CreditUsage { Id = 30, UserId = 10, LotId = 20, StoryId = 1, Amount = 1,
            Reason = CreditUsageReason.StoryRequest, TokenBudget = tokenBudget });
        if (usedTokens > 0)
            db.Set<StoryAiTokenUsage>().Add(new StoryAiTokenUsage { Id = 40, StoryId = 1, GenerationJobId = 1, CreditUsageId = 30,
                Endpoint = "api/ai/outline", HttpStatus = 422, InputTokens = usedTokens });
        await db.SaveChangesAsync();
        return connection;
    }

    private static async Task<(CreditLot Lot, CreditUsage Usage)> FailAsync(
        SqliteConnection connection, bool outline, string errorCode, GenerationFailureSource? source = null)
    {
        var failure = source is null
            ? GenerationFailure.FromCode(errorCode)
            : new GenerationFailure(errorCode, source.Value, ["violence"]);
        using (var provider = new ServiceCollection().AddScoped<ApplicationDbContext>(_ => Db(connection))
                   .AddScoped<IUnitOfWork, UnitOfWork>().BuildServiceProvider())
        {
            var scopes = provider.GetRequiredService<IServiceScopeFactory>();
            if (outline) await new OutlineJobFailureFinalizer(scopes).MarkFailedAsync(1, "owner", failure);
            else await new ContentGenerationJobFailureFinalizer(scopes).MarkFailedAsync(1, "owner", failure);
        }

        await using var verify = Db(connection);
        Assert.Equal(GenerationJobStatus.Failed, (await verify.StoryGenerationJobs.SingleAsync()).Status);
        return (await verify.Set<CreditLot>().SingleAsync(), await verify.Set<CreditUsage>().SingleAsync());
    }

    [Fact]
    public async Task OutlineFailure_BudgetedHold_KeepsHold()
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateOutline, 100000, 5000);

        var (lot, usage) = await FailAsync(connection, outline: true, "OUTLINE_GENERATION_FAILED");

        Assert.Equal((0, (DateTime?)null, (DateTime?)null), (lot.Remaining, usage.RefundedAt, usage.ConsumedAt));
    }

    [Fact]
    public async Task OutlineFailure_LegacyHold_StillReleases()
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateOutline, null, 5000);

        var (lot, usage) = await FailAsync(connection, outline: true, "OUTLINE_GENERATION_FAILED");

        Assert.Equal(1, lot.Remaining);
        Assert.NotNull(usage.RefundedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(99999)]
    public async Task OutlineFailure_HardBlockCausedByUser_ChargesNow(int usedTokens)
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateOutline, 100000, usedTokens);

        var (lot, usage) = await FailAsync(connection, outline: true, "MODERATION_HARD_BLOCK", GenerationFailureSource.User);

        Assert.Equal(0, lot.Remaining);
        Assert.NotNull(usage.ConsumedAt);
        Assert.Null(usage.RefundedAt);
        Assert.Equal(CreditSettlement.AbandonedCharged, usage.Settlement);
    }

    [Fact]
    public async Task OutlineFailure_HardBlockCausedByUser_LegacyHold_StillReleases()
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateOutline, null, 5000);

        var (lot, usage) = await FailAsync(connection, outline: true, "MODERATION_HARD_BLOCK", GenerationFailureSource.User);

        Assert.Equal(1, lot.Remaining);
        Assert.NotNull(usage.RefundedAt);
    }

    [Theory]
    [InlineData(GenerationFailureSource.System)]
    [InlineData(GenerationFailureSource.Unknown)]
    [InlineData(null)]
    public async Task OutlineFailure_HardBlockNotCausedByUser_KeepsHoldAndExcludesTokens(GenerationFailureSource? source)
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateOutline, 100000, 90000);
        await using (var db = Db(connection))
        {
            db.Set<StoryAiTokenUsage>().Add(new StoryAiTokenUsage { Id = 41, StoryId = 1, CreditUsageId = 30,
                Endpoint = "api/ai/outline", HttpStatus = 200, InputTokens = 10 });
            await db.SaveChangesAsync();
        }

        var (lot, usage) = await FailAsync(connection, outline: true, "MODERATION_HARD_BLOCK", source);

        Assert.Equal((0, (DateTime?)null, (DateTime?)null), (lot.Remaining, usage.RefundedAt, usage.ConsumedAt));
        await using var verify = Db(connection);
        Assert.True((await verify.Set<StoryAiTokenUsage>().SingleAsync(row => row.Id == 40)).ExcludedFromBudget);
        Assert.False((await verify.Set<StoryAiTokenUsage>().SingleAsync(row => row.Id == 41)).ExcludedFromBudget);
    }

    [Theory]
    [InlineData(GenerationFailureSource.User, false)]
    [InlineData(GenerationFailureSource.System, true)]
    public async Task ContentFailure_Blocked_KeepsHold_AndCountsTokensOnlyWhenUserCausedIt(GenerationFailureSource source, bool excluded)
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateContent, 100000, 5000);

        var (lot, usage) = await FailAsync(connection, outline: false, "CONTENT_SAFETY_BLOCKED", source);

        Assert.Equal((0, (DateTime?)null, (DateTime?)null), (lot.Remaining, usage.RefundedAt, usage.ConsumedAt));
        await using var verify = Db(connection);
        Assert.Equal(excluded, (await verify.Set<StoryAiTokenUsage>().SingleAsync()).ExcludedFromBudget);
        var job = await verify.StoryGenerationJobs.SingleAsync();
        Assert.Equal((source, "violence", "CONTENT_SAFETY_BLOCKED"), (job.FailureSource!.Value, job.FailureCategories, job.ErrorCode));
    }

    [Fact]
    public async Task FailureByCodeOnly_StoresSystemSource()
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateOutline, 100000, 5000);
        using (var provider = new ServiceCollection().AddScoped<ApplicationDbContext>(_ => Db(connection))
                   .AddScoped<IUnitOfWork, UnitOfWork>().BuildServiceProvider())
            await new OutlineJobFailureFinalizer(provider.GetRequiredService<IServiceScopeFactory>())
                .MarkFailedAsync(1, "owner", "OUTLINE_GENERATION_FAILED");

        await using var verify = Db(connection);
        Assert.Equal(GenerationFailureSource.System, (await verify.StoryGenerationJobs.SingleAsync()).FailureSource);
        Assert.True((await verify.Set<StoryAiTokenUsage>().SingleAsync()).ExcludedFromBudget);
    }

    [Fact]
    public async Task RegenerateOutlineFailure_HardBlock_KeepsHold()
    {
        // Sinh lại bị hard block: dàn ý cũ vẫn dùng được nên không chốt lượt.
        await using var connection = await SeedAsync(GenerationJobOperation.RegenerateOutline, 100000, 0);

        var (lot, usage) = await FailAsync(connection, outline: true, "MODERATION_HARD_BLOCK");

        Assert.Equal((0, (DateTime?)null, (DateTime?)null), (lot.Remaining, usage.RefundedAt, usage.ConsumedAt));
    }

    [Fact]
    public async Task ContentFailure_BudgetedHold_KeepsHold()
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateContent, 100000, 0);

        var (lot, usage) = await FailAsync(connection, outline: false, "TERMINAL");

        Assert.Equal((0, (DateTime?)null, (DateTime?)null), (lot.Remaining, usage.RefundedAt, usage.ConsumedAt));
    }

    [Fact]
    public async Task ContentFailure_LegacyHold_StillReleases()
    {
        await using var connection = await SeedAsync(GenerationJobOperation.GenerateContent, null, 0);

        var (lot, usage) = await FailAsync(connection, outline: false, "TERMINAL");

        Assert.Equal(1, lot.Remaining);
        Assert.NotNull(usage.RefundedAt);
    }
}
