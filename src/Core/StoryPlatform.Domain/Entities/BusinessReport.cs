using System;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

public class BusinessReport : BaseEntity
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public int StoriesGenerated { get; set; } = 0;
    public int StoriesApproved { get; set; } = 0;
    public int StoriesRejected { get; set; } = 0;
    public int ReadingSessionsCompleted { get; set; } = 0;
    public ReportStatus Status { get; set; } = ReportStatus.Compiling;
    public DateTime? PublishedAt { get; set; }

    /// <summary>Thời điểm chốt số liệu (UTC). Null = tạm tính: kỳ chưa kết thúc, số liệu tính trực tiếp khi đọc.</summary>
    public DateTime? FinalizedAt { get; set; }

    /// <summary>Số liệu doanh thu của kỳ, chụp lại lúc tạo báo cáo (JSON của RevenueStatisticsDto); null với báo cáo cũ.</summary>
    public string? RevenueSnapshotJson { get; set; }

    /// <summary>Số liệu tài khoản người dùng của kỳ, chụp lại lúc tạo báo cáo (JSON của UserAccountStatisticsDto); null với báo cáo cũ.</summary>
    public string? AccountSnapshotJson { get; set; }

    /// <summary>Thống kê Creator của kỳ (Luồng 5, 5e), chụp lại lúc tạo báo cáo (JSON của AdminCreatorStatisticsDto); null với báo cáo cũ.</summary>
    public string? CreatorSnapshotJson { get; set; }
}
