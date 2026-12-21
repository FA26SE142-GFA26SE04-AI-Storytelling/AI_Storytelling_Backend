using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG): ghi chi phí media, thống kê và xóa hẳn truyện trên PostgreSQL thật.
public sealed class AiMediaUsagePostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task Recorded_media_cost_reaches_the_statistics_and_survives_the_story()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        int storyId;
        await using (var db = new ApplicationDbContext(database.Options))
        {
            var settings = await db.Set<PlanSettings>().SingleAsync();
            settings.AiInputPricePerMillionTokensVnd = 20_000m;
            settings.AiOutputPricePerMillionTokensVnd = 100_000m;
            settings.AiImageOutputPricePerMillionTokensVnd = 1_500_000m;
            settings.AiSpeechOutputPricePerMillionTokensVnd = 225_000m;
            settings.AiSpeechToTextPricePerMinuteVnd = 400m;
            var story = new Story { Title = "Thỏ", Scope = StoryScope.Creator, Source = StorySource.Ai, AuthorUserId = database.ParentUserId, AgeBand = "6-8" };
            var lot = new CreditLot { UserId = database.ParentUserId, CreditType = CreditType.AI, Source = CreditSource.Cycle, Total = 1 };
            db.AddRange(story, lot);
            await db.SaveChangesAsync();
            storyId = story.Id;
            db.Add(new CreditUsage
            {
                UserId = database.ParentUserId, StoryId = storyId, LotId = lot.Id, Reason = CreditUsageReason.StoryRequest,
                Amount = 1, TokenBudget = 250000, Settlement = CreditSettlement.Completed, ConsumedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddScoped(_ => new ApplicationDbContext(database.Options));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IPlanSettingsProvider, PlanSettingsProvider>();
        await using var provider = services.BuildServiceProvider();
        var recorder = new AiMediaUsageRecorder(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<AiMediaUsageRecorder>.Instance);
        await recorder.RecordAsync(new(storyId, null, AiMediaOperations.Image, "image-model", 200, 1000, 100, 1120, 0));
        await recorder.RecordAsync(new(storyId, null, AiMediaOperations.Speech, "speech-model", 200, 1000, 0, 4000, 0));
        await recorder.RecordAsync(new(storyId, null, AiMediaOperations.WordTiming, "speech-to-text", 200, 0, 0, 0, 90));

        await using (var scope = provider.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var today = DateTime.UtcNow.Date;
            var stats = await new AdminStatisticsService(uow, new CreatorStatisticsService(uow, new RevenueStatisticsService(uow)))
                .GetAiCostAsync(new AiCostStatsQuery { From = today.AddDays(-1), To = today.AddDays(1), Compare = true, Scopes = [StoryScope.Creator] });
            Assert.Equal((1m, 3230m, 1710m, 1520m), (stats.StoryCost["costedStories"].Value, stats.StoryCost["fullCostPerStoryVnd"].Value,
                stats.StoryCost["imageCostPerStoryVnd"].Value, stats.StoryCost["speechCostPerStoryVnd"].Value));
            Assert.Equal((3230m, 0m), (stats.Summary["totalCostVnd"].Value, stats.Summary["totalTokens"].Value));
        }

        await using (var db = new ApplicationDbContext(database.Options))
        {
            // Lượt credit chặn xóa hẳn truyện (quy tắc có sẵn), nên gỡ lượt trước để kiểm riêng khóa ngoại của bảng này.
            await db.Database.ExecuteSqlAsync($"DELETE FROM credit_usages WHERE \"StoryId\" = {storyId}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM stories WHERE \"Id\" = {storyId}");
            var rows = await db.Set<AiMediaUsage>().ToListAsync();
            Assert.Equal(3, rows.Count);
            Assert.All(rows, row => Assert.Null(row.StoryId));
            Assert.Equal(3230m, rows.Sum(row => row.CostVnd));

            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlAsync($"UPDATE plan_settings SET \"AiSpeechToTextPricePerMinuteVnd\" = -1"));
            Assert.Equal("CK_plan_settings_ai_media_price", error.ConstraintName);
        }
    }

    [PostgresFact]
    public async Task Migration_can_be_reverted_and_applied_again()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrations = db.Database.GetMigrations().ToList();
        var previous = migrations[migrations.FindIndex(id => id.EndsWith("_AddAiMediaUsages", StringComparison.Ordinal)) - 1];

        await db.GetService<IMigrator>().MigrateAsync(previous);
        await db.Database.MigrateAsync();

        Assert.Equal(0m, (await db.Set<PlanSettings>().SingleAsync()).AiImageOutputPricePerMillionTokensVnd);
        Assert.Empty(await db.Set<AiMediaUsage>().ToListAsync());
    }
}
