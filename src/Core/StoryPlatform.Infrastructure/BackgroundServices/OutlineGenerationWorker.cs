using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.Outline.Interfaces;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class OutlineWorkerOptions
{
    public const string SectionName = "AI:OutlineWorker";
    public int IdleDelaySeconds { get; set; } = 2;
    /// <summary>Khi rảnh, thời gian nghỉ tăng dần tới mức này; lưu job mới thì worker được đánh thức ngay.</summary>
    public int MaxIdleDelaySeconds { get; set; } = 30;
    public int ErrorDelaySeconds { get; set; } = 5;
    /// <summary>Số dàn ý được tạo cùng lúc trên toàn hệ thống (giới hạn 1..8; 1 là lần lượt như trước).</summary>
    public int MaxConcurrentJobs { get; set; } = 3;
}

public sealed class OutlineGenerationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutlineGenerationWorker> _logger;
    private readonly OutlineWorkerOptions _options;
    private readonly GenerationJobWakeSignal _wake;

    public OutlineGenerationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<OutlineGenerationWorker> logger,
        IOptions<OutlineWorkerOptions> options,
        GenerationJobWakeSignal wake)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
        _wake = wake;
    }

    // Mỗi vòng lặp có scope (DbContext) riêng; ConcurrencyToken bảo đảm một job chỉ có một vòng giữ được.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Math.Clamp(_options.MaxConcurrentJobs, 1, 8)).Select(_ => RunAsync(stoppingToken)));

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var backoff = new IdleBackoff(_options.IdleDelaySeconds, _options.MaxIdleDelaySeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var seen = _wake.Version; // đọc trước khi quét để không lỡ job lưu trong lúc quét
                await using var scope = _scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IOutlineJobProcessor>();
                var processed = await processor.ProcessNextAsync(stoppingToken);
                if (processed)
                {
                    backoff.Reset();
                }
                else
                {
                    await _wake.WaitAsync(seen, backoff.Next(), stoppingToken);
                    if (_wake.Version != seen) backoff.Reset();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Outline worker iteration failed.");
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_options.ErrorDelaySeconds, 1, 60)), stoppingToken);
            }
        }
    }
}
