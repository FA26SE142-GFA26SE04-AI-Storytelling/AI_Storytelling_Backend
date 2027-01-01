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

/// <summary>Tab "Chi phí AI": token, chi phí và số liệu để chỉnh ngân sách token mỗi lượt.</summary>
public class AiCostStatsTabTests
{
    private static readonly DateTime Day = new(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime At = Day.AddHours(10);
    private readonly InMemoryUnitOfWork _store = new();
    private int _nextId = 1;

    private static readonly string[] SummaryKeys =
    [
        "abandonedCharged", "abandonedRefunded", "budgetExhausted", "completedStories", "costPerCompletedStoryVnd",
        "costToRevenueRate", "failedTokenShare", "medianTokensPerStory", "p90TokensPerStory", "toppedUp",
        "totalCostVnd", "totalTokens", "uncostedTokenShare"
    ];

    [Fact]
    public async Task EmptyPeriod_AllZero_NoException()
    {
        var result = await GetStats();

        Assert.Equal(SummaryKeys, result.Summary.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.All(result.Summary.Values, metric => Assert.Equal(0m, metric.Value));
        Assert.Equal(["lt10", "10to30", "30to50", "50to100", "exhausted"], result.BudgetUsage.Select(row => row.Key));
        Assert.All(result.BudgetUsage, row => Assert.Equal(0m, row.Value));
        Assert.Empty(result.ByOperationTokens);
        Assert.Empty(result.ByOperationCost);
        var point = Assert.Single(result.Series);
        Assert.Equal(["costVnd", "failedTokens", "tokens"], point.Values.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Totals_FailedShare_Cost_Uncosted()
    {
        AddStory(1);
        Row(1, 1000, 0, cost: 10m);
        Row(1, 500, 500, status: 502, cost: 20m);
        Row(1, 1000, 0, cost: null);

        var result = await GetStats();

        Assert.Equal(3000m, result.Summary["totalTokens"].Value);
        Assert.Equal(0.3333m, result.Summary["failedTokenShare"].Value);
        Assert.Equal(30m, result.Summary["totalCostVnd"].Value);
        Assert.Equal(0.3333m, result.Summary["uncostedTokenShare"].Value);
        var point = Assert.Single(result.Series);
        Assert.Equal((3000m, 1000m, 30m), (point.Values["tokens"], point.Values["failedTokens"], point.Values["costVnd"]));
        Assert.Equal([("success", 2000m), ("failed", 1000m)], result.ByOutcome.Select(row => (row.Key, row.Value)));
    }

    [Fact]
    public async Task CostKeepsRecordedPrice()
    {
        // Hai lần gọi ghi theo hai đơn giá khác nhau; cấu hình hiện tại có giá khác hẳn.
        _store.Seed(new PlanSettings
        {
            Id = PlanSettings.SingletonId, AiInputPricePerMillionTokensVnd = 999999m, AiOutputPricePerMillionTokensVnd = 999999m
        });
        AddStory(1);
        Row(1, 1000, 0, cost: 7.5m);
        Row(1, 1000, 0, cost: 15m);

        var result = await GetStats(withSettings: true);

        Assert.Equal(23m, result.Summary["totalCostVnd"].Value);
    }

    [Fact]
    public async Task CostToRevenueRate()
    {
        AddStory(1);
        Row(1, 1000, 0, cost: 2500m);

        Assert.Equal(0m, (await GetStats()).Summary["costToRevenueRate"].Value);

        _store.Seed(new PaymentTransaction { Id = 1, Status = PaymentStatus.Paid, Amount = 100000, PaidAt = At });
        Assert.Equal(0.025m, (await GetStats()).Summary["costToRevenueRate"].Value);
    }

    [Fact]
    public async Task RevenueVnd_IsPaidRevenueOfPeriod()
    {
        Assert.Equal(0m, (await GetStats()).RevenueVnd);

        _store.Seed(new PaymentTransaction { Id = 1, Status = PaymentStatus.Paid, Amount = 100000, PaidAt = At });
        _store.Seed(new PaymentTransaction { Id = 2, Status = PaymentStatus.Paid, Amount = 5000, PaidAt = At.AddDays(-1) });
        Assert.Equal(100000m, (await GetStats(compare: true)).RevenueVnd);
    }

    [Fact]
    public async Task CompletedStories_MedianP90()
    {
        for (var story = 1; story <= 10; story++)
        {
            AddStory(story);
            var usage = Usage(story, 250000, CreditSettlement.Completed);
            Row(story, story * 1000, 0, cost: 1m, creditUsageId: usage.Id);
        }

        var result = await GetStats();

        Assert.Equal(10m, result.Summary["completedStories"].Value);
        Assert.Equal(5000m, result.Summary["medianTokensPerStory"].Value);
        Assert.Equal(9000m, result.Summary["p90TokensPerStory"].Value);
        Assert.Equal(1m, result.Summary["costPerCompletedStoryVnd"].Value);
    }

    [Fact]
    public async Task TokensPerStory_IncludesRowsRecordedAfterSettlement()
    {
        // Học liệu sinh sau khi chốt lượt: vẫn là token của truyện, nhưng không thuộc ngân sách lượt.
        AddStory(1);
        var usage = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 4000, 0, creditUsageId: usage.Id);
        Row(1, 6000, 0, endpoint: "api/ai/story-content/quiz");

        var result = await GetStats();

        Assert.Equal((10000m, 10000m), (result.Summary["medianTokensPerStory"].Value, result.Summary["p90TokensPerStory"].Value));
        Assert.Equal(1m, result.BudgetUsage.Single(row => row.Key == "lt10").Value);
    }

    [Fact]
    public async Task CostPerStory_IncludesRowsRecordedAfterSettlement()
    {
        AddStory(1);
        var usage = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 4000, 0, cost: 4m, creditUsageId: usage.Id);
        Row(1, 6000, 0, cost: 6m, endpoint: "api/ai/story-content/quiz");

        var result = await GetStats();

        Assert.Equal(10m, result.Summary["costPerCompletedStoryVnd"].Value);
    }

    [Fact]
    public async Task CostPerStory_SkipsStoryWhoseLateRowIsUncosted()
    {
        AddStory(1);
        var usage = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 4000, 0, cost: 4m, creditUsageId: usage.Id);
        Row(1, 6000, 0, cost: null, endpoint: "api/ai/story-content/quiz");

        var result = await GetStats();

        Assert.Equal(0m, result.Summary["costPerCompletedStoryVnd"].Value);
        Assert.Equal(10000m, result.Summary["medianTokensPerStory"].Value);
    }

    [Fact]
    public async Task TokensPerStory_IgnoresOtherStoriesAndStorylessRows()
    {
        AddStory(1);
        AddStory(2);
        var usage = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 4000, 0, creditUsageId: usage.Id);
        Row(2, 9000, 0);
        Row(null, 7000, 0, endpoint: "api/ai/creator-assistance");

        var result = await GetStats();

        Assert.Equal(1m, result.Summary["completedStories"].Value);
        Assert.Equal((4000m, 4000m), (result.Summary["medianTokensPerStory"].Value, result.Summary["p90TokensPerStory"].Value));
    }

    [Fact]
    public async Task SingleStory_MedianEqualsP90()
    {
        AddStory(1);
        var usage = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 4200, 300, creditUsageId: usage.Id);

        var result = await GetStats();

        Assert.Equal((4500m, 4500m), (result.Summary["medianTokensPerStory"].Value, result.Summary["p90TokensPerStory"].Value));
    }

    [Fact]
    public async Task CostPerStory_ExcludesStoriesWithUncostedRows()
    {
        AddStory(1);
        AddStory(2);
        var a = Usage(1, 250000, CreditSettlement.Completed);
        var b = Usage(2, 250000, CreditSettlement.Completed);
        Row(1, 1000, 0, cost: 100m, creditUsageId: a.Id);
        Row(2, 3000, 0, cost: 40m, creditUsageId: b.Id);
        Row(2, 3000, 0, cost: null, creditUsageId: b.Id);

        var result = await GetStats();

        Assert.Equal(2m, result.Summary["completedStories"].Value);
        Assert.Equal(100m, result.Summary["costPerCompletedStoryVnd"].Value);
        // Truyện B vẫn tính token: trung vị nearest-rank của [1000, 6000] là 1000, p90 là 6000.
        Assert.Equal((1000m, 6000m), (result.Summary["medianTokensPerStory"].Value, result.Summary["p90TokensPerStory"].Value));
    }

    [Fact]
    public async Task ToppedUpStory_CountedOnce_TokensSummed()
    {
        AddStory(1);
        var old = Usage(1, 10000, CreditSettlement.ToppedUp);
        var fresh = Usage(1, 10000, CreditSettlement.Completed);
        // Token của lượt cũ ghi từ hôm trước: vẫn thuộc truyện hoàn thành trong kỳ.
        Row(1, 10000, 0, creditUsageId: old.Id, at: Day.AddDays(-1));
        Row(1, 3000, 0, creditUsageId: fresh.Id);

        var result = await GetStats();

        Assert.Equal(1m, result.Summary["completedStories"].Value);
        Assert.Equal(1m, result.Summary["toppedUp"].Value);
        Assert.Equal(13000m, result.Summary["medianTokensPerStory"].Value);
        Assert.Equal(1m, result.Summary["budgetExhausted"].Value);
    }

    [Fact]
    public async Task BudgetUsage_Boundaries()
    {
        AddStory(1);
        foreach (var used in new[] { 9999, 10000, 29999, 30000, 49999, 50000, 99999, 100000 })
        {
            var usage = Usage(1, 100000, CreditSettlement.Refunded);
            Row(1, used, 0, creditUsageId: usage.Id, at: Day.AddDays(-2));
        }

        var result = await GetStats();

        Assert.Equal([("lt10", 1m), ("10to30", 2m), ("30to50", 2m), ("50to100", 2m), ("exhausted", 1m)],
            result.BudgetUsage.Select(row => (row.Key, row.Value)));
        Assert.Equal(1m, result.Summary["budgetExhausted"].Value);
    }

    [Fact]
    public async Task BudgetUsage_IgnoresExcludedTokens_ButTotalsKeepThem()
    {
        AddStory(1);
        var usage = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 260000, 0, status: 502, cost: 26m, creditUsageId: usage.Id);
        _store.Items<StoryAiTokenUsage>().Single().ExcludedFromBudget = true;
        Row(1, 10000, 0, cost: 1m, creditUsageId: usage.Id);

        var result = await GetStats();

        Assert.Equal(1m, result.BudgetUsage.Single(row => row.Key == "lt10").Value);
        Assert.Equal(0m, result.Summary["budgetExhausted"].Value);
        Assert.Equal((270000m, 270000m, 27m), (result.Summary["totalTokens"].Value,
            result.Summary["medianTokensPerStory"].Value, result.Summary["totalCostVnd"].Value));
    }

    [Fact]
    public async Task FailuresBySource_CountsWritingJobsInWindow()
    {
        AddStory(1);
        AddStory(2, StoryScope.Creator);
        FailedJob(1, GenerationFailureSource.System);
        FailedJob(2, GenerationFailureSource.System, GenerationJobOperation.GenerateContent);
        FailedJob(1, GenerationFailureSource.User, GenerationJobOperation.RegenerateOutline);
        FailedJob(1, null);
        FailedJob(1, GenerationFailureSource.System, at: Day.AddDays(-1));
        FailedJob(1, GenerationFailureSource.System, at: Day.AddDays(1));
        FailedJob(1, GenerationFailureSource.System, GenerationJobOperation.GenerateQuiz);
        FailedJob(1, GenerationFailureSource.System, status: GenerationJobStatus.Completed);

        Assert.Equal([("system", "Hệ thống", 2m), ("user", "Người dùng", 1m), ("unknown", "Chưa rõ", 1m)],
            (await GetStats()).FailuresBySource.Select(row => (row.Key, row.Label, row.Value)));
        Assert.Equal([1m, 0m, 0m],
            (await GetStats(scopes: [StoryScope.Creator])).FailuresBySource.Select(row => row.Value));
    }

    [Fact]
    public async Task Abandoned_Counts()
    {
        AddStory(1);
        Usage(1, 100000, CreditSettlement.AbandonedCharged);
        Usage(1, 100000, CreditSettlement.Refunded);
        // Lượt cũ không có ngân sách: không thuộc thống kê ngân sách.
        Usage(1, null, CreditSettlement.Refunded);

        var result = await GetStats();

        Assert.Equal((1m, 1m), (result.Summary["abandonedCharged"].Value, result.Summary["abandonedRefunded"].Value));
        Assert.Equal(2m, result.BudgetUsage.Sum(row => row.Value));
    }

    [Theory]
    [InlineData("api/ai/outline", "outline")]
    [InlineData("api/ai/story-content/content", "content")]
    [InlineData("api/ai/story-content/content/refine", "content")]
    [InlineData("api/ai/story-content/content/safety", "content")]
    [InlineData("api/ai/story", "content")]
    [InlineData("api/ai/refine", "content")]
    [InlineData("api/ai/evaluate", "content")]
    [InlineData("api/ai/story-content/vocabulary", "vocabulary")]
    [InlineData("api/ai/story-content/quiz", "quiz")]
    [InlineData("api/ai/story-content/listening", "listening")]
    [InlineData("api/ai/story-content/listening/snapshot", "listening")]
    [InlineData("api/ai/moderation/gray-zone/evaluate", "grayZone")]
    [InlineData("api/ai/outline-expansion", "assistance")]
    [InlineData("api/ai/creator-assistance", "assistance")]
    [InlineData("api/ai/story-content/suggest-elements", "assistance")]
    [InlineData("api/ai/unknown", "other")]
    public void AiOperationOf_Map(string endpoint, string expected) =>
        Assert.Equal(expected, AdminStatisticsService.AiOperationOf(endpoint));

    [Fact]
    public async Task ByOperation_OnlyNonZeroGroups()
    {
        AddStory(1);
        Row(1, 1000, 0, cost: 10m, endpoint: "api/ai/outline");
        Row(1, 3000, 0, cost: 30m, endpoint: "api/ai/story-content/quiz");

        var result = await GetStats();

        Assert.Equal([("outline", 1000m, 0.25m), ("quiz", 3000m, 0.75m)],
            result.ByOperationTokens.Select(row => (row.Key, row.Value, row.Share!.Value)));
        Assert.Equal([("outline", 10m), ("quiz", 30m)], result.ByOperationCost.Select(row => (row.Key, row.Value)));
    }

    [Fact]
    public async Task ScopesFilter_Creator_OnlyCreatorRows()
    {
        AddStory(1, StoryScope.Parent);
        AddStory(2, StoryScope.Creator);
        Row(1, 1000, 0, cost: 10m);
        Row(2, 3000, 0, cost: 30m);
        Usage(1, 100000, CreditSettlement.AbandonedCharged);
        Usage(2, 100000, CreditSettlement.Refunded);

        var all = await GetStats();
        var creator = await GetStats(scopes: [StoryScope.Creator]);

        Assert.Equal([("Parent", 10m), ("Creator", 30m)], all.ByScope.Select(row => (row.Key, row.Value)));
        Assert.Equal(3000m, creator.Summary["totalTokens"].Value);
        Assert.Equal((0m, 1m), (creator.Summary["abandonedCharged"].Value, creator.Summary["abandonedRefunded"].Value));
    }

    [Fact]
    public async Task Compare_ReturnsPreviousValues()
    {
        AddStory(1);
        Row(1, 1000, 0);
        Row(1, 4000, 0, at: Day.AddDays(-1));

        var result = await GetStats(compare: true);

        Assert.Equal((1000m, (decimal?)4000m), (result.Summary["totalTokens"].Value, result.Summary["totalTokens"].Previous));
        Assert.Equal(4000m, Assert.Single(result.PreviousSeries!).Values["tokens"]);
        Assert.NotNull(result.PreviousPeriod);
    }

    [Fact]
    public async Task CurrentBudget_FromSettings()
    {
        _store.Seed(new PlanSettings
        {
            Id = PlanSettings.SingletonId, AiTokenBudgetPerCredit = 300000,
            AiInputPricePerMillionTokensVnd = 7500m, AiOutputPricePerMillionTokensVnd = 62500m
        });

        var budget = (await GetStats(withSettings: true)).CurrentBudget;

        Assert.Equal((300000, 7500m, 62500m),
            (budget.TokenBudgetPerCredit, budget.InputPricePerMillionVnd, budget.OutputPricePerMillionVnd));
    }

    [Fact]
    public async Task PurgedStoryUsages_CountOnlyAsSettlements_AndDoNotBreakStats()
    {
        // Xóa hẳn truyện giữ lịch sử lượt nhưng đặt StoryId = null; các dòng token của truyện bị xóa theo.
        AddStory(1);
        var kept = Usage(1, 250000, CreditSettlement.Completed);
        Row(1, 4000, 0, creditUsageId: kept.Id);
        Usage(2, 250000, CreditSettlement.Completed).StoryId = null;
        Usage(3, 250000, CreditSettlement.AbandonedCharged).StoryId = null;
        Usage(4, 250000, CreditSettlement.Refunded).StoryId = null;

        var result = await GetStats();

        Assert.Equal(1m, result.Summary["completedStories"].Value);
        Assert.Equal((4000m, 4000m), (result.Summary["medianTokensPerStory"].Value, result.Summary["p90TokensPerStory"].Value));
        Assert.Equal(1m, result.Summary["abandonedCharged"].Value);
        Assert.Equal(1m, result.Summary["abandonedRefunded"].Value);
        Assert.Equal(0m, result.Summary["budgetExhausted"].Value);
        Assert.Equal(1m, result.BudgetUsage.Sum(row => row.Value));
    }

    [Fact]
    public async Task PurgedStoryUsages_AreLeftOutWhenFilteringByScope()
    {
        AddStory(1);
        Usage(1, 250000, CreditSettlement.AbandonedCharged);
        Usage(2, 250000, CreditSettlement.AbandonedCharged).StoryId = null;

        var result = await GetStats(scopes: [StoryScope.Parent]);

        Assert.Equal(1m, result.Summary["abandonedCharged"].Value);
    }

    [Fact]
    public async Task StorylessRows_CountInTotalsAndByOperation_NotInScopeCost()
    {
        AddStory(1);
        Row(1, 1000, 0, cost: 10m);
        Row(null, 300, 200, cost: 5m, endpoint: "api/ai/creator-assistance");

        var result = await GetStats();

        Assert.Equal(1500m, result.Summary["totalTokens"].Value);
        Assert.Equal(15m, result.Summary["totalCostVnd"].Value);
        Assert.Contains(result.ByOperationTokens, row => row.Key == "assistance" && row.Label == "Hỗ trợ viết" && row.Value == 500m);
        Assert.Equal([("Parent", 10m), ("Creator", 0m)], result.ByScope.Select(row => (row.Key, row.Value)));
        Assert.Equal(15m, Assert.Single(result.Series).Values["costVnd"]);
    }

    [Fact]
    public async Task StorylessRows_AreLeftOutWhenFilteringByScope()
    {
        AddStory(1);
        Row(1, 1000, 0);
        Row(null, 300, 200, endpoint: "api/ai/creator-assistance");

        var result = await GetStats(scopes: [StoryScope.Parent]);

        Assert.Equal(1000m, result.Summary["totalTokens"].Value);
        Assert.DoesNotContain(result.ByOperationTokens, row => row.Key == "assistance");
    }

    private Task<AiCostStatsTabDto> GetStats(bool compare = false, List<StoryScope>? scopes = null, bool withSettings = false) =>
        new AdminStatisticsService(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)),
                withSettings ? new PlanSettingsProvider(_store) : null)
            .GetAiCostAsync(new AiCostStatsQuery { From = Day, To = Day, Compare = compare, Scopes = scopes ?? [] });

    private void AddStory(int id, StoryScope scope = StoryScope.Parent) =>
        _store.Seed(new Story { Id = id, CreatedAt = Day.AddDays(-5), Source = StorySource.Ai, Scope = scope });

    private void FailedJob(int storyId, GenerationFailureSource? source,
        GenerationJobOperation operation = GenerationJobOperation.GenerateOutline, DateTime? at = null,
        GenerationJobStatus status = GenerationJobStatus.Failed) =>
        _store.Seed(new StoryGenerationJob
        {
            Id = _nextId++, StoryId = storyId, Operation = operation, Status = status, FailureSource = source, CompletedAt = at ?? At
        });

    private void Row(int? storyId, int input, int output, int status = 200, decimal? cost = null, int? creditUsageId = null,
        string endpoint = "api/ai/outline", DateTime? at = null) =>
        _store.Seed(new StoryAiTokenUsage
        {
            Id = _nextId++, StoryId = storyId, CreditUsageId = creditUsageId, Endpoint = endpoint, HttpStatus = status,
            InputTokens = input, OutputTokens = output, CostVnd = cost, CreatedAt = at ?? At
        });

    /// <summary>Lượt tạo truyện AI đã chốt trong kỳ: trả lượt thì có RefundedAt, còn lại có ConsumedAt.</summary>
    private CreditUsage Usage(int storyId, int? budget, CreditSettlement settlement) =>
        _store.Seed(new CreditUsage
        {
            Id = _nextId++, StoryId = storyId, Reason = CreditUsageReason.StoryRequest, Amount = 1, TokenBudget = budget,
            Settlement = settlement, CreatedAt = Day.AddDays(-3),
            ConsumedAt = settlement == CreditSettlement.Refunded ? null : At,
            RefundedAt = settlement == CreditSettlement.Refunded ? At : null
        });
}
