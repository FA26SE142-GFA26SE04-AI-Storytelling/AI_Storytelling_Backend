using StoryPlatform.Application.Features.AdminStatistics;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class OverviewStatsTabTests
{
    private static readonly DateTime From = new(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Summary_HasFiveKeys_AndSeriesHasSameKeys()
    {
        var store = new InMemoryUnitOfWork();
        store.Seed(new UserAccount { Id = 1, Role = UserRole.User, CreatedAt = From.AddDays(-1) });
        var child = new ChildProfile { Id = 1, OwnerUserId = 1, CreatedAt = From.AddDays(-1) };
        store.Seed(child);
        store.Seed(new ReadingSession
        {
            ChildProfileId = child.Id, ChildProfile = child, Status = SessionStatus.Completed,
            StartedAt = From.AddMinutes(-10), CompletedAt = From.AddMinutes(10)
        });
        var result = await Service(store).GetOverviewAsync(new AdminStatisticsQueryDto
        {
            From = From, To = From.AddDays(13), Compare = true, GroupBy = StatGroupBy.Week
        });
        string[] keys = ["activeChildren", "activeParents", "completedReadings", "newParents", "revenue"];

        Assert.Equal(keys, result.Summary.Keys.OrderBy(key => key));
        var previous = Assert.IsType<List<StatSeriesPointDto>>(result.PreviousSeries);
        Assert.Equal(3, result.Series.Count);
        Assert.Equal(3, previous.Count);
        Assert.Equal(From.AddDays(-14), previous[0].BucketStart);
        Assert.All(result.Series.Concat(previous),
            point => Assert.Equal(keys, point.Values.Keys.OrderBy(key => key)));
        Assert.Equal(1m, result.Summary["completedReadings"].Value);
        Assert.Equal(0m, result.Summary["activeChildren"].Value);
        Assert.Equal(1m, result.Summary["activeChildren"].Previous);
        Assert.Equal(1m, result.Summary["activeParents"].Previous);
        Assert.Equal(1m, result.Summary["newParents"].Previous);
        Assert.Equal(1m, result.Series[0].Values["completedReadings"]);
        Assert.Equal(1m, previous[2].Values["activeParents"]);
    }

    [Fact]
    public async Task Funnel_CountsParentsRegisteredInPeriod()
    {
        var store = new InMemoryUnitOfWork();
        for (var id = 1; id <= 4; id++)
        {
            store.Seed(new UserAccount { Id = id, Role = UserRole.User, CreatedAt = id == 4 ? From.AddDays(-1) : From });
            if (id == 3)
            {
                continue;
            }

            var child = new ChildProfile { Id = id, OwnerUserId = id, Status = ChildProfileStatus.Active };
            store.Seed(child);
            if (id != 2)
            {
                store.Seed(new ReadingSession
                {
                    ChildProfileId = id, ChildProfile = child, Status = SessionStatus.Completed,
                    StartedAt = From.AddDays(-3), CompletedAt = From.AddDays(-2)
                });
            }
        }

        foreach (var id in new[] { 1, 3, 4 })
        {
            store.Seed(new PaymentTransaction { Id = id, PayerUserId = id, Status = PaymentStatus.Paid, PaidAt = From.AddDays(2) });
        }

        var result = await Service(store).GetOverviewAsync(new() { From = From, To = From });

        Assert.Equal(
            new[] { ("registered", "Đăng ký", 3m), ("childCreated", "Tạo hồ sơ bé", 2m),
                ("childRead", "Bé đọc xong truyện", 1m), ("paid", "Trả phí", 2m) },
            result.Funnel.Select(step => (step.Key, step.Label, step.Value)));
        Assert.Null(result.PreviousSeries);
    }

    [Fact]
    public async Task Funnel_EmptyPeriod_AllStepsZero()
    {
        var result = await Service(new InMemoryUnitOfWork()).GetOverviewAsync(new() { From = From, To = From });

        Assert.Equal(new[] { "registered", "childCreated", "childRead", "paid" }, result.Funnel.Select(step => step.Key));
        Assert.All(result.Funnel, step => Assert.Equal(0m, step.Value));
    }

    [Fact]
    public async Task Revenue_EqualsRevenueTab()
    {
        var store = new InMemoryUnitOfWork();
        store.Seed(new PaymentTransaction
        {
            Id = 1, Amount = 49000, Status = PaymentStatus.Paid, CreatedAt = From.AddDays(-2), PaidAt = From
        });
        store.Seed(new PaymentTransaction
        {
            Id = 2, Amount = 99000, Status = PaymentStatus.Paid, PaidAt = From.AddDays(-1)
        });
        store.Seed(new PaymentTransaction
        {
            Id = 3, Amount = 20000, Status = PaymentStatus.Pending, CreatedAt = From, PaidAt = From
        });
        var service = Service(store);

        var overview = await service.GetOverviewAsync(new() { From = From, To = From, Compare = true });
        var revenue = await service.GetRevenueAsync(new() { From = From, To = From, Compare = true });

        Assert.Equal(49000m, overview.Summary["revenue"].Value);
        Assert.Equal(revenue.Summary["revenue"].Value, overview.Summary["revenue"].Value);
        Assert.Equal(revenue.Summary["revenue"].Previous, overview.Summary["revenue"].Previous);
        Assert.Equal(99000m, Assert.Single(overview.PreviousSeries!).Values["revenue"]);
    }

    private static AdminStatisticsService Service(InMemoryUnitOfWork store) =>
        new(store, new CreatorStatisticsService(store, new RevenueStatisticsService(store)));
}
