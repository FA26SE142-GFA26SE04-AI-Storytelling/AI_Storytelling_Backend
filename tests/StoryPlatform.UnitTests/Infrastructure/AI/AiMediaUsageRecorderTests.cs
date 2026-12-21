using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class AiMediaUsageRecorderTests
{
    private readonly InMemoryUnitOfWork _store = new();

    private sealed class FixedSettings(PlanSettings settings) : IPlanSettingsProvider
    {
        public Task<PlanSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);
    }

    private static PlanSettings AllPrices() => new()
    {
        AiInputPricePerMillionTokensVnd = 20_000m, AiOutputPricePerMillionTokensVnd = 100_000m,
        AiImageOutputPricePerMillionTokensVnd = 1_500_000m, AiSpeechOutputPricePerMillionTokensVnd = 225_000m,
        AiSpeechToTextPricePerMinuteVnd = 400m
    };

    private AiMediaUsageRecorder Recorder(PlanSettings settings)
    {
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork>(_ => _store);
        services.AddSingleton<IPlanSettingsProvider>(new FixedSettings(settings));
        return new AiMediaUsageRecorder(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AiMediaUsageRecorder>.Instance);
    }

    private static AiMediaUsageEntry Entry(string operation, int input = 0, int text = 0, int media = 0, int seconds = 0) =>
        new(5, 50, operation, "m", 200, input, text, media, seconds);

    [Theory]
    [InlineData("image", 1000, 100, 1120, 0, 1710)]      // 20 + 10 + 1680
    [InlineData("speech", 1000, 0, 4000, 0, 920)]        // 20 + 900
    [InlineData("wordTiming", 0, 0, 0, 90, 600)]
    [InlineData("imageReview", 1000, 100, 0, 0, 30)]
    public async Task CostUsesPriceOfEachPart(string operation, int input, int text, int media, int seconds, int cost)
    {
        await Recorder(AllPrices()).RecordAsync(Entry(operation, input, text, media, seconds));

        var row = Assert.Single(_store.Items<AiMediaUsage>());
        Assert.Equal((5, (int?)50, operation, (decimal?)cost), (row.StoryId, row.GenerationJobId, row.Operation, row.CostVnd));
        Assert.Equal((input, text, media, seconds), (row.InputTokens, row.TextOutputTokens, row.MediaOutputTokens, row.BilledSeconds));
    }

    [Fact]
    public async Task MissingNeededPrice_LeavesCostNull_InsteadOfPartialAmount()
    {
        var noImage = AllPrices(); noImage.AiImageOutputPricePerMillionTokensVnd = 0;
        var noSpeech = AllPrices(); noSpeech.AiSpeechOutputPricePerMillionTokensVnd = 0;
        var noStt = AllPrices(); noStt.AiSpeechToTextPricePerMinuteVnd = 0;
        var noText = AllPrices(); noText.AiInputPricePerMillionTokensVnd = 0; noText.AiOutputPricePerMillionTokensVnd = 0;

        await Recorder(noImage).RecordAsync(Entry("image", 10, 0, 1120));
        await Recorder(noSpeech).RecordAsync(Entry("speech", 10, 0, 100));
        await Recorder(noStt).RecordAsync(Entry("wordTiming", seconds: 10));
        await Recorder(noText).RecordAsync(Entry("image", 10, 0, 1120));

        Assert.Equal(4, _store.Items<AiMediaUsage>().Count());
        Assert.All(_store.Items<AiMediaUsage>(), row => Assert.Null(row.CostVnd));
    }

    [Fact]
    public async Task UnneededMissingPrice_DoesNotBlockCost()
    {
        var onlyStt = new PlanSettings { AiSpeechToTextPricePerMinuteVnd = 400m };
        await Recorder(onlyStt).RecordAsync(Entry("wordTiming", seconds: 60));
        Assert.Equal(400m, _store.Items<AiMediaUsage>().Single().CostVnd);
    }

    [Fact]
    public async Task HeldParentCredit_BudgetIsUntouched()
    {
        // Truyện phụ huynh vẫn giữ lượt trong lúc làm media: chi phí media không được trừ vào ngân sách của lượt.
        _store.Seed(new CreditUsage { Id = 2, StoryId = 5, Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000 });
        _store.Seed(new StoryAiTokenUsage { Id = 1, StoryId = 5, CreditUsageId = 2, InputTokens = 900, OutputTokens = 100 });

        using (AiUsageContext.Begin(5, 50, excludedFromBudget: true))
            await Recorder(AllPrices()).RecordAsync(Entry("image", 5000, 500, 200000));

        Assert.Equal(1000, await TokenQuotaService.GetUsedTokensAsync(_store, 2, default));
        Assert.Single(_store.Items<StoryAiTokenUsage>());
    }

    [Fact]
    public async Task StoreFailure_DoesNotThrow()
    {
        var recorder = new AiMediaUsageRecorder(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AiMediaUsageRecorder>.Instance);
        await recorder.RecordAsync(Entry("image", 1));
    }
}
