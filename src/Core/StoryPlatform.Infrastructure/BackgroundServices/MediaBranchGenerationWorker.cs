using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public abstract class MediaBranchGenerationWorker(IServiceScopeFactory scopes, MediaGenerationOptions options,
    ILogger logger, MediaType type, GenerationJobWakeSignal wake) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled) return Task.CompletedTask;
        var branch = type == MediaType.Illustration ? options.Images : options.Audio;
        return Task.WhenAll(Enumerable.Range(0, Math.Clamp(branch.Concurrency, 1, type == MediaType.Illustration ? 24 : 8)).Select(_ => RunAsync(stoppingToken)));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        // Mỗi luồng có thời gian nghỉ riêng: rảnh thì nghỉ tăng dần, lưu job mới thì được đánh thức ngay.
        var backoff = new IdleBackoff(options.IdleDelaySeconds, options.MaxIdleDelaySeconds);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var seen = wake.Version; // đọc trước khi quét để không lỡ job lưu trong lúc quét
                await using var scope = scopes.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IMediaGenerationJobProcessor>();
                var result = await processor.ProcessBranchNextAsync(type, ct);
                if (!result.JobFound)
                {
                    var wait = backoff.Next();
                    if (result.NextPollAtUtc is DateTime deadline)
                    {
                        var remaining = deadline - DateTime.UtcNow;
                        if (remaining <= TimeSpan.Zero) continue;
                        if (remaining < wait) wait = remaining;
                    }
                    await wake.WaitAsync(seen, wait, ct);
                    if (wake.Version != seen) backoff.Reset();
                }
                else
                {
                    backoff.Reset();
                    if (!result.Success)
                        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.IdleDelaySeconds, 1, 30)), ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Media branch {Type} worker failed", type);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}

public sealed class ImageGenerationWorker(IServiceScopeFactory scopes, MediaGenerationOptions options, ILogger<ImageGenerationWorker> logger,
    GenerationJobWakeSignal wake)
    : MediaBranchGenerationWorker(scopes, options, logger, MediaType.Illustration, wake);

public sealed class TtsGenerationWorker(IServiceScopeFactory scopes, MediaGenerationOptions options, ILogger<TtsGenerationWorker> logger,
    GenerationJobWakeSignal wake)
    : MediaBranchGenerationWorker(scopes, options, logger, MediaType.TtsAudio, wake);
