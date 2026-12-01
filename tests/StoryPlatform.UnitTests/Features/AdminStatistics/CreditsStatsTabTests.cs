using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

public class CreditsStatsTabTests
{
    private static readonly DateTime From = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddDays(29);
    private readonly InMemoryUnitOfWork _store = new();
    private readonly RevenueStatisticsService _legacy;
    private readonly AdminStatisticsService _sut;

    public CreditsStatsTabTests()
    {
        _legacy = new RevenueStatisticsService(_store);
        _sut = new AdminStatisticsService(_store, new CreatorStatisticsService(_store, _legacy));
    }

    [Fact]
    public async Task DefaultFilters_MatchLegacyCreditCounts()
    {
        var trial = Lot(CreditSource.Trial, 3, From);
        var addOn = Lot(CreditSource.AddOn, 2, To.AddHours(23));
        var olderLot = Lot(CreditSource.Trial, 4, From.AddDays(-1));
        var submissionLot = Lot(CreditSource.CreatorMonthly, 10, From, CreditType.Submit);
        Usage(trial, 1, From);
        Usage(addOn, 2, To.AddHours(23));
        Usage(olderLot, 1, From);
        Usage(olderLot, 1, To.AddDays(1));
        Usage(submissionLot, 1, From, reason: CreditUsageReason.PublicSubmission);

        var legacy = await _legacy.GetAsync(From, To);
        var result = await _sut.GetCreditsAsync(Query());

        Assert.Equal(5m, legacy.CreditsGranted);
        Assert.Equal(4m, legacy.CreditsUsed);
        Assert.Equal(legacy.CreditsGranted, result.Summary["granted"].Value);
        Assert.Equal(legacy.CreditsUsed, result.Summary["used"].Value);
        Assert.Equal(5m, result.Series.Sum(point => point.Values["granted"]));
        Assert.Equal(4m, result.Series.Sum(point => point.Values["used"]));
        Assert.Equal(0.6m, Assert.Single(result.GrantedBySource, row => row.Key == "Trial").Share);
        Assert.Equal(0.5m, Assert.Single(result.UsedBySource, row => row.Key == "Trial").Share);
    }

    [Fact]
    public async Task RefundedUsage_NotUsedButRefunded()
    {
        var trial = Lot(CreditSource.Trial, 3, From.AddDays(-2));
        Usage(trial, 2, From.AddDays(-1), refundedAt: To.AddHours(23));
        Usage(trial, 1, From, refundedAt: To.AddDays(1));
        var query = Query();
        query.Compare = true;

        var result = await _sut.GetCreditsAsync(query);

        Assert.Equal(0m, result.Summary["used"].Value);
        Assert.Equal(2m, result.Summary["refunded"].Value);
        Assert.Equal(0m, result.Summary["usageRate"].Value);
        Assert.Null(result.Summary["usageRate"].ChangePercent);
    }

    [Fact]
    public async Task SourceFilter_AppliesToUsageViaLot()
    {
        var trial = Lot(CreditSource.Trial, 3, From);
        var addOn = Lot(CreditSource.AddOn, 2, From);
        Usage(trial, 1, From);
        Usage(trial, 1, From, refundedAt: To);
        Usage(addOn, 2, From);
        var query = Query();
        query.Sources = [CreditSource.AddOn];

        var result = await _sut.GetCreditsAsync(query);

        Assert.Equal(2m, result.Summary["granted"].Value);
        Assert.Equal(2m, result.Summary["used"].Value);
        Assert.Equal(0m, result.Summary["refunded"].Value);
        Assert.Equal("AddOn", Assert.Single(result.GrantedBySource).Key);
        Assert.Equal("AddOn", Assert.Single(result.UsedBySource).Label);
    }

    [Fact]
    public async Task PublicSubmissionUsage_Ignored()
    {
        var ai = Lot(CreditSource.Trial, 3, From);
        var submit = Lot(CreditSource.CreatorMonthly, 4, From, CreditType.Submit);
        Usage(ai, 1, From, reason: CreditUsageReason.PublicSubmission);
        Usage(ai, 1, From, refundedAt: To, reason: CreditUsageReason.PublicSubmission);
        Usage(submit, 1, From);
        Usage(submit, 1, From, refundedAt: To);

        var result = await _sut.GetCreditsAsync(Query());

        Assert.Equal(3m, result.Summary["granted"].Value);
        Assert.Equal(0m, result.Summary["used"].Value);
        Assert.Equal(0m, result.Summary["refunded"].Value);
    }

    [Fact]
    public async Task UsageRate_OneDecimal()
    {
        var trial = Lot(CreditSource.Trial, 3, From);
        Usage(trial, 1, From);

        var result = await _sut.GetCreditsAsync(Query());

        Assert.Equal(33.3m, result.Summary["usageRate"].Value);
    }

    private static CreditsStatsQuery Query() => new() { From = From, To = To };

    private CreditLot Lot(CreditSource source, int total, DateTime createdAt, CreditType type = CreditType.AI) =>
        _store.Seed(new CreditLot { Source = source, Total = total, CreatedAt = createdAt, CreditType = type });

    private void Usage(CreditLot lot, int amount, DateTime createdAt, DateTime? refundedAt = null,
        CreditUsageReason reason = CreditUsageReason.StoryRequest) =>
        _store.Seed(new CreditUsage
        {
            LotId = lot.Id,
            Amount = amount,
            CreatedAt = createdAt,
            RefundedAt = refundedAt,
            Reason = reason
        });
}
