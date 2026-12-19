using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Infrastructure.BackgroundServices;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Worker chạy nhiều job cùng lúc, mỗi vòng lặp dùng scope riêng và không vượt giới hạn cấu hình.</summary>
public sealed class WorkerConcurrencyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Content_worker_runs_configured_number_of_jobs_at_once_in_separate_scopes()
    {
        var probe = new Probe(3);
        var repository = new Mock<IGenericRepository<StoryGenerationJob>>(); // không có gói truyện phụ huynh nào
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<StoryGenerationJob>()).Returns(repository.Object);
        var services = new ServiceCollection()
            .AddScoped<IContentGenerationJobProcessor>(_ => new ContentProcessor(probe))
            .AddScoped(_ => new ParentStoryPackageProcessor(uow.Object, null!, null!, null!, null!,
                NullLogger<ParentStoryPackageProcessor>.Instance, null!, null!));

        await RunAsync(services, scopes => new ContentGenerationWorker(scopes, NullLogger<ContentGenerationWorker>.Instance,
            Options.Create(new ContentGenerationWorkerOptions { MaxConcurrentJobs = 3 }), new GenerationJobWakeSignal()), probe);
    }

    [Fact]
    public async Task Outline_worker_runs_configured_number_of_jobs_at_once_in_separate_scopes()
    {
        var probe = new Probe(2);
        var services = new ServiceCollection().AddScoped<IOutlineJobProcessor>(_ => new OutlineProcessor(probe));

        await RunAsync(services, scopes => new OutlineGenerationWorker(scopes, NullLogger<OutlineGenerationWorker>.Instance,
            Options.Create(new OutlineWorkerOptions { MaxConcurrentJobs = 2 }), new GenerationJobWakeSignal()), probe);
    }

    [Fact]
    public async Task Media_coordinator_prepares_several_stories_at_once()
    {
        var probe = new Probe(2);
        var services = new ServiceCollection().AddScoped<IMediaGenerationJobProcessor>(_ => new MediaProcessor(probe));

        await RunAsync(services, scopes => new MediaGenerationWorker(scopes, NullLogger<MediaGenerationWorker>.Instance,
            new MediaGenerationOptions { WorkerEnabled = true, CoordinatorConcurrency = 2 }, new GenerationJobWakeSignal(), TimeProvider.System), probe);
    }

    [Fact]
    public async Task Media_backfill_has_no_claim_step_so_only_one_loop_runs_it()
    {
        var polled = new CountdownEvent(3);
        var active = 0;
        var maximum = 0;
        var processor = new Mock<IMediaGenerationJobProcessor>();
        processor.Setup(x => x.ProcessNextAsync(It.IsAny<CancellationToken>()))
            .Callback(() => { if (!polled.IsSet) polled.Signal(); }).ReturnsAsync(MediaJobProcessResult.NoJob);
        processor.Setup(x => x.BackfillListeningInstructionAudioAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                maximum = Math.Max(maximum, Interlocked.Increment(ref active));
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                return true;
            });
        await using var provider = new ServiceCollection().AddScoped(_ => processor.Object).BuildServiceProvider();
        using var worker = new MediaGenerationWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<MediaGenerationWorker>.Instance, new MediaGenerationOptions { WorkerEnabled = true, CoordinatorConcurrency = 3 },
            new GenerationJobWakeSignal(), TimeProvider.System);

        await worker.StartAsync(default);
        Assert.True(await Task.Run(() => polled.Wait(Timeout))); // cả ba vòng đã tìm việc
        await worker.StopAsync(default);

        Assert.Equal(1, maximum);
    }

    private static async Task RunAsync(IServiceCollection services, Func<IServiceScopeFactory, BackgroundService> create, Probe probe)
    {
        await using var provider = services.BuildServiceProvider();
        using var worker = create(provider.GetRequiredService<IServiceScopeFactory>());
        await worker.StartAsync(default);
        await probe.Full.Task.WaitAsync(Timeout); // chạy lần lượt thì không bao giờ đủ số job cùng lúc
        await worker.StopAsync(default);
        Assert.Equal(probe.Expected, probe.Started);
        Assert.Equal(probe.Expected, probe.Instances.Count);
    }

    private sealed class Probe(int expected)
    {
        private int _started;
        public int Expected => expected;
        public int Started => _started;
        public System.Collections.Concurrent.ConcurrentDictionary<object, byte> Instances { get; } = new(ReferenceEqualityComparer.Instance);
        public TaskCompletionSource Full { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HoldAsync(object processor, CancellationToken ct)
        {
            Instances.TryAdd(processor, 0);
            if (Interlocked.Increment(ref _started) == expected) Full.TrySetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
        }
    }

    private sealed class ContentProcessor(Probe probe) : IContentGenerationJobProcessor
    {
        public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default)
        { await probe.HoldAsync(this, cancellationToken); return true; }
    }

    private sealed class OutlineProcessor(Probe probe) : IOutlineJobProcessor
    {
        public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default)
        { await probe.HoldAsync(this, cancellationToken); return true; }
    }

    private sealed class MediaProcessor(Probe probe) : IMediaGenerationJobProcessor
    {
        public async Task<MediaJobProcessResult> ProcessNextAsync(CancellationToken cancellationToken = default)
        { await probe.HoldAsync(this, cancellationToken); return MediaJobProcessResult.Completed; }
        public Task<MediaJobProcessResult> ProcessBranchNextAsync(StoryPlatform.Domain.Enums.MediaType type,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
