using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.AI;

public sealed class AiMediaUsageRecorder(IServiceScopeFactory scopes, ILogger<AiMediaUsageRecorder> logger) : IAiMediaUsageRecorder
{
    /// <summary>
    /// Chi phí (VND) theo đơn giá hiện tại, làm tròn 4 chữ số. Thiếu một giá cần dùng thì trả null,
    /// để thống kê báo là chưa có giá thay vì hiện số tiền tính thiếu.
    /// </summary>
    public static decimal? ComputeCostVnd(AiMediaUsageEntry entry, PlanSettings prices)
    {
        var cost = 0m;
        if (entry.InputTokens + entry.TextOutputTokens > 0)
        {
            if (prices.AiInputPricePerMillionTokensVnd == 0 && prices.AiOutputPricePerMillionTokensVnd == 0) return null;
            cost += entry.InputTokens * prices.AiInputPricePerMillionTokensVnd / 1_000_000m
                + entry.TextOutputTokens * prices.AiOutputPricePerMillionTokensVnd / 1_000_000m;
        }

        if (entry.MediaOutputTokens > 0)
        {
            var price = entry.Operation == AiMediaOperations.Speech
                ? prices.AiSpeechOutputPricePerMillionTokensVnd
                : prices.AiImageOutputPricePerMillionTokensVnd;
            if (price == 0) return null;
            cost += entry.MediaOutputTokens * price / 1_000_000m;
        }

        if (entry.BilledSeconds > 0)
        {
            if (prices.AiSpeechToTextPricePerMinuteVnd == 0) return null;
            cost += entry.BilledSeconds * prices.AiSpeechToTextPricePerMinuteVnd / 60m;
        }

        return Math.Round(cost, 4, MidpointRounding.AwayFromZero);
    }

    public async Task RecordAsync(AiMediaUsageEntry entry, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var settings = await scope.ServiceProvider.GetRequiredService<IPlanSettingsProvider>().GetAsync(cancellationToken);
            await unitOfWork.Repository<AiMediaUsage>().AddAsync(new AiMediaUsage
            {
                StoryId = entry.StoryId,
                GenerationJobId = entry.GenerationJobId,
                Operation = entry.Operation,
                Model = entry.Model,
                HttpStatus = entry.HttpStatus,
                InputTokens = entry.InputTokens,
                TextOutputTokens = entry.TextOutputTokens,
                MediaOutputTokens = entry.MediaOutputTokens,
                BilledSeconds = entry.BilledSeconds,
                CostVnd = ComputeCostVnd(entry, settings)
            }, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // Chỉ log mã cố định và id, không log nội dung.
            logger.LogWarning("AI_MEDIA_USAGE_RECORD_FAILED StoryId={StoryId} JobId={JobId} ExceptionType={ExceptionType}",
                entry.StoryId, entry.GenerationJobId, exception.GetType().Name);
        }
    }
}
