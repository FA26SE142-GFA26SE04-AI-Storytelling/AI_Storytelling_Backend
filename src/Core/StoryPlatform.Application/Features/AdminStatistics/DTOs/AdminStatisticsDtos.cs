namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class StatPeriodDto
{
    public DateTime From { get; set; }
    // Ngày cuối kỳ, tính cả ngày này.
    public DateTime To { get; set; }
}

public class StatMetricDto
{
    public decimal Value { get; set; }
    public decimal? Previous { get; set; }
    public decimal? ChangePercent { get; set; }
}

public class StatSeriesPointDto
{
    public DateTime BucketStart { get; set; }
    // Ngày cuối của điểm, tính cả ngày này.
    public DateTime BucketEnd { get; set; }
    public Dictionary<string, decimal> Values { get; set; } = new();
}

public class StatBreakdownRowDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public decimal Value { get; set; }
    // Tỷ lệ làm tròn đến 4 chữ số thập phân.
    public decimal? Share { get; set; }
}

public abstract class AdminStatisticsBaseDto
{
    public StatPeriodDto Period { get; set; } = new();
    public StatPeriodDto? PreviousPeriod { get; set; }
    public string GroupBy { get; set; } = "day";
    public Dictionary<string, StatMetricDto> Summary { get; set; } = new();
    public List<StatSeriesPointDto> Series { get; set; } = [];
}

public class AdminStatisticsQueryDto
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public StatGroupBy? GroupBy { get; set; }
    public bool Compare { get; set; }
}
