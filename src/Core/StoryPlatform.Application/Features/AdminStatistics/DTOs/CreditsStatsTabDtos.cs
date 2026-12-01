using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class CreditsStatsQuery : AdminStatisticsQueryDto
{
    public List<CreditSource> Sources { get; set; } = [];
}

public class CreditsStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatBreakdownRowDto> GrantedBySource { get; set; } = [];
    public List<StatBreakdownRowDto> UsedBySource { get; set; } = [];
}
