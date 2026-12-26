using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class StoryTrashExpirationWorkerOptions
{
    public const string SectionName = "CreatorTrash:ExpirationWorker";
    public bool Enabled { get; set; } = false;
    public int IntervalMinutes { get; set; } = 60;
    public int BatchSize { get; set; } = 50;
}

/// <summary>Job định kỳ xử lý truyện hết thời hạn lưu trong thùng rác Creator (tắt mặc định).</summary>
public sealed class StoryTrashExpirationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StoryTrashExpirationWorker> _logger;
    private readonly StoryTrashExpirationWorkerOptions _options;

    public StoryTrashExpirationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<StoryTrashExpirationWorker> logger,
        IOptions<StoryTrashExpirationWorkerOptions> options)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("StoryTrashExpirationWorker is disabled via configuration.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Clamp(_options.IntervalMinutes, 1, 1440));
        var batchSize = Math.Clamp(_options.BatchSize, 1, 500);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<IStoryTrashExpirationService>();
                var processed = await service.PurgeExpiredAsync(DateTime.UtcNow, batchSize, stoppingToken);
                if (processed > 0)
                {
                    _logger.LogInformation("Đã xử lý {Count} truyện hết hạn trong thùng rác Creator.", processed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Story trash expiration iteration failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
