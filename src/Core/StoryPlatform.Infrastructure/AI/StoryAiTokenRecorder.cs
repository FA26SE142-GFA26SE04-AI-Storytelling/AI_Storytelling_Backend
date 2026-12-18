using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.AI;

public sealed class StoryAiTokenRecorder(IServiceScopeFactory scopes, ILogger<StoryAiTokenRecorder> logger) : IStoryAiTokenRecorder
{
    /// <summary>
    /// Chi phí (VND) của một lần gọi AI theo đơn giá cho 1 triệu token, làm tròn 4 chữ số. Cả hai giá bằng 0 (chưa nhập giá)
    /// thì trả null để thống kê không coi là 0 đồng.
    /// </summary>
    public static decimal? ComputeCostVnd(int inputTokens, int outputTokens,
        decimal inputPricePerMillionVnd, decimal outputPricePerMillionVnd)
    {
        if (inputPricePerMillionVnd == 0 && outputPricePerMillionVnd == 0) return null;
        return Math.Round(inputTokens * inputPricePerMillionVnd / 1_000_000m + outputTokens * outputPricePerMillionVnd / 1_000_000m,
            4, MidpointRounding.AwayFromZero);
    }

    public async Task RecordAsync(int? storyId, int? generationJobId, string endpoint, int httpStatus,
        int inputTokens, int outputTokens, CancellationToken cancellationToken = default)
    {
        try
        {
            // Scope riêng: DbContext riêng nên lưu ngay, không dính transaction của job đang chạy.
            await using var scope = scopes.CreateAsyncScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            // Chụp chi phí theo đơn giá lúc ghi: đổi giá sau này không làm đổi chi phí đã ghi.
            var planSettings = scope.ServiceProvider.GetService<IPlanSettingsProvider>();
            var settings = planSettings is null ? new PlanSettings() : await planSettings.GetAsync(cancellationToken);
            // Lời gọi không gắn truyện không thuộc lượt nào: không tìm lượt (lượt của truyện đã xoá cũng có StoryId = null).
            var held = storyId is not { } id ? null : (await unitOfWork.Repository<CreditUsage>().FindAsync(usage =>
                    usage.StoryId == id && usage.Reason == CreditUsageReason.StoryRequest &&
                    usage.ConsumedAt == null && usage.RefundedAt == null, cancellationToken: cancellationToken))
                .OrderByDescending(usage => usage.Id)
                .FirstOrDefault();
            await unitOfWork.Repository<StoryAiTokenUsage>().AddAsync(new StoryAiTokenUsage
            {
                StoryId = storyId,
                GenerationJobId = generationJobId,
                CreditUsageId = held?.Id,
                Endpoint = endpoint,
                HttpStatus = httpStatus,
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
                ExcludedFromBudget = storyId is not null && AiUsageContext.ExcludedFromBudget,
                CostVnd = ComputeCostVnd(inputTokens, outputTokens,
                    settings.AiInputPricePerMillionTokensVnd, settings.AiOutputPricePerMillionTokensVnd)
            }, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // Chỉ log mã cố định và id, không log nội dung.
            logger.LogWarning("AI_TOKEN_RECORD_FAILED StoryId={StoryId} JobId={JobId} ExceptionType={ExceptionType}",
                storyId, generationJobId, exception.GetType().Name);
        }
    }
}
