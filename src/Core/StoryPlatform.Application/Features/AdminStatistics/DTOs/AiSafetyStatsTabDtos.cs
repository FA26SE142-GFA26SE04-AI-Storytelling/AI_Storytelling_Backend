using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class AiSafetyStatsQuery : AdminStatisticsQueryDto
{
    public List<StoryScope> Scopes { get; set; } = [];
}

public class AiSafetyStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatFunnelStepDto> Pipeline { get; set; } = [];
    public List<StatBreakdownRowDto> ByReportReason { get; set; } = [];
    public List<StatBreakdownRowDto> ByReviewOutcome { get; set; } = [];
    public List<StatBreakdownRowDto> ByAgeBand { get; set; } = [];
}
