using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public enum PaymentConfirmationFilter { All, Auto, Manual }

public class RevenueStatsQuery : AdminStatisticsQueryDto
{
    public List<int> PlanIds { get; set; } = [];
    public List<PlanType> PlanTypes { get; set; } = [];
    public List<PaymentStatus> Statuses { get; set; } = [];
    public PaymentConfirmationFilter Confirmation { get; set; } = PaymentConfirmationFilter.All;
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
    public bool RevenueExcludedByStatusFilter { get; set; }
    public List<StatBreakdownRowDto> ByPlan { get; set; } = [];
    public List<StatBreakdownRowDto> ByPlanType { get; set; } = [];
    public List<StatBreakdownRowDto> ByStatus { get; set; } = [];
    public List<StatBreakdownRowDto> ByConfirmation { get; set; } = [];
    public List<StatOptionDto> PlanOptions { get; set; } = [];
}
