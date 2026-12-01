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

public class UsersStatsTabTests
{
    private static readonly DateTime From = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddDays(29);
    private readonly InMemoryUnitOfWork _store = new();
    private readonly AdminStatisticsService _sut;

    public UsersStatsTabTests()
    {
        _sut = new AdminStatisticsService(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)));
        _store.Seed(new SubscriptionPlan { Id = 1, PlanType = PlanType.Reading, Audience = PlanAudience.User });
        _store.Seed(new SubscriptionPlan { Id = 2, PlanType = PlanType.CreatorPack, Audience = PlanAudience.Creator });
    }

    [Fact]
    public async Task DefaultFilters_MatchLegacyAccountStatistics()
    {
        Account(1, From.AddDays(-1), lastLoginAt: From);
        Account(2, To.AddHours(23), AccountStatus.Suspended);
        Account(3, From.AddDays(-1));
        Account(4, From, role: UserRole.ContentCreator);
        Account(5, To.AddDays(1));
        SignedIn(2, To.AddHours(23));
        SignedIn(4, From);
        _store.Seed(new ChildProfile { Id = 10, OwnerUserId = 3, CreatedAt = From, Status = ChildProfileStatus.Active });
        _store.Seed(new ChildProfile { Id = 11, OwnerUserId = 1, CreatedAt = From, Status = ChildProfileStatus.Deleted });
        _store.Seed(new ReadingSession { ChildProfileId = 10, StoryId = 1, StartedAt = From });

        var legacy = await new UserAccountStatisticsService(_store).GetAsync(From, To);
        var result = await _sut.GetUsersAsync(Query());

        Assert.Equal(legacy.TotalParentAccounts, result.Summary["totalAccounts"].Value);
        Assert.Equal(legacy.NewAccounts, result.Summary["newAccounts"].Value);
        Assert.Equal(legacy.ActiveAccounts, result.Summary["activeAccounts"].Value);
        Assert.Equal(legacy.LockedOrDisabledAccounts, result.Summary["suspendedAccounts"].Value);
        Assert.Equal(legacy.ChildProfiles, result.Summary["childProfiles"].Value);
    }

    [Fact]
    public async Task AccountStatusFilter_CountsOnlyThatStatus()
    {
        Account(1, From);
        Account(2, From);
        Account(3, From, AccountStatus.Suspended);
        _store.Seed(new ChildProfile { Id = 10, OwnerUserId = 1, CreatedAt = From, Status = ChildProfileStatus.Active });
        _store.Seed(new ChildProfile { Id = 11, OwnerUserId = 3, CreatedAt = From, Status = ChildProfileStatus.Active });
        var query = Query();
        query.AccountStatuses = [AccountStatus.Suspended];

        var result = await _sut.GetUsersAsync(query);

        Assert.Equal(1m, result.Summary["totalAccounts"].Value);
        Assert.Equal(1m, result.Summary["childProfiles"].Value);
        Assert.Equal(1m, Assert.Single(result.ByStatus, row => row.Key == "Suspended").Value);
        Assert.Equal(1m, result.ByStatus.Sum(row => row.Value));
    }

    [Fact]
    public async Task PurchaseBuyer_RequiresParentPlanPaidBeforePeriodEnd()
    {
        Account(1, From.AddDays(-1));
        Account(2, From.AddDays(-1));
        Account(3, From.AddDays(-1));
        Paid(1, 1, From);
        Paid(2, 1, To.AddDays(1));
        Paid(3, 2, From);
        var query = Query();
        query.Purchase = PurchaseFilter.Buyer;
        query.Compare = true;

        var result = await _sut.GetUsersAsync(query);

        Assert.Equal(1m, result.Summary["buyers"].Value);
        Assert.Equal(1m, result.Summary["totalAccounts"].Value);
        Assert.Equal(0m, result.Summary["totalAccounts"].Previous);
        Assert.Collection(result.ByPurchase,
            row => Assert.Equal(("Buyer", 1m), (row.Key, row.Value)),
            row => Assert.Equal(("NonBuyer", 0m), (row.Key, row.Value)));
    }

    [Fact]
    public async Task ConversionRate_RoundsToOneDecimal()
    {
        Account(1, From);
        Account(2, From);
        Account(3, From);
        Paid(1, 1, From);

        var result = await _sut.GetUsersAsync(Query());

        Assert.Equal(33.3m, result.Summary["conversionRate"].Value);
    }

    [Fact]
    public async Task Series_ActiveCountedPerBucket()
    {
        Account(1, From, lastLoginAt: From.AddDays(2));
        SignedIn(1, From);
        SignedIn(1, From.AddDays(2));
        var query = new UsersStatsQuery { From = From, To = From.AddDays(2), GroupBy = StatGroupBy.Day };

        var result = await _sut.GetUsersAsync(query);

        Assert.Equal(new[] { 1m, 0m, 1m }, result.Series.Select(point => point.Values["activeAccounts"]));
        Assert.Equal(new[] { 1m, 0m, 0m }, result.Series.Select(point => point.Values["newAccounts"]));
        Assert.Equal(1m, result.Summary["activeAccounts"].Value);
    }

    [Fact]
    public async Task EmptyPeriod_ZeroConversion()
    {
        var result = await _sut.GetUsersAsync(Query());

        Assert.Equal(0m, result.Summary["conversionRate"].Value);
        Assert.Equal(30, result.Series.Count);
        Assert.All(result.Series, point => Assert.All(point.Values.Values, value => Assert.Equal(0m, value)));
    }

    private static UsersStatsQuery Query() => new() { From = From, To = To };

    private void Account(int id, DateTime createdAt, AccountStatus status = AccountStatus.Active,
        DateTime? lastLoginAt = null, UserRole role = UserRole.User) =>
        _store.Seed(new UserAccount
        {
            Id = id, Email = $"u{id}@x.com", Username = $"u{id}", Role = role, Status = status,
            CreatedAt = createdAt, LastLoginAt = lastLoginAt
        });

    private void SignedIn(int userId, DateTime at) =>
        _store.Seed(new RefreshToken
        {
            UserAccountId = userId, TokenHash = $"h{userId}{at.Ticks}", IssuedAt = at, ExpiresAt = at.AddDays(7)
        });

    private void Paid(int userId, int planId, DateTime at) =>
        _store.Seed(new PaymentTransaction
        {
            PayerUserId = userId, PlanId = planId, TransactionCode = $"USERSTAT{userId}",
            Status = PaymentStatus.Paid, CreatedAt = at.AddMinutes(-3), PaidAt = at, ExpiresAt = at.AddMinutes(15)
        });
}
