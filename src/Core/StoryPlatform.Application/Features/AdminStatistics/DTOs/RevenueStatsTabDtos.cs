using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class RevenueStatsQuery : AdminStatisticsQueryDto
{
    public List<int> PlanIds { get; set; } = [];
    public List<PlanType> PlanTypes { get; set; } = [];
}

public class StatOptionDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Type { get; set; }
    public bool IsActive { get; set; }
}

public class RevenueStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatBreakdownRowDto> ByPlan { get; set; } = [];
    public List<StatBreakdownRowDto> ByPlanType { get; set; } = [];
    public List<StatOptionDto> PlanOptions { get; set; } = [];
}
