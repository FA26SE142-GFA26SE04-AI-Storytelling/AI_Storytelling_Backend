using System.Text.Json;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class StatsMetaTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 23, 30, 0, TimeSpan.Zero);
    private readonly InMemoryUnitOfWork _store = new();

    [Fact]
    public async Task DataStartDate_IsMinParentCreatedAtDate()
    {
        _store.Seed(new UserAccount { Role = UserRole.Administrator, CreatedAt = Now.UtcDateTime.AddDays(-90) });
        _store.Seed(new UserAccount { Role = UserRole.User, CreatedAt = Now.UtcDateTime.AddDays(-1) });
        _store.Seed(new UserAccount { Role = UserRole.User, CreatedAt = Now.UtcDateTime.AddDays(-30) });

        var result = await CreateService().GetMetaAsync();

        Assert.Equal(Now.UtcDateTime.AddDays(-30).Date, result.DataStartDate);
        Assert.Equal(Now.UtcDateTime.Date, result.Today);
    }

    [Fact]
    public async Task NoParents_DataStartDateIsToday()
    {
        var result = await CreateService().GetMetaAsync();

        Assert.Equal(Now.UtcDateTime.Date, result.Today);
        Assert.Equal(result.Today, result.DataStartDate);
        var json = JsonSerializer.SerializeToElement(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("2026-12-02", json.GetProperty("dataStartDate").GetString());
        Assert.Equal("2026-12-02", json.GetProperty("today").GetString());
    }

    private AdminStatisticsService CreateService() =>
        new(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)), clock: new FixedClock());

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
