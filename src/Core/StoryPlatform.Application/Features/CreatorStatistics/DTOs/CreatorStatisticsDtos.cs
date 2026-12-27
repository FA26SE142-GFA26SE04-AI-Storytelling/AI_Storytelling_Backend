using System.Text.Json.Serialization;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorStatistics.DTOs;

/// <summary>
/// Thống kê lượt đọc truyện của một Creator trong một kỳ (F-21). Chỉ có số tổng hợp, không có dữ liệu của trẻ.
/// </summary>
public class CreatorReadingStatisticsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public int Views { get; set; }
    public int Favorites { get; set; }
    public int CompletedReadings { get; set; }
    public int ValidReads { get; set; }
    public decimal CompletionRate { get; set; }
    public List<CreatorStoryReadingDto> Stories { get; set; } = [];
}

public class CreatorStoryReadingDto
{
    public int StoryId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string AgeBand { get; set; } = string.Empty;
    /// <summary>Tuổi cụ thể (6–10); null với truyện tạo trước khi có trường này.</summary>
    public int? TargetAge { get; set; }
    public string? Genre { get; set; }
    public bool IsPublished { get; set; }
    /// <summary>Số phiên đọc được mở trong kỳ.</summary>
    public int Views { get; set; }
    /// <summary>Số trẻ đang đánh dấu yêu thích truyện (số hiện tại, không theo kỳ).</summary>
    public int Favorites { get; set; }
    /// <summary>Trong các phiên mở trong kỳ, số phiên đã đọc hết.</summary>
    public int CompletedReadings { get; set; }
    /// <summary>Lượt đọc hợp lệ của kỳ, là đầu vào chia quỹ Creator.</summary>
    public int ValidReads { get; set; }
    /// <summary>CompletedReadings ÷ Views, từ 0 đến 1; bằng 0 khi chưa có lượt xem.</summary>
    public decimal CompletionRate { get; set; }
}

/// <summary>
/// Thu nhập của Creator trong khoảng xem: ngày đã chốt lấy số đã cộng vào số dư, ngày chưa chốt là ước tính tới hôm nay. Chi trả thực hiện ngoài hệ thống.
/// </summary>
public class CreatorRevenueStatisticsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }

    public decimal ReadingFundRate { get; set; }
    public decimal CreativeFundRate { get; set; }
    /// <summary>Tỷ lệ quỹ của gói bổ sung phụ huynh có lượt đọc.</summary>
    public decimal AddOnFundRate { get; set; }
    /// <summary>Thời gian đọc tối thiểu (giây) để một lượt đọc được tính là hợp lệ.</summary>
    public int MinimumReadSeconds { get; set; }
    public int ValidReadsPerStoryPerChildPerDay { get; set; }
    public int ValidReadsPerChildPerDay { get; set; }
    public int ValidReadsPerFamilyPerMonth { get; set; }

    public int MyValidReads { get; set; }
    /// <summary>Thu nhập của các kỳ đã chốt, lấy từ bút toán số dư.</summary>
    public long ClosedEarningsVnd { get; set; }
    /// <summary>Ước tính cho những ngày chưa chốt, chỉ tới hết hôm nay.</summary>
    public long UnclosedEstimatedEarningsVnd { get; set; }
    /// <summary>Ngày cuối của kỳ đã chốt gần nhất chạm khoảng xem.</summary>
    public DateTime? ClosedThrough { get; set; }
    public long EstimatedEarningsVnd { get; set; }
    /// <summary>Tổng lượt đọc hợp lệ bị loại khỏi thu nhập do truyện bị gỡ vì vi phạm trong khoảng xem.</summary>
    public int ForfeitedValidReads { get; set; }
    /// <summary>Ước tính thu nhập từ các lượt bị loại; không bị trừ vào thu nhập đã tính.</summary>
    public long ForfeitedEarningsVnd { get; set; }
    public List<CreatorStoryRevenueDto> Stories { get; set; } = [];
}

public class CreatorStoryRevenueDto
{
    public int StoryId { get; set; }
    public string Title { get; set; } = string.Empty;
    public int ValidReads { get; set; }
    public long EstimatedEarningsVnd { get; set; }
    /// <summary>Số lượt hợp lệ bị loại do truyện này bị gỡ vì vi phạm trong khoảng xem.</summary>
    public int ForfeitedValidReads { get; set; }
    /// <summary>Ước tính thu nhập từ lượt bị loại của truyện này.</summary>
    public long ForfeitedEarningsVnd { get; set; }
    /// <summary>Thời điểm truyện bị gỡ vì vi phạm; null với lý do gỡ khác.</summary>
    public DateTime? RemovedForViolationAt { get; set; }
    /// <summary>Lý do gỡ truyện vi phạm; null với lý do gỡ khác.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ArchivedReason? ArchivedReason { get; set; }
}

/// <summary>
/// Thống kê nội dung của một Creator (F-22): số truyện theo trạng thái, kết quả gửi duyệt trong kỳ, lượt còn lại và
/// tiến độ tới hạng Creator đối tác. Chỉ có số tổng hợp của chính Creator, không có nội dung truyện hay dữ liệu của trẻ.
/// </summary>
public class CreatorContentStatisticsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }

    /// <summary>Truyện chưa archive của Creator: Published, chờ duyệt, Ready (chưa gửi) và Nháp; mỗi truyện chỉ vào một nhóm.</summary>
    public int Draft { get; set; }
    public int Ready { get; set; }
    public int PendingReview { get; set; }
    public int Published { get; set; }

    /// <summary>Lượt gửi duyệt trong kỳ theo kết quả (Approved / Rejected / ChangesRequested tính theo ngày quyết định).</summary>
    public int SubmissionsApproved { get; set; }
    public int SubmissionsRejected { get; set; }
    public int SubmissionsChangesRequested { get; set; }
    /// <summary>Số lượt Creator tự rút trong kỳ (theo ngày rút).</summary>
    public int SubmissionsWithdrawn { get; set; }

    /// <summary>Tổng lượt AI còn lại theo hạn mức Creator.</summary>
    public int RemainingAiCredits { get; set; }
    /// <summary>Tổng lượt gửi duyệt còn lại theo hạn mức Creator.</summary>
    public int RemainingSubmitCredits { get; set; }

    /// <summary>Hạng hiện tại (hiện luôn là "Creator"; chưa có việc nâng hạng đối tác).</summary>
    public string Tier { get; set; } = string.Empty;
    public PartnerProgressDto PartnerProgress { get; set; } = new();
}

/// <summary>Tiến độ tới hạng Creator đối tác trong số ngày cấu hình tại <see cref="PlanSettings.PartnerWindowDays"/> (mặc định 90), độc lập với kỳ người dùng chọn.</summary>
public class PartnerProgressDto
{
    public DateTime WindowStart { get; set; }
    public DateTime WindowEnd { get; set; }
    /// <summary>Số ngày đã dùng để tính cửa sổ tiến độ.</summary>
    public int WindowDays { get; set; }
    /// <summary>True khi mọi tiêu chí đều đạt.</summary>
    public bool IsEligible { get; set; }
    public List<PartnerCriterionDto> Criteria { get; set; } = [];
}

public class PartnerCriterionDto
{
    /// <summary>published_stories, completion_rate, valid_reads hoặc no_violation_removals.</summary>
    public string Key { get; set; } = string.Empty;
    public decimal Current { get; set; }
    /// <summary>Ngưỡng cần đạt (tối thiểu); riêng no_violation_removals là mức tối đa cho phép.</summary>
    public decimal Target { get; set; }
    public bool Met { get; set; }
}

/// <summary>Thu nhập của mọi Creator trong một kỳ chia tiền (Luồng 5, 5h): nguồn để chốt kỳ và cộng vào số dư.</summary>
public class CreatorPeriodEarningsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public long CreatorFundVnd { get; set; }
    public int TotalValidReads { get; set; }
    /// <summary>Chỉ các Creator có ít nhất một lượt đọc hợp lệ trong kỳ.</summary>
    public List<CreatorPeriodEarningDto> Creators { get; set; } = [];
}

public class CreatorPeriodEarningDto
{
    public int CreatorUserId { get; set; }
    public int ValidReads { get; set; }
    public long EarningsVnd { get; set; }
}

/// <summary>
/// Thống kê Creator cho Administrator (Luồng 5, 5e): tổng hợp của kỳ và từng Creator. Lượt xem, lượt đọc hợp lệ và thu nhập
/// dự kiến tính như thống kê cá nhân của Creator (5f); lượt yêu thích là số đang yêu thích tại lúc xem.
/// </summary>
public class AdminCreatorStatisticsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }

    /// <summary>Số tài khoản Content Creator (mọi trạng thái, trừ đã xoá).</summary>
    public int TotalCreators { get; set; }
    public int ActiveCreators { get; set; }
    public int PartnerCreators { get; set; }
    /// <summary>Số phụ huynh có ít nhất một truyện chia sẻ; không tính vào ba số trên.</summary>
    public int ParentAuthors { get; set; }
    /// <summary>Creator có ít nhất một truyện tạo trong kỳ hoặc một lượt xem trong kỳ.</summary>
    public int CreatorsWithActivity { get; set; }

    public int StoriesCreated { get; set; }
    public int PublishedStories { get; set; }
    public int Views { get; set; }
    public int Favorites { get; set; }
    public int CompletedReadings { get; set; }
    public int ValidReads { get; set; }

    public long CreatorFundVnd { get; set; }
    /// <summary>Tổng thu nhập của các kỳ đã chốt.</summary>
    public long ClosedEarningsVnd { get; set; }
    /// <summary>Ước tính thu nhập của các ngày chưa chốt, tới hết hôm nay.</summary>
    public long UnclosedEstimatedEarningsVnd { get; set; }
    /// <summary>Ngày cuối của kỳ đã chốt gần nhất chạm khoảng xem.</summary>
    public DateTime? ClosedThrough { get; set; }
    /// <summary>Tổng thu nhập dự kiến của mọi Creator (≤ quỹ vì làm tròn xuống từng Creator).</summary>
    public long EstimatedEarningsVnd { get; set; }

    /// <summary>Từng Creator, thu nhập dự kiến cao nhất trước.</summary>
    public List<AdminCreatorStatisticsRowDto> Creators { get; set; } = [];
}

public class AdminCreatorStatisticsRowDto
{
    public int CreatorUserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    /// <summary>"ContentCreator" hoặc "User" (phụ huynh từng chia sẻ truyện).</summary>
    public string AccountRole { get; set; } = nameof(UserRole.ContentCreator);
    /// <summary>Standard hoặc Partner.</summary>
    public string Tier { get; set; } = string.Empty;
    /// <summary>Số truyện Creator tạo trong kỳ.</summary>
    public int StoriesCreated { get; set; }
    /// <summary>Số truyện đang Published.</summary>
    public int PublishedStories { get; set; }
    public int Views { get; set; }
    public int Favorites { get; set; }
    public int CompletedReadings { get; set; }
    public int ValidReads { get; set; }
    /// <summary>Thu nhập của kỳ đã chốt, lấy từ bút toán số dư.</summary>
    public long ClosedEarningsVnd { get; set; }
    /// <summary>Ước tính thu nhập chưa chốt tới hết hôm nay.</summary>
    public long UnclosedEstimatedEarningsVnd { get; set; }
    public long EstimatedEarningsVnd { get; set; }
}

public enum CreatorActivityKind { StoryCreated, View, ValidRead }

public sealed record CreatorActivityEvent(int CreatorUserId, CreatorActivityKind Kind, DateTime At);

public sealed record AdminCreatorActivity(
    AdminCreatorStatisticsDto Overview, IReadOnlyList<CreatorActivityEvent> Events);
