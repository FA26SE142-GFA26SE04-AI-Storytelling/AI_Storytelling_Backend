namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class OverviewStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatFunnelStepDto> Funnel { get; set; } = [];
}
