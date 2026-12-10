using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

public sealed class StorytellingAiDispatchLimiterPostgresTests(AuthoringGuidePostgresFixture fixture)
    : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task SharedLedger_ReservesOnlyOncePerTurnAndStopsAtTwentyPerSession()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var seed = database.NewScope();
        var now = DateTime.UtcNow;
        var child = new ChildProfile { OwnerUserId = database.ParentUserId, Nickname = "Test", AgeBand = AgeBand.Age_6_8 };
        var story = new Story { Title = "Test", AuthorUserId = database.ParentUserId, ChildProfile = child };
        var supervisor = new RefreshToken
        {
            UserAccountId = database.ParentUserId, TokenHash = new string('a', 64),
            SessionScope = SessionScope.Supervisor, IssuedAt = now, ExpiresAt = now.AddHours(1)
        };
        var first = new ReadingSession { ChildProfile = child, Story = story, SupervisorSession = supervisor, StartedAt = now };
        var second = new ReadingSession { ChildProfile = child, Story = story, SupervisorSession = supervisor, StartedAt = now };
        seed.Context.ReadingSessions.AddRange(first, second);
        await seed.Context.SaveChangesAsync();

        await using var nodeA = BuildNode(database.Options);
        await using var nodeB = BuildNode(database.Options);
        var a = new PostgresStorytellingAiDispatchLimiter(nodeA.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var b = new PostgresStorytellingAiDispatchLimiter(nodeB.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var duplicates = await Task.WhenAll(a.TryReserveAsync(first.Id, "same", ct), b.TryReserveAsync(first.Id, "same", ct));
        Assert.Contains(StorytellingAiReservation.Reserved, duplicates);
        Assert.Contains(StorytellingAiReservation.Duplicate, duplicates);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            (i % 2 == 0 ? a : b).TryReserveAsync(first.Id, $"other-{i}", ct)));
        Assert.Equal(19, outcomes.Count(x => x == StorytellingAiReservation.Reserved));
        Assert.Single(outcomes, x => x == StorytellingAiReservation.Capped);
        Assert.Equal(StorytellingAiReservation.Capped, await b.TryReserveAsync(first.Id, "over-limit", ct));
        Assert.Equal(StorytellingAiReservation.Reserved, await b.TryReserveAsync(second.Id, "same", ct));
        // Lượt thất bại trả lại chỗ: gửi lại đúng lượt đó được giữ chỗ lại, tổng vẫn không vượt giới hạn.
        await a.ReleaseAsync(first.Id, "same", ct);
        Assert.Equal(StorytellingAiReservation.Reserved, await b.TryReserveAsync(first.Id, "same", ct));
        Assert.Equal(20, await seed.Context.TelemetryLogs.CountAsync(row => row.ReadingSessionId == first.Id
            && row.EventType == TelemetryEventType.StorytellingAiDispatchReserved, ct));
    }

    private static ServiceProvider BuildNode(DbContextOptions<ApplicationDbContext> options) =>
        new ServiceCollection().AddSingleton(options).AddScoped<ApplicationDbContext>().BuildServiceProvider();
}
