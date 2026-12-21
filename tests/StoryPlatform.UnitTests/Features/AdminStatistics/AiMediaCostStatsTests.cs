using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

/// <summary>Tab "Chi phí AI": phần chi phí ảnh, giọng đọc và chi phí trọn vẹn của một truyện.</summary>
public class AiMediaCostStatsTests
{
    private static readonly DateTime Day = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime At = Day.AddHours(10);
    private readonly InMemoryUnitOfWork _store = new();
    private int _nextId = 1;

    [Fact]
    public async Task Empty_AllStoryCostKeysAreZero()
    {
        var result = await GetStats();

        Assert.Equal(["costedStories", "fullCostPerStoryVnd", "imageCostPerStoryVnd", "maxCostPerStoryVnd", "otherMediaCostPerStoryVnd",
            "speechCostPerStoryVnd", "textCostPerStoryVnd", "uncostedMediaCalls"], result.StoryCost.Keys.Order(StringComparer.Ordinal));
        Assert.All(result.StoryCost.Values, metric => Assert.Equal(0m, metric.Value));
    }

    [Fact]
    public async Task FullCost_IsAveragedAndSplitByKind()
    {
        CompletedStory(1);
        Text(1, 100m); Media(1, "image", 3000m); Media(1, "imageReview", 200m); Media(1, "speech", 900m);
        Media(1, "wordTiming", 100m); Media(1, "mediaPlanning", 40m); Media(1, "storytelling", 60m);
        CompletedStory(2);
        Text(2, 300m); Media(2, "image", 1000m); Media(2, "speech", 500m);

        var cost = (await GetStats()).StoryCost;

        Assert.Equal(2m, cost["costedStories"].Value);
        Assert.Equal((200m, 2100m, 750m, 50m), (cost["textCostPerStoryVnd"].Value, cost["imageCostPerStoryVnd"].Value,
            cost["speechCostPerStoryVnd"].Value, cost["otherMediaCostPerStoryVnd"].Value));
        Assert.Equal((3100m, 4400m), (cost["fullCostPerStoryVnd"].Value, cost["maxCostPerStoryVnd"].Value));
    }

    [Fact]
    public async Task StoriesWithIncompleteFigures_AreLeftOut_SoTheAverageIsNotTooLow()
    {
        CompletedStory(1); Text(1, 100m); Media(1, "image", 1000m); Media(1, "speech", 500m);
        CompletedStory(2); Text(2, 1m);                                                             // tạo trước khi có tính năng
        CompletedStory(3); Text(3, 1m); Media(3, "speech", 1m);                                     // chưa có ảnh
        CompletedStory(4); Text(4, 1m); Media(4, "image", 1m);                                      // chưa có giọng đọc
        CompletedStory(5); Text(5, 1m); Media(5, "image", 1m); Media(5, "speech", null);            // media chưa có giá
        CompletedStory(6); Text(6, null); Media(6, "image", 1m); Media(6, "speech", 1m);            // văn bản chưa có giá

        var result = await GetStats();

        Assert.Equal((1m, 1600m), (result.StoryCost["costedStories"].Value, result.StoryCost["fullCostPerStoryVnd"].Value));
        Assert.Equal(1m, result.StoryCost["uncostedMediaCalls"].Value);
        Assert.Equal(6m, result.Summary["completedStories"].Value);
    }

    [Fact]
    public async Task FullCost_CountsMediaMadeOutsideThePeriod()
    {
        CompletedStory(1); Text(1, 100m); Media(1, "image", 1000m); Media(1, "speech", 500m, At.AddDays(3));

        var result = await GetStats();

        Assert.Equal(1600m, result.StoryCost["fullCostPerStoryVnd"].Value);
        Assert.Equal(1100m, result.Summary["totalCostVnd"].Value);
    }

    [Fact]
    public async Task Totals_IncludeMedia_ButTokenFiguresDoNotChange()
    {
        CompletedStory(1); Text(1, 100m);
        var before = await GetStats();
        Media(1, "image", 1000m); Media(1, "speech", 500m); Media(null, "speech", 50m);
        _store.Seed(new PaymentTransaction { Id = 1, Status = PaymentStatus.Paid, Amount = 16500, PaidAt = At });

        var result = await GetStats();

        Assert.Equal(1650m, result.Summary["totalCostVnd"].Value);
        Assert.Equal(0.1m, result.Summary["costToRevenueRate"].Value);
        Assert.Equal(1650m, Assert.Single(result.Series).Values["costVnd"]);
        Assert.Equal([("outline", "Dàn ý", 100m), ("image", "Tạo ảnh", 1000m), ("speech", "Giọng đọc", 550m)],
            result.ByOperationCost.Select(row => (row.Key, row.Label, row.Value)));
        Assert.Equal(1600m, result.ByScope.Single(row => row.Key == "Parent").Value);
        foreach (var key in new[] { "totalTokens", "medianTokensPerStory", "p90TokensPerStory", "uncostedTokenShare", "failedTokenShare",
                     "budgetExhausted", "costPerCompletedStoryVnd" })
            Assert.Equal(before.Summary[key].Value, result.Summary[key].Value);
        Assert.Equal(before.ByOperationTokens.Select(row => row.Value), result.ByOperationTokens.Select(row => row.Value));
        Assert.Equal(before.BudgetUsage.Select(row => row.Value), result.BudgetUsage.Select(row => row.Value));
    }

    [Fact]
    public async Task ScopeFilter_AppliesToMedia_EvenWhenTheStoryHasNoTextCallInThePeriod()
    {
        _store.Seed(new Story { Id = 1, Scope = StoryScope.Parent });
        _store.Seed(new Story { Id = 2, Scope = StoryScope.Creator });
        Media(1, "image", 1000m); Media(2, "image", 300m); Media(null, "speech", 50m);

        Assert.Equal(300m, (await GetStats(scopes: [StoryScope.Creator])).Summary["totalCostVnd"].Value);
        Assert.Equal(1350m, (await GetStats()).Summary["totalCostVnd"].Value);
    }

    [Fact]
    public async Task PreviousPeriod_IsCompared()
    {
        CompletedStory(1); Text(1, 100m); Media(1, "image", 1000m); Media(1, "speech", 500m);
        CompletedStory(2, At.AddDays(-1)); Text(2, 100m, At.AddDays(-1)); Media(2, "image", 500m, At.AddDays(-1)); Media(2, "speech", 200m, At.AddDays(-1));

        var result = await GetStats(compare: true);

        Assert.Equal((1600m, (decimal?)800m), (result.StoryCost["fullCostPerStoryVnd"].Value, result.StoryCost["fullCostPerStoryVnd"].Previous));
        Assert.Equal((1600m, (decimal?)800m), (result.Summary["totalCostVnd"].Value, result.Summary["totalCostVnd"].Previous));
    }

    [Fact]
    public async Task CurrentBudget_ReturnsMediaPrices()
    {
        _store.Seed(new PlanSettings
        {
            Id = PlanSettings.SingletonId, AiImageOutputPricePerMillionTokensVnd = 1_560_000m,
            AiSpeechOutputPricePerMillionTokensVnd = 234_000m, AiSpeechToTextPricePerMinuteVnd = 416m
        });
        var budget = (await GetStats()).CurrentBudget;
        Assert.Equal((1_560_000m, 234_000m, 416m),
            (budget.ImageOutputPricePerMillionVnd, budget.SpeechOutputPricePerMillionVnd, budget.SpeechToTextPricePerMinuteVnd));
    }

    private Task<AiCostStatsTabDto> GetStats(bool compare = false, List<StoryScope>? scopes = null) =>
        new AdminStatisticsService(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)), new PlanSettingsProvider(_store))
            .GetAiCostAsync(new AiCostStatsQuery { From = Day, To = Day, Compare = compare, Scopes = scopes ?? [] });

    private void CompletedStory(int id, DateTime? at = null)
    {
        _store.Seed(new Story { Id = id, Scope = StoryScope.Parent, Source = StorySource.Ai, CreatedAt = Day.AddDays(-5) });
        _store.Seed(new CreditUsage
        {
            Id = _nextId++, StoryId = id, Reason = CreditUsageReason.StoryRequest, Amount = 1, TokenBudget = 250000,
            Settlement = CreditSettlement.Completed, ConsumedAt = at ?? At
        });
    }

    private void Text(int storyId, decimal? cost, DateTime? at = null) => _store.Seed(new StoryAiTokenUsage
    {
        Id = _nextId++, StoryId = storyId, Endpoint = "api/ai/outline", HttpStatus = 200, InputTokens = 1000, CostVnd = cost, CreatedAt = at ?? At
    });

    private void Media(int? storyId, string operation, decimal? cost, DateTime? at = null) => _store.Seed(new AiMediaUsage
    {
        Id = _nextId++, StoryId = storyId, Operation = operation, Model = "m", HttpStatus = 200, InputTokens = 700, MediaOutputTokens = 1120,
        CostVnd = cost, CreatedAt = at ?? At
    });
}
