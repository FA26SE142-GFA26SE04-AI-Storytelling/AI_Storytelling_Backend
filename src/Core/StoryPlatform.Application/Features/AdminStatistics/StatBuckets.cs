using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Services;

namespace StoryPlatform.Application.Features.AdminStatistics;

public enum StatGroupBy { Day, Week, Month }

public sealed record StatWindow(DateTime From, DateTime ToExclusive)
{
    public DateTime LastDay => ToExclusive.AddDays(-1);
    public int Days => (int)(ToExclusive - From).TotalDays;
    public bool Contains(DateTime at) => at >= From && at < ToExclusive;
}

public static class StatBuckets
{
    public const int MaxDays = 731;
    public const int MaxBuckets = 120;

    public static StatWindow Resolve(DateTime from, DateTime to)
    {
        var period = ReportPeriod.Resolve(from, to);
        var window = new StatWindow(period.From, period.ToExclusive);
        if (window.Days > MaxDays)
        {
            throw new BadRequestException("Khoảng thời gian tối đa là 2 năm.");
        }

        return window;
    }

    public static StatGroupBy ResolveGroupBy(StatWindow window, StatGroupBy? requested)
    {
        if (requested is { } groupBy)
        {
            if (!Enum.IsDefined(groupBy))
            {
                throw new BadRequestException("Đơn vị gộp không hợp lệ.");
            }

            return groupBy;
        }

        return window.Days switch
        {
            <= 31 => StatGroupBy.Day,
            <= 182 => StatGroupBy.Week,
            _ => StatGroupBy.Month
        };
    }

    public static IReadOnlyList<StatWindow> Split(StatWindow window, StatGroupBy groupBy)
    {
        var buckets = new List<StatWindow>();
        for (var start = window.From; start < window.ToExclusive;)
        {
            if (buckets.Count == MaxBuckets)
            {
                throw new BadRequestException(
                    "Khoảng thời gian quá dài để xem theo đơn vị này, hãy chọn tuần hoặc tháng.");
            }

            // Tính số ngày đến thứ Hai hoặc ngày đầu tháng tiếp theo.
            var daysToNext = groupBy switch
            {
                StatGroupBy.Day => 1,
                StatGroupBy.Week => 7 - (7 + (int)start.DayOfWeek - (int)DayOfWeek.Monday) % 7,
                StatGroupBy.Month => DateTime.DaysInMonth(start.Year, start.Month) - start.Day + 1,
                _ => throw new BadRequestException("Đơn vị gộp không hợp lệ.")
            };
            var daysRemaining = (window.ToExclusive - start).TotalDays;
            var end = daysToNext < daysRemaining ? start.AddDays(daysToNext) : window.ToExclusive;
            buckets.Add(new StatWindow(start, end));
            start = end;
        }

        return buckets;
    }

    public static StatWindow Previous(StatWindow window) =>
        new(window.From.AddDays(-window.Days), window.From);

    /// <summary>Chia cho trị tuyệt đối của kỳ trước để chiều tăng/giảm vẫn đúng khi kỳ trước âm.</summary>
    public static decimal? ChangePercent(decimal value, decimal? previous) =>
        previous is null or 0m
            ? null
            : Math.Round((value - previous.Value) / Math.Abs(previous.Value) * 100m, 1, MidpointRounding.AwayFromZero);

    public static StatMetricDto Metric(decimal value, decimal? previous) => new()
    {
        Value = value,
        Previous = previous,
        ChangePercent = ChangePercent(value, previous)
    };

    public static string ToApiString(StatGroupBy groupBy) => groupBy switch
    {
        StatGroupBy.Day => "day",
        StatGroupBy.Week => "week",
        StatGroupBy.Month => "month",
        _ => throw new BadRequestException("Đơn vị gộp không hợp lệ.")
    };
}
