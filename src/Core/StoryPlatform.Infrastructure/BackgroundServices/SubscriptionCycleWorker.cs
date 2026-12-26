using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.CreatorPayouts.Interfaces;
using StoryPlatform.Application.Features.CreatorTiers.Interfaces;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class SubscriptionCycleWorkerOptions
{
    public const string SectionName = "Payments:SubscriptionCycleWorker";
    public int IntervalMinutes { get; set; } = 15;

    /// <summary>Lượt AI giữ cho truyện bỏ dở quá số ngày này thì được trả (Luồng 2, UC-L2-09); tối thiểu 1.</summary>
    public int StaleCreditHoldDays { get; set; } = 7;
}

/// <summary>
/// Job định kỳ chuyển chu kỳ gói: hết hạn gói không gia hạn, kích hoạt chu kỳ đã gia hạn sớm
/// và gửi thông báo nhắc gia hạn trước số ngày Admin đặt (Luồng 2, 2g); sau đó dò giao dịch Paid chưa được áp gói (UC-L2-13).
/// </summary>
public sealed class SubscriptionCycleWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SubscriptionCycleWorker> _logger;
    private readonly SubscriptionCycleWorkerOptions _options;

    public SubscriptionCycleWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<SubscriptionCycleWorker> logger,
        IOptions<SubscriptionCycleWorkerOptions> options)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Clamp(_options.IntervalMinutes, 1, 60));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var subscriptionService = scope.ServiceProvider.GetRequiredService<ISubscriptionService>();
                await subscriptionService.SweepAsync(DateTime.UtcNow, stoppingToken);

                // Sau khi chuyển chu kỳ: ghi nhận giao dịch Paid chưa được áp gói để Admin xử lý (UC-L2-13).
                var reconciliationService = scope.ServiceProvider.GetRequiredService<IPaymentReconciliationService>();
                await reconciliationService.DetectAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Subscription cycle sweep iteration failed.");
            }

            try
            {
                // Xét cấp Creator đối tác của tháng (Luồng 5, 5g); mỗi Creator chỉ xét một lần mỗi tháng nên các lượt
                // chạy sau trong tháng không làm gì. Creator dùng hạn mức trước khi worker tới vẫn được xét ở lần cấp đó.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var creatorTiers = scope.ServiceProvider.GetRequiredService<ICreatorTierService>();
                await creatorTiers.EvaluateDueAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Creator partner tier evaluation failed.");
            }

            try
            {
                // Chốt kỳ chia tiền của tháng trước từ ngày chốt Admin đặt (mặc định ngày 8, giờ Việt Nam) và cộng thu nhập vào số dư Creator
                // (Luồng 5, 5h); mỗi kỳ chốt một lần nên các lượt chạy sau không làm gì.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var creatorPayouts = scope.ServiceProvider.GetRequiredService<ICreatorPayoutService>();
                await creatorPayouts.CloseDuePeriodAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Creator earning period close failed.");
            }

            try
            {
                // Trả lượt đang giữ của truyện bỏ dở (Luồng 2, UC-L2-09).
                await using var scope = _scopeFactory.CreateAsyncScope();
                var quota = scope.ServiceProvider.GetRequiredService<ITokenQuotaService>();
                await quota.ReleaseStaleHoldsAsync(
                    DateTime.UtcNow, TimeSpan.FromDays(Math.Max(1, _options.StaleCreditHoldDays)), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Stale credit hold sweep failed.");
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
