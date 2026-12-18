using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Infrastructure.BackgroundServices;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.UnitTests.BackgroundServices;

// Spec: docs/superpowers/specs/2026-12-18-idle-worker-and-permission-cache-design.md (mục A, B, C).

public sealed class IdleBackoffTests
{
    [Fact]
    public void Next_doubles_up_to_the_maximum()
    {
        var backoff = new IdleBackoff(2, 30);

        var delays = Enumerable.Range(0, 6).Select(_ => (int)backoff.Next().TotalSeconds).ToArray();

        Assert.Equal(new[] { 2, 4, 8, 16, 30, 30 }, delays);
    }

    [Fact]
    public void Reset_returns_to_the_base_delay()
    {
        var backoff = new IdleBackoff(2, 30);
        backoff.Next();
        backoff.Next();

        backoff.Reset();

        Assert.Equal(TimeSpan.FromSeconds(2), backoff.Next());
    }

    [Theory]
    [InlineData(0, 30, 1, 30)]
    [InlineData(5, 3, 5, 5)]
    [InlineData(2, 1000, 2, 300)]
    [InlineData(99, 99, 30, 99)]
    public void Clamps_base_and_maximum(int baseSeconds, int maxSeconds, int expectedFirst, int expectedCap)
    {
        var backoff = new IdleBackoff(baseSeconds, maxSeconds);

        Assert.Equal(TimeSpan.FromSeconds(expectedFirst), backoff.Next());
        for (var i = 0; i < 20; i++) backoff.Next();
        Assert.Equal(TimeSpan.FromSeconds(expectedCap), backoff.Next());
    }
}

public sealed class GenerationJobWakeSignalTests
{
    // Thời gian chờ rất dài: lệnh chờ xong là nhờ Notify, không phải hết giờ. Không đo đồng hồ để máy CI chậm không làm
    // test fail; HangGuard chỉ để test không treo nếu đánh thức hỏng thật.
    private static readonly TimeSpan NeverTimesOut = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Wait_returns_early_when_notified()
    {
        var signal = new GenerationJobWakeSignal();
        var seen = signal.Version;

        var wait = signal.WaitAsync(seen, NeverTimesOut, CancellationToken.None);
        Assert.False(wait.IsCompleted);

        signal.Notify();

        await wait.WaitAsync(HangGuard);
    }

    [Fact]
    public void Notify_before_wait_is_not_lost()
    {
        var signal = new GenerationJobWakeSignal();
        var seen = signal.Version;
        signal.Notify();

        var wait = signal.WaitAsync(seen, NeverTimesOut, CancellationToken.None);

        Assert.True(wait.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task One_notify_wakes_every_waiter()
    {
        var signal = new GenerationJobWakeSignal();
        var seen = signal.Version;
        var waits = Enumerable.Range(0, 3)
            .Select(_ => signal.WaitAsync(seen, NeverTimesOut, CancellationToken.None)).ToArray();
        Assert.All(waits, wait => Assert.False(wait.IsCompleted));

        signal.Notify();

        await Task.WhenAll(waits).WaitAsync(HangGuard);
    }

    [Fact]
    public async Task Wait_returns_after_timeout_without_notify()
    {
        var signal = new GenerationJobWakeSignal();

        await signal.WaitAsync(signal.Version, TimeSpan.FromMilliseconds(50), CancellationToken.None);

        Assert.Equal(0, signal.Version);
    }

    [Fact]
    public async Task Cancelling_the_token_throws()
    {
        var signal = new GenerationJobWakeSignal();
        using var cts = new CancellationTokenSource();
        var wait = signal.WaitAsync(signal.Version, TimeSpan.FromSeconds(5), cts.Token);

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }
}

public sealed class GenerationJobWakeInterceptorTests : IAsyncLifetime
{
    private readonly GenerationJobWakeSignal _signal = new();
    private SqliteConnection _connection = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        await using var db = NewDb();
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    private WakeTestDb NewDb() => new(new DbContextOptionsBuilder<WakeTestDb>()
        .UseSqlite(_connection).AddInterceptors(new GenerationJobWakeInterceptor(_signal)).Options);

    [Fact]
    public async Task Saving_a_new_job_notifies_once()
    {
        await using var db = NewDb();
        db.Jobs.Add(new StoryGenerationJob { StoryId = 1 });

        await db.SaveChangesAsync();

        Assert.Equal(1, _signal.Version);
    }

    [Fact]
    public async Task Updating_a_job_notifies()
    {
        await using (var db = NewDb())
        {
            db.Jobs.Add(new StoryGenerationJob { Id = 5, StoryId = 1 });
            await db.SaveChangesAsync();
        }

        await using (var db = NewDb())
        {
            var job = await db.Jobs.SingleAsync(x => x.Id == 5);
            job.AttemptNo = 2;
            await db.SaveChangesAsync();
        }

        Assert.Equal(2, _signal.Version);
    }

    [Fact]
    public async Task Saving_without_jobs_does_not_notify()
    {
        await using var db = NewDb();
        db.Others.Add(new OtherRow { Id = 1 });

        await db.SaveChangesAsync();

        Assert.Equal(0, _signal.Version);
    }

    [Fact]
    public void Synchronous_save_of_a_job_also_notifies()
    {
        using var db = NewDb();
        db.Jobs.Add(new StoryGenerationJob { StoryId = 1 });

        db.SaveChanges();

        Assert.Equal(1, _signal.Version);
    }

    [Fact]
    public async Task Failed_save_does_not_notify_and_next_save_counts_once()
    {
        await using (var db = NewDb())
        {
            db.Jobs.Add(new StoryGenerationJob { Id = 7, StoryId = 1 });
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, _signal.Version);

        await using (var db = NewDb())
        {
            db.Jobs.Add(new StoryGenerationJob { Id = 7, StoryId = 1 });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(1, _signal.Version);

            db.ChangeTracker.Clear();
            db.Others.Add(new OtherRow { Id = 2 });
            await db.SaveChangesAsync();
            Assert.Equal(1, _signal.Version);

            db.Jobs.Add(new StoryGenerationJob { Id = 8, StoryId = 1 });
            await db.SaveChangesAsync();
        }

        Assert.Equal(2, _signal.Version);
    }

    public sealed class OtherRow
    {
        public int Id { get; set; }
    }

    /// <summary>DbContext tối giản: chỉ các cột kiểu đơn giản của StoryGenerationJob, không kéo theo các bảng liên quan.</summary>
    private sealed class WakeTestDb(DbContextOptions<WakeTestDb> options) : DbContext(options)
    {
        public DbSet<StoryGenerationJob> Jobs => Set<StoryGenerationJob>();
        public DbSet<OtherRow> Others => Set<OtherRow>();

        protected override void OnModelCreating(ModelBuilder b)
        {
            var job = b.Entity<StoryGenerationJob>();
            job.HasKey(x => x.Id);
            foreach (var property in typeof(StoryGenerationJob).GetProperties())
            {
                var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                var simple = type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(DateTime)
                             || type == typeof(decimal) || type == typeof(Guid);
                if (!simple) job.Ignore(property.Name);
            }
            b.Entity<OtherRow>().HasKey(x => x.Id);
        }
    }
}

public sealed class BackfillScheduleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Runs_immediately_at_start() =>
        Assert.True(new BackfillSchedule(TimeSpan.FromSeconds(120), T0).ShouldRun(T0));

    [Fact]
    public void After_no_work_waits_the_interval()
    {
        var schedule = new BackfillSchedule(TimeSpan.FromSeconds(120), T0);

        schedule.Completed(T0, didWork: false);

        Assert.False(schedule.ShouldRun(T0.AddSeconds(119)));
        Assert.True(schedule.ShouldRun(T0.AddSeconds(120)));
    }

    [Fact]
    public void After_work_runs_again_right_away()
    {
        var schedule = new BackfillSchedule(TimeSpan.FromSeconds(120), T0);

        schedule.Completed(T0, didWork: true);

        Assert.True(schedule.ShouldRun(T0));
    }
}
