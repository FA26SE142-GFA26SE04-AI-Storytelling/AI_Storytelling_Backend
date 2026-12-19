using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class ContentGenerationWorkerOptions
{
    public const string SectionName = "AI:ContentGenerationWorker";
    public int IdleDelaySeconds { get; set; } = 2;
    /// <summary>Khi rảnh, thời gian nghỉ tăng dần tới mức này; lưu job mới thì worker được đánh thức ngay.</summary>
    public int MaxIdleDelaySeconds { get; set; } = 30;
    public int ErrorDelaySeconds { get; set; } = 5;
    /// <summary>Số job nội dung/học liệu chạy cùng lúc trên toàn hệ thống (giới hạn 1..12; 1 là lần lượt như trước).</summary>
    public int MaxConcurrentJobs { get; set; } = 6;
}

public sealed class ContentGenerationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ContentGenerationWorker> _logger;
    private readonly ContentGenerationWorkerOptions _options;
    private readonly GenerationJobWakeSignal _wake;

    public ContentGenerationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<ContentGenerationWorker> logger,
        IOptions<ContentGenerationWorkerOptions> options,
        GenerationJobWakeSignal wake)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
        _wake = wake;
    }

    // Mỗi vòng lặp có scope (DbContext) riêng; hai vòng không thể giữ cùng một job vì phải qua khóa truyện và token.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Math.Clamp(_options.MaxConcurrentJobs, 1, 12)).Select(_ => RunAsync(stoppingToken)));

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var backoff = new IdleBackoff(_options.IdleDelaySeconds, _options.MaxIdleDelaySeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var seen = _wake.Version; // đọc trước khi quét để không lỡ job lưu trong lúc quét
                await using var scope = _scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IContentGenerationJobProcessor>();
                var packages = scope.ServiceProvider.GetRequiredService<StoryPlatform.Application.Features.ParentAuthoring.ParentStoryPackageProcessor>();
                var packageWorked = await packages.ProcessNextAsync(stoppingToken);
                var generationWorked = await processor.ProcessNextAsync(stoppingToken);
                if (packageWorked || generationWorked)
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
                _logger.LogError(exception, "Phase 3 content generation worker iteration failed.");
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_options.ErrorDelaySeconds, 1, 60)), stoppingToken);
            }
        }
    }
}
