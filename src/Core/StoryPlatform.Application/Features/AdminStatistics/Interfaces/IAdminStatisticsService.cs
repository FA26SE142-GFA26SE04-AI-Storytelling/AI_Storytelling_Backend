using StoryPlatform.Application.Features.AdminStatistics.DTOs;

namespace StoryPlatform.Application.Features.AdminStatistics.Interfaces;

public interface IAdminStatisticsService
{
    Task<StatsMetaDto> GetMetaAsync(CancellationToken cancellationToken = default);
    Task<OverviewStatsTabDto> GetOverviewAsync(AdminStatisticsQueryDto query, CancellationToken cancellationToken = default);
    Task<LearningStatsTabDto> GetLearningAsync(LearningStatsQuery query, CancellationToken cancellationToken = default);
    Task<AiSafetyStatsTabDto> GetAiSafetyAsync(AiSafetyStatsQuery query, CancellationToken cancellationToken = default);
    Task<RevenueStatsTabDto> GetRevenueAsync(
        RevenueStatsQuery query, bool includePayers = false, CancellationToken cancellationToken = default);
    Task<CreatorsStatsTabDto> GetCreatorsAsync(CreatorsStatsQuery query, CancellationToken cancellationToken = default);
    Task<AiCostStatsTabDto> GetAiCostAsync(AiCostStatsQuery query, CancellationToken cancellationToken = default);
    Task<AiErrorStatsTabDto> GetAiErrorsAsync(AiErrorStatsQuery query, CancellationToken cancellationToken = default);
}
