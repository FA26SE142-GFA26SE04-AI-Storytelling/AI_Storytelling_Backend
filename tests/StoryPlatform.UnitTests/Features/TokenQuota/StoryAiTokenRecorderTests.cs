using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Features.TokenQuota;

public sealed class StoryAiTokenRecorderTests
{
    private readonly InMemoryUnitOfWork _recorderStore = new();

    private StoryAiTokenRecorder Recorder(PlanSettings? settings = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork>(_ => _recorderStore);
        if (settings is not null) services.AddSingleton<IPlanSettingsProvider>(new FixedPlanSettings(settings));
        return new StoryAiTokenRecorder(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<StoryAiTokenRecorder>.Instance);
    }

    [Fact]
    public async Task AttachesLatestHeldCreditUsage()
    {
        _recorderStore.Seed(new CreditUsage { Id = 1, StoryId = 5, Reason = CreditUsageReason.StoryRequest, RefundedAt = DateTime.UtcNow });
        _recorderStore.Seed(new CreditUsage { Id = 2, StoryId = 5, Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000 });
        _recorderStore.Seed(new CreditUsage { Id = 3, StoryId = 5, Reason = CreditUsageReason.StoryRequest, ConsumedAt = DateTime.UtcNow });
        _recorderStore.Seed(new CreditUsage { Id = 4, StoryId = 6, Reason = CreditUsageReason.StoryRequest });
        _recorderStore.Seed(new CreditUsage { Id = 5, StoryId = 5, Reason = CreditUsageReason.PublicSubmission });

        await Recorder().RecordAsync(5, 50, "api/ai/outline", 200, 1200, 300);

        var row = Assert.Single(_recorderStore.Items<StoryAiTokenUsage>());
        Assert.Equal((5, (int?)50, (int?)2, "api/ai/outline", 200, 1200, 300),
            (row.StoryId, row.GenerationJobId, row.CreditUsageId, row.Endpoint, row.HttpStatus, row.InputTokens, row.OutputTokens));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExcludedContext_StoresCostButFlagsRowAsOutsideBudget(bool excluded)
    {
        _recorderStore.Seed(new CreditUsage { Id = 2, StoryId = 5, Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000 });
        var recorder = Recorder(new PlanSettings { AiInputPricePerMillionTokensVnd = 7500m, AiOutputPricePerMillionTokensVnd = 62500m });

        using (AiUsageContext.Begin(5, 50, excluded))
            await recorder.RecordAsync(5, 50, "api/ai/moderation", 200, 2100, 850);

        var row = Assert.Single(_recorderStore.Items<StoryAiTokenUsage>());
        Assert.Equal((excluded, (int?)2, 68.8750m), (row.ExcludedFromBudget, row.CreditUsageId, row.CostVnd));
    }

    [Fact]
    public async Task WithoutHeldCredit_RecordsNullCreditUsage()
    {
        _recorderStore.Seed(new CreditUsage { Id = 1, StoryId = 5, Reason = CreditUsageReason.StoryRequest, ConsumedAt = DateTime.UtcNow });

        await Recorder().RecordAsync(5, null, "api/ai/story-content", 500, 10, 0);

        Assert.Null(Assert.Single(_recorderStore.Items<StoryAiTokenUsage>()).CreditUsageId);
    }

    [Fact]
    public async Task StorylessCall_IsRecordedWithoutCreditUsageAndWithCost()
    {
        var recorder = Recorder(new PlanSettings { AiInputPricePerMillionTokensVnd = 7500m, AiOutputPricePerMillionTokensVnd = 62500m });

        await recorder.RecordAsync(null, null, "api/ai/creator-assistance", 200, 2100, 850);

        var row = Assert.Single(_recorderStore.Items<StoryAiTokenUsage>());
        Assert.Equal(((int?)null, (int?)null, (int?)null, false, 68.8750m),
            (row.StoryId, row.GenerationJobId, row.CreditUsageId, row.ExcludedFromBudget, row.CostVnd));
    }

    [Fact]
    public async Task StorylessCall_NeverAttachesToAnyHeldCredit()
    {
        _recorderStore.Seed(new CreditUsage { Id = 2, StoryId = 5, Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000 });
        // Lượt của truyện đã xóa hẳn cũng có StoryId = null: không được ghép nhầm vào đó.
        _recorderStore.Seed(new CreditUsage { Id = 3, StoryId = null, Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000 });

        await Recorder().RecordAsync(null, null, "api/ai/story-content/suggest-elements", 200, 10, 5);

        Assert.Null(Assert.Single(_recorderStore.Items<StoryAiTokenUsage>()).CreditUsageId);
    }

    [Fact]
    public async Task PersistsInOwnScope_EvenWhenCallerTransactionRollsBack()
    {
        // Unit of work của job (nơi gọi) khác với unit of work recorder lấy từ scope mới.
        var caller = new InMemoryUnitOfWork();
        await caller.BeginTransactionAsync();

        await Recorder().RecordAsync(5, 50, "api/ai/outline", 200, 10, 5);
        await caller.RollbackTransactionAsync();

        Assert.Empty(caller.Items<StoryAiTokenUsage>());
        Assert.Single(_recorderStore.Items<StoryAiTokenUsage>());
    }

    [Theory]
    [InlineData(2100, 850, "7500", "62500", "68.8750")]
    [InlineData(2400, 900, "7500", "62500", "74.2500")]
    [InlineData(1, 1, "0", "0", null)]
    [InlineData(1000, 1000, "0", "62500", "62.5000")]
    [InlineData(1, 0, "0.01", "0", "0.0000")]
    public void ComputeCostVnd_TableCases(int input, int output, string inputPrice, string outputPrice, string? expected)
    {
        var cost = StoryAiTokenRecorder.ComputeCostVnd(input, output, decimal.Parse(inputPrice, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(outputPrice, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(expected is null ? (decimal?)null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), cost);
    }

    [Fact]
    public async Task Record_WithPrices_StoresCost()
    {
        await Recorder(new PlanSettings { AiInputPricePerMillionTokensVnd = 7500m, AiOutputPricePerMillionTokensVnd = 62500m })
            .RecordAsync(5, 50, "api/ai/outline", 422, 2100, 850);

        Assert.Equal(68.8750m, Assert.Single(_recorderStore.Items<StoryAiTokenUsage>()).CostVnd);
    }

    [Fact]
    public async Task Record_WithoutPrices_StoresNullCost()
    {
        await Recorder(new PlanSettings()).RecordAsync(5, 50, "api/ai/outline", 200, 2100, 850);

        Assert.Null(Assert.Single(_recorderStore.Items<StoryAiTokenUsage>()).CostVnd);
    }

    private sealed class FixedPlanSettings(PlanSettings settings) : IPlanSettingsProvider
    {
        public Task<PlanSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);
    }

    [Fact]
    public async Task StorageFailure_IsSwallowed()
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork>(_ => throw new InvalidOperationException("db down"));
        var recorder = new StoryAiTokenRecorder(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<StoryAiTokenRecorder>.Instance);

        await recorder.RecordAsync(5, 50, "api/ai/outline", 200, 10, 5);
    }
}
