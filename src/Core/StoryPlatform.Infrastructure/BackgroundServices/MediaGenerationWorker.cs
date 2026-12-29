using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class MediaGenerationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MediaGenerationWorker> _logger;
    private readonly MediaGenerationOptions _options;
    private readonly GenerationJobWakeSignal _wake;
    private readonly TimeProvider _clock;

    public MediaGenerationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<MediaGenerationWorker> logger,
        MediaGenerationOptions options,
        GenerationJobWakeSignal wake,
        TimeProvider clock)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options;
        _wake = wake;
        _clock = clock;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.WorkerEnabled)
        {
            _logger.LogInformation("Phase 5 media worker is disabled until media providers are configured.");
            return Task.CompletedTask;
        }

        // Chuẩn bị media (chia cảnh, lập kế hoạch tranh) mất hàng chục giây mỗi truyện nên cho vài truyện chạy cùng lúc.
        // Việc tạo bù cho truyện cũ không có bước giữ chỗ, nên chỉ vòng đầu tiên làm.
        return Task.WhenAll(Enumerable.Range(0, Math.Clamp(_options.CoordinatorConcurrency, 1, 4))
            .Select(index => RunAsync(ownsBackfill: index == 0, stoppingToken)));
    }

    private async Task RunAsync(bool ownsBackfill, CancellationToken stoppingToken)
    {
        var backoff = new IdleBackoff(_options.IdleDelaySeconds, _options.MaxIdleDelaySeconds);
        var backfills = new BackfillSchedule(
            TimeSpan.FromSeconds(Math.Max(0, _options.BackfillIntervalSeconds)), _clock.GetUtcNow());
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var seen = _wake.Version; // đọc trước khi quét để không lỡ job lưu trong lúc quét
                // IMPORTANT: Scope is created INSIDE the loop to prevent cross-iteration state leakage.
                // If this worker were registered as Singleton, this would be incorrect and could cause bugs.
                // The scoped service resolution here ensures fresh DbContext per iteration.
                MediaJobProcessResult result;
                var backfilled = false;
                await using (var scope = _scopeFactory.CreateAsyncScope())
                {
                    var processor = scope.ServiceProvider.GetRequiredService<IMediaGenerationJobProcessor>();
                    result = await processor.ProcessNextAsync(stoppingToken);
                    // Tạo bù chỉ chạy khi rảnh; hết việc thì đợi BackfillIntervalSeconds mới kiểm lại.
                    var runBackfills = ownsBackfill && !result.JobFound && backfills.ShouldRun(_clock.GetUtcNow());
                    // Rảnh thì tạo bù audio câu hướng dẫn cho truyện cũ, mỗi vòng một câu.
                    if (runBackfills)
                        backfilled = await processor.BackfillListeningInstructionAudioAsync(stoppingToken);
                    // Rảnh nữa thì tạo giọng đọc lời nhắn cho bé, mỗi vòng một truyện. Làm trước câu đố vì bé nghe phần này ngay khi đọc xong.
                    if (runBackfills && !backfilled)
                        backfilled = await processor.BackfillLessonAudioAsync(stoppingToken);
                    // Rảnh nữa thì tạo giọng đọc cho câu đố sau truyện, mỗi vòng một đoạn.
                    if (runBackfills && !backfilled)
                        backfilled = await processor.BackfillQuizAudioAsync(stoppingToken);
                    // Rảnh nữa thì định vị bù khung đồ vật (sửa tên, lần lỗi trước, truyện cũ).
                    if (runBackfills && !backfilled)
                        backfilled = await processor.BackfillListeningHotspotsAsync(stoppingToken);
                    // Cuối cùng: bù mốc từng chữ cho audio Gemini cũ (chỉ khi bật căn mốc bằng STT).
                    if (runBackfills && !backfilled)
                        backfilled = await processor.BackfillWordTimingsAsync(stoppingToken);
                    if (runBackfills) backfills.Completed(_clock.GetUtcNow(), backfilled);
                }
                if (!result.JobFound && !backfilled)
                {
                    await _wake.WaitAsync(seen, backoff.Next(), stoppingToken);
                    if (_wake.Version != seen) backoff.Reset();
                }
                else if (!result.Success)
                {
                    // Retry schedules belong to individual jobs, not the global coordinator loop.
                    backoff.Reset();
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_options.IdleDelaySeconds, 1, 30)), stoppingToken);
                }
                else
                {
                    backoff.Reset();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Phase 5 media generation worker iteration failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}

/// <summary>
/// When the media worker runs its backfill chain: right away at start, again at once while it keeps finding work,
/// and only after <c>interval</c> once a run found nothing (most candidates are then cooling down).
/// </summary>
public sealed class BackfillSchedule(TimeSpan interval, DateTimeOffset start)
{
    private DateTimeOffset _nextRunAt = start;

    public bool ShouldRun(DateTimeOffset now) => now >= _nextRunAt;

    public void Completed(DateTimeOffset now, bool didWork)
    {
        if (!didWork) _nextRunAt = now + interval;
    }
}
