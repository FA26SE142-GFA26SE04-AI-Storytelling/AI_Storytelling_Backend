using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class ChildAgeRefreshWorkerOptions
{
    public const string SectionName = "ChildProfiles:AgeRefreshWorker";
    public int IntervalHours { get; set; } = 6;
}

/// <summary>Job định kỳ: tăng tuổi của bé theo tháng/năm sinh và báo phụ huynh (idempotent nên chạy nhiều lần mỗi ngày vẫn an toàn).</summary>
public sealed class ChildAgeRefreshWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ChildAgeRefreshWorker> _logger;
    private readonly ChildAgeRefreshWorkerOptions _options;

    public ChildAgeRefreshWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<ChildAgeRefreshWorker> logger,
        IOptions<ChildAgeRefreshWorkerOptions> options)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromHours(Math.Clamp(_options.IntervalHours, 1, 24));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IChildAgeRefreshService>()
                    .RefreshAsync(stoppingToken);
                _logger.LogInformation("Child age refresh: {Result}", result);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Child age refresh iteration failed.");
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
