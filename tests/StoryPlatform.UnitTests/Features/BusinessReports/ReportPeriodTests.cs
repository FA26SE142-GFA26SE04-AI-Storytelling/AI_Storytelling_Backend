using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.BusinessReports.Services;
using Xunit;

namespace StoryPlatform.UnitTests.Features.BusinessReports;

public class ReportPeriodTests
{
    internal const string InvalidPeriodMessage =
        "Vui lòng chọn ngày bắt đầu và ngày kết thúc hợp lệ cho kỳ báo cáo (từ năm 2000 đến năm 2100).";

    [Fact]
    public void Resolve_DefaultDates_ThrowsBadRequestWithPeriodMessage()
    {
        var error = Assert.Throws<BadRequestException>(() => ReportPeriod.Resolve(default, default));

        Assert.Equal(InvalidPeriodMessage, error.Message);
    }

    [Fact]
    public void Resolve_MissingEnd_ThrowsBadRequest()
    {
        var error = Assert.Throws<BadRequestException>(() => ReportPeriod.Resolve(UtcDate(2026, 11, 1), default));

        Assert.Equal(InvalidPeriodMessage, error.Message);
    }

    [Fact]
    public void Resolve_MissingStart_ThrowsBadRequest()
    {
        var error = Assert.Throws<BadRequestException>(() => ReportPeriod.Resolve(default, UtcDate(2026, 11, 30)));

        Assert.Equal(InvalidPeriodMessage, error.Message);
    }

    [Fact]
    public void Resolve_DateBefore2000_ThrowsBadRequest()
    {
        var error = Assert.Throws<BadRequestException>(() =>
            ReportPeriod.Resolve(UtcDate(1999, 12, 31), UtcDate(2026, 1, 1)));

        Assert.Equal(InvalidPeriodMessage, error.Message);
    }

    [Fact]
    public void Resolve_DateAfter2100_ThrowsBadRequest()
    {
        var error = Assert.Throws<BadRequestException>(() =>
            ReportPeriod.Resolve(UtcDate(2026, 1, 1), UtcDate(2101, 1, 1)));

        Assert.Equal(InvalidPeriodMessage, error.Message);
    }

    [Fact]
    public void Resolve_BoundaryDates_AreAccepted()
    {
        Assert.Equal((UtcDate(2000, 1, 1), UtcDate(2000, 1, 2)),
            ReportPeriod.Resolve(UtcDate(2000, 1, 1), UtcDate(2000, 1, 1)));
        Assert.Equal(UtcDate(2101, 1, 1),
            ReportPeriod.Resolve(UtcDate(2100, 12, 31), UtcDate(2100, 12, 31)).ToExclusive);
    }

    [Fact]
    public void Resolve_EndBeforeStart_KeepsExistingMessage()
    {
        var error = Assert.Throws<BadRequestException>(() =>
            ReportPeriod.Resolve(UtcDate(2026, 12, 2), UtcDate(2026, 12, 1)));

        Assert.Equal("PeriodEnd không được trước PeriodStart.", error.Message);
    }

    [Fact]
    public void Resolve_ValidPeriod_IsUnchanged()
    {
        var (from, toExclusive) = ReportPeriod.Resolve(UtcDate(2026, 11, 1), UtcDate(2026, 11, 30));

        Assert.Equal(UtcDate(2026, 11, 1), from);
        Assert.Equal(UtcDate(2026, 12, 1), toExclusive);
        Assert.Equal(DateTimeKind.Utc, from.Kind);
        Assert.Equal(DateTimeKind.Utc, toExclusive.Kind);
    }

    private static DateTime UtcDate(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);
}
