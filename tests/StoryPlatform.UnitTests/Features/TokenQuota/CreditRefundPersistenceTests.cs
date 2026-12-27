using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.UnitTests.Features.TokenQuota;

/// <summary>
/// Hoàn lượt phải cộng vào số dư đang có trong database. Dùng repository thật vì <see cref="InMemoryUnitOfWork"/> trả cùng một
/// đối tượng cho mọi lần đọc nên không thấy được bản cũ trong bộ nhớ của DbContext.
/// </summary>
public sealed class CreditRefundPersistenceTests : IAsyncLifetime
{
    private const int UserId = 1, LotId = 1, StoryA = 101, StoryB = 102, StoryC = 103;

    private readonly string _connectionString =
        $"Data Source=credit-refund-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Foreign Keys=False";
    private readonly List<SqliteConnection> _connections = [];

    public async Task InitializeAsync()
    {
        await using var db = OpenContext();
        await db.Database.EnsureCreatedAsync();
        db.Add(new UserAccount { Id = UserId, Role = UserRole.User, Status = AccountStatus.Active });
        db.Add(new CreditLot { Id = LotId, UserId = UserId, CreditType = CreditType.AI, Source = CreditSource.Trial, Total = 5, Remaining = 5 });
        foreach (var id in new[] { StoryA, StoryB, StoryC })
            db.Add(new Story { Id = id, AuthorUserId = UserId, Scope = StoryScope.Creator, Source = StorySource.Manual });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var connection in _connections) await connection.DisposeAsync();
    }

    [Fact]
    public async Task Release_KeepsHoldMadeByAnotherRequest()
    {
        await using var requestA = OpenRequest();
        await using var requestB = OpenRequest();
        await HoldAsync(requestA, StoryA);
        await HoldAsync(requestB, StoryB);

        await ReleaseAsync(requestA, StoryA);

        Assert.Equal(4, await RemainingAsync());
    }

    [Fact]
    public async Task Release_KeepsRefundMadeByAnotherRequest()
    {
        await using var requestA = OpenRequest();
        await using var requestB = OpenRequest();
        await HoldAsync(requestB, StoryB);
        await HoldAsync(requestA, StoryA);
        await ReleaseAsync(requestB, StoryB);

        await ReleaseAsync(requestA, StoryA);

        Assert.Equal(5, await RemainingAsync());
    }

    [Fact]
    public async Task Release_TwoHoldsOnSameLot_ReturnsBoth()
    {
        await SeedHoldsAsync(DateTime.UtcNow, StoryA, StoryA);
        await using var request = OpenRequest();

        await ReleaseAsync(request, StoryA);
        await ReleaseAsync(request, StoryA);

        Assert.Equal(5, await RemainingAsync());
    }

    [Fact]
    public async Task ReleaseStaleHolds_SecondStory_SeesHoldMadeBetweenStories()
    {
        var now = DateTime.UtcNow;
        await SeedHoldsAsync(now.AddDays(-8), StoryA, StoryB);
        await using var other = OpenRequest();
        await using var worker = OpenRequest(afterFirstCommit: () => HoldAsync(other, StoryC));

        var released = await new TokenQuotaService(worker).ReleaseStaleHoldsAsync(now, TimeSpan.FromDays(7));

        Assert.Equal(2, released);
        Assert.Equal(4, await RemainingAsync());
    }

    private static async Task HoldAsync(UnitOfWork request, int storyId)
    {
        await request.BeginTransactionAsync();
        Assert.True(await new TokenQuotaService(request).HoldStoryCreditOnceAsync(storyId));
        await request.CommitTransactionAsync();
    }

    private static async Task ReleaseAsync(UnitOfWork request, int storyId)
    {
        await request.BeginTransactionAsync();
        await new TokenQuotaService(request).ReleaseStoryCreditAsync(storyId);
        await request.CommitTransactionAsync();
    }

    /// <summary>Mỗi truyện trong danh sách giữ sẵn 1 lượt của lô, giữ từ <paramref name="heldAt"/>.</summary>
    private async Task SeedHoldsAsync(DateTime heldAt, params int[] storyIds)
    {
        await using var db = OpenContext();
        foreach (var storyId in storyIds)
            db.Add(new CreditUsage { UserId = UserId, LotId = LotId, Amount = 1, StoryId = storyId, Reason = CreditUsageReason.StoryRequest });
        await db.SaveChangesAsync();
        await db.Set<CreditLot>().ExecuteUpdateAsync(set => set.SetProperty(lot => lot.Remaining, 5 - storyIds.Length));
        await db.Set<CreditUsage>().ExecuteUpdateAsync(set => set
            .SetProperty(usage => usage.CreatedAt, heldAt).SetProperty(usage => usage.UpdatedAt, (DateTime?)heldAt));
        await db.Set<Story>().ExecuteUpdateAsync(set => set
            .SetProperty(story => story.CreatedAt, heldAt).SetProperty(story => story.UpdatedAt, (DateTime?)heldAt));
    }

    private async Task<int> RemainingAsync()
    {
        await using var db = OpenContext();
        return await db.Set<CreditLot>().Where(lot => lot.Id == LotId).Select(lot => lot.Remaining).SingleAsync();
    }

    private UnitOfWork OpenRequest(Func<Task>? afterFirstCommit = null) =>
        new(OpenContext(afterFirstCommit is null ? null : new AfterFirstCommit(afterFirstCommit)));

    private ApplicationDbContext OpenContext(AfterFirstCommit? interceptor = null)
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        // SQLite không có khoá của PostgreSQL; các bước trong test chạy lần lượt nên không cần khoá thật.
        connection.CreateFunction("pg_advisory_xact_lock", (long key) => 0L);
        _connections.Add(connection);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection);
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new CreatorManualMediaPersistenceTests.Db(options.Options);
    }

    /// <summary>Chạy một thao tác của request khác ngay sau lần commit đầu tiên.</summary>
    private sealed class AfterFirstCommit(Func<Task> action) : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        private bool _ran;

        public override async Task TransactionCommittedAsync(System.Data.Common.DbTransaction transaction,
            Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (_ran) return;
            _ran = true;
            await action();
        }
    }
}
