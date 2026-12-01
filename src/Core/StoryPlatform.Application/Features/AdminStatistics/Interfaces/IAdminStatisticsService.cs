using StoryPlatform.Application.Features.AdminStatistics.DTOs;

namespace StoryPlatform.Application.Features.AdminStatistics.Interfaces;

public interface IAdminStatisticsService
{
    Task<RevenueStatsTabDto> GetRevenueAsync(RevenueStatsQuery query, CancellationToken cancellationToken = default);
    Task<UsersStatsTabDto> GetUsersAsync(UsersStatsQuery query, CancellationToken cancellationToken = default);
    Task<ContentStatsTabDto> GetContentAsync(ContentStatsQuery query, CancellationToken cancellationToken = default);
    Task<CreatorsStatsTabDto> GetCreatorsAsync(CreatorsStatsQuery query, CancellationToken cancellationToken = default);
    Task<CreditsStatsTabDto> GetCreditsAsync(CreditsStatsQuery query, CancellationToken cancellationToken = default);
}
