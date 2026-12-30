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

    /// <summary>
    /// Số bản ghi làm nên một tỉ lệ hoặc trung bình của Summary, cùng khoá: approvalRate (truyện đã duyệt hoặc bị từ chối),
    /// avgReviewHours (hồ sơ có thời gian duyệt). Bằng 0 nghĩa là chưa có dữ liệu, không phải 0% hay 0 giờ.
    /// </summary>
    public Dictionary<string, StatMetricDto> SampleSizes { get; set; } = [];
}
