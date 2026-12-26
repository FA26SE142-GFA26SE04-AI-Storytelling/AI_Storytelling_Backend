using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class StatBucketsTests
{
    [Fact]
    public void Resolve_RejectsRangeLongerThan731Days()
    {
        var from = UtcDate(2026, 1, 1);

        var error = Assert.Throws<BadRequestException>(() => StatBuckets.Resolve(from, UtcDate(2028, 1, 2)));

        Assert.Equal("Khoảng thời gian tối đa là 2 năm.", error.Message);
        Assert.Equal(731, StatBuckets.Resolve(from, UtcDate(2028, 1, 1)).Days);
    }

    [Fact]
    public void Resolve_RejectsEndBeforeStart()
    {
        var error = Assert.Throws<BadRequestException>(() =>
            StatBuckets.Resolve(UtcDate(2026, 12, 2), UtcDate(2026, 12, 1)));

        Assert.Equal("PeriodEnd không được trước PeriodStart.", error.Message);
    }

    [Theory]
    [InlineData(1, StatGroupBy.Day)]
    [InlineData(31, StatGroupBy.Day)]
    [InlineData(32, StatGroupBy.Week)]
    [InlineData(182, StatGroupBy.Week)]
    [InlineData(183, StatGroupBy.Month)]
    public void ResolveGroupBy_AutoPicksByLength(int days, StatGroupBy expected)
    {
        var from = UtcDate(2026, 1, 1);
        var window = new StatWindow(from, from.AddDays(days));

        Assert.Equal(expected, StatBuckets.ResolveGroupBy(window, null));
    }

    [Fact]
    public void ResolveGroupBy_KeepsRequestedValue()
    {
        var window = new StatWindow(UtcDate(2026, 12, 1), UtcDate(2026, 12, 8));

        Assert.Equal(StatGroupBy.Month, StatBuckets.ResolveGroupBy(window, StatGroupBy.Month));
    }

    [Fact]
    public void Split_Week_StartsMondayAndClipsEnds()
    {
        var window = StatBuckets.Resolve(UtcDate(2026, 11, 26), UtcDate(2026, 12, 3));

        var buckets = StatBuckets.Split(window, StatGroupBy.Week);

        Assert.Equal(
            new[]
            {
                new StatWindow(UtcDate(2026, 11, 26), UtcDate(2026, 11, 30)),
                new StatWindow(UtcDate(2026, 11, 30), UtcDate(2026, 12, 4))
            },
            buckets);
        Assert.Equal(UtcDate(2026, 11, 29), buckets[0].LastDay);
        Assert.Equal(UtcDate(2026, 12, 3), buckets[1].LastDay);
    }

    [Fact]
    public void Split_Month_ClipsToPeriod()
    {
        var window = StatBuckets.Resolve(UtcDate(2026, 10, 15), UtcDate(2026, 12, 10));

        var buckets = StatBuckets.Split(window, StatGroupBy.Month);

        Assert.Equal(
            new[]
            {
                new StatWindow(UtcDate(2026, 10, 15), UtcDate(2026, 11, 1)),
                new StatWindow(UtcDate(2026, 11, 1), UtcDate(2026, 12, 1)),
                new StatWindow(UtcDate(2026, 12, 1), UtcDate(2026, 12, 11))
            },
            buckets);
    }

    [Fact]
    public void Split_Day_ReturnsEveryDay()
    {
        var window = StatBuckets.Resolve(UtcDate(2026, 12, 1), UtcDate(2026, 12, 7));

        var buckets = StatBuckets.Split(window, StatGroupBy.Day);

        var expected = Enumerable.Range(1, 7)
            .Select(day => new StatWindow(UtcDate(2026, 12, day), UtcDate(2026, 12, day + 1)));
        Assert.Equal(expected, buckets);
    }

    [Fact]
    public void Split_TooManyBuckets_Throws()
    {
        var window = StatBuckets.Resolve(UtcDate(2026, 1, 1), UtcDate(2026, 12, 31));

        var error = Assert.Throws<BadRequestException>(() => StatBuckets.Split(window, StatGroupBy.Day));

        Assert.Equal("Khoảng thời gian quá dài để xem theo đơn vị này, hãy chọn tuần hoặc tháng.", error.Message);
    }

    [Fact]
    public void Previous_IsSameLengthImmediatelyBefore()
    {
        var window = StatBuckets.Resolve(UtcDate(2026, 12, 1), UtcDate(2026, 12, 31));

        var previous = StatBuckets.Previous(window);

        Assert.Equal(UtcDate(2026, 10, 31), previous.From);
        Assert.Equal(UtcDate(2026, 11, 30), previous.LastDay);
        Assert.Equal(window.From, previous.ToExclusive);
        Assert.Equal(window.Days, previous.Days);
    }

    [Theory]
    [MemberData(nameof(ChangePercentData))]
    public void ChangePercent_Cases(decimal value, decimal? previous, decimal? expected)
    {
        Assert.Equal(expected, StatBuckets.ChangePercent(value, previous));
    }

    public static TheoryData<decimal, decimal?, decimal?> ChangePercentData => new()
    {
        { 150m, 100m, 50.0m },
        { 75m, 100m, -25.0m },
        { 1m, 3m, -66.7m },
        { -86900m, -158000m, 45.0m },
        { -150m, -100m, -50.0m },
        { 50m, -100m, 150.0m },
        { -50m, 100m, -150.0m },
        { 5m, 0m, null },
        { 5m, null, null }
    };

    private static DateTime UtcDate(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    // ---------- Đơn vị gộp không hợp lệ ----------

    private const StatGroupBy InvalidGroupBy = (StatGroupBy)99;

    [Fact]
    public void ResolveGroupBy_UndefinedValue_IsBadRequest()
    {
        var window = new StatWindow(UtcDate(2026, 12, 1), UtcDate(2026, 12, 8));

        var error = Assert.Throws<BadRequestException>(() => StatBuckets.ResolveGroupBy(window, InvalidGroupBy));

        Assert.Equal("Đơn vị gộp không hợp lệ.", error.Message);
    }

    [Fact]
    public void Split_UndefinedValue_IsBadRequest()
    {
        var window = StatBuckets.Resolve(UtcDate(2026, 12, 1), UtcDate(2026, 12, 7));

        Assert.Throws<BadRequestException>(() => StatBuckets.Split(window, InvalidGroupBy));
    }

    [Theory]
    [InlineData(StatGroupBy.Day, "day")]
    [InlineData(StatGroupBy.Week, "week")]
    [InlineData(StatGroupBy.Month, "month")]
    public void ToApiString_MapsEachDefinedValue(StatGroupBy groupBy, string expected) =>
        Assert.Equal(expected, StatBuckets.ToApiString(groupBy));

    [Fact]
    public void ToApiString_UndefinedValue_IsBadRequest() =>
        Assert.Throws<BadRequestException>(() => StatBuckets.ToApiString(InvalidGroupBy));
}
