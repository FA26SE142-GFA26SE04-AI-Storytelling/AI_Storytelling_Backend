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
using StoryPlatform.Application.Features.MediaGeneration.Services;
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

    [PostgresFact]
    public async Task Media_backfill_queries_skip_items_that_were_given_up()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var story = new Story { Title = "Thỏ", Scope = StoryScope.Creator, Source = StorySource.Ai, AuthorUserId = database.ParentUserId, AgeBand = "6-8" };
        db.Add(story);
        await db.SaveChangesAsync();
        var current = new StoryVersion { StoryId = story.Id, VersionNo = 2, IsCurrent = true, Title = "Thỏ", Content = "A" };
        var old = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = false, Title = "Thỏ", Content = "A" };
        db.AddRange(current, old);
        await db.SaveChangesAsync();
        var scenes = new[] { current, old }.Select(v => new StoryScene { StoryVersionId = v.Id, SceneIndex = 0, SceneText = "A", TextRangeStart = 0, TextRangeEnd = 1 }).ToArray();
        db.AddRange(scenes);
        await db.SaveChangesAsync();

        ListeningInteraction Item(StoryVersion version, ListeningInteractionType type, int anchor, int misses) => new()
        {
            StoryVersionId = version.Id, StorySceneId = scenes.Single(s => s.StoryVersionId == version.Id).Id, TargetAge = 7,
            Type = type, AnchorOffset = anchor, TargetLabel = "Thỏ", HotspotMisses = misses
        };
        var exhausted = Item(current, ListeningInteractionType.PictureSearch, 1, 3);
        var fresh = Item(current, ListeningInteractionType.PictureSearch, 2, 0);
        var exhaustedOld = Item(old, ListeningInteractionType.PictureSearch, 1, 3);
        var trueFalse = Item(current, ListeningInteractionType.TrueFalse, 3, 0);
        db.AddRange(exhausted, fresh, exhaustedOld, trueFalse);
        await db.SaveChangesAsync();
        ListeningInteractionOption Evidence(int order, int misses) => new()
            { ListeningInteractionId = trueFalse.Id, SortOrder = order, Text = "Câu", ImageDescription = "bụi cây", HotspotMisses = misses };
        var open = Evidence(1, 2);
        db.AddRange(open, Evidence(2, 3));
        MediaAsset Audio(bool unavailable) => new()
        {
            StoryVersionId = current.Id, ListeningInteractionId = fresh.Id, Type = MediaType.ListeningAudio, AudioPartKey = unavailable ? "text" : "prompt",
            Status = MediaStatus.Ready, IsCurrent = true, Url = "a.wav", Provider = "GeminiTTS", WordTimingUnavailable = unavailable
        };
        var audio = Audio(false);
        db.AddRange(audio, Audio(true));
        await db.SaveChangesAsync();

        var interactions = db.Set<ListeningInteraction>();
        var versions = db.Set<StoryVersion>();
        var stories = db.Set<Story>();
        Task<List<int>> Searches() => MediaGenerationService.SearchHotspotCandidates(interactions, versions, stories).Select(x => x.Id).ToListAsync();
        Task<List<int>> Evidences() => MediaGenerationService.EvidenceHotspotCandidates(db.Set<ListeningInteractionOption>(), interactions, versions, stories)
            .Select(x => x.Id).ToListAsync();
        Assert.Equal([fresh.Id, exhausted.Id], await Searches());
        Assert.Equal([open.Id], await Evidences());
        Assert.Equal([audio.Id], await MediaGenerationService.WordTimingCandidates(db.Set<MediaAsset>(), interactions).Select(x => x.Id).ToListAsync());

        story.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.Empty(await Searches());
        Assert.Empty(await Evidences());

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE listening_interactions SET \"HotspotMisses\" = -1"));
        Assert.Equal("CK_listening_interactions_hotspot_misses", error.ConstraintName);
    }
}
