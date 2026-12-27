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
    public RevenueCreatorPayoutsDto CreatorPayouts { get; set; } = new();
    public List<RevenuePlanDetailDto> PlanDetails { get; set; } = [];
    public RevenueTransactionHealthDto TransactionHealth { get; set; } = new();
    public RevenueTransactionListDto Transactions { get; set; } = new();
}

/// <summary>Giao dịch đã thanh toán trong kỳ theo bộ lọc gói; Items chỉ gồm các giao dịch mới nhất.</summary>
public class RevenueTransactionListDto
{
    public int TotalCount { get; set; }

    /// <summary>False khi người xem không có quyền quản lý thanh toán: PayerName luôn null.</summary>
    public bool PayersVisible { get; set; }
    public List<RevenueTransactionRowDto> Items { get; set; } = [];
}

public class RevenueTransactionRowDto
{
    public int Id { get; set; }
    public DateTime PaidAt { get; set; }
    public string PlanName { get; set; } = "";
    public string PlanType { get; set; } = "";
    public int AmountVnd { get; set; }
    public string? PayerName { get; set; }
}

public class RevenueCreatorPayoutsDto
{
    public long ClosedEarningsVnd { get; set; }
    public long ClosedFundVnd { get; set; }
    public long RetainedFundVnd { get; set; }
    public long PaidOutVnd { get; set; }
    public int PayoutCount { get; set; }
    public int CreatorsPaid { get; set; }

    /// <summary>Số phụ huynh nằm trong CreatorsPaid.</summary>
    public int ParentsPaid { get; set; }
    public long OutstandingBalanceVnd { get; set; }
    public int CreatorsWithBalance { get; set; }

    /// <summary>Số phụ huynh nằm trong CreatorsWithBalance.</summary>
    public int ParentsWithBalance { get; set; }
}

public class RevenuePlanDetailDto
{
    public int PlanId { get; set; }
    public string PlanName { get; set; } = "";
    public string PlanType { get; set; } = "";
    public int PaidTransactions { get; set; }
    public long RevenueVnd { get; set; }
    public long CreatorFundVnd { get; set; }
    public long ProfitVnd { get; set; }
    public decimal? MarginPercent { get; set; }
}

public class RevenueTransactionHealthDto
{
    public int Paid { get; set; }
    public int Pending { get; set; }
    public int Expired { get; set; }
    public int MismatchAmount { get; set; }
    public long MismatchAmountVnd { get; set; }
    public int ManuallyMarkedPaid { get; set; }
    public long ManuallyMarkedPaidVnd { get; set; }
    public decimal? PaymentSuccessRate { get; set; }
}
