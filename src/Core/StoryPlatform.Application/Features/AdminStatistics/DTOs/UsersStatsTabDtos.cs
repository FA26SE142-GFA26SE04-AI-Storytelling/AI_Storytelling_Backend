using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public enum PurchaseFilter { All, Buyer, NonBuyer }

public class UsersStatsQuery : AdminStatisticsQueryDto
{
    public List<AccountStatus> AccountStatuses { get; set; } = [];
    public PurchaseFilter Purchase { get; set; } = PurchaseFilter.All;
}

public class UsersStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatBreakdownRowDto> ByStatus { get; set; } = [];
    public List<StatBreakdownRowDto> ByPurchase { get; set; } = [];
}
