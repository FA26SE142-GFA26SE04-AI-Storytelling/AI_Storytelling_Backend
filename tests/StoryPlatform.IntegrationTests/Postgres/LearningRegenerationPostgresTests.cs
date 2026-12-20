using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG): khoá advisory theo truyện khi giữ lần sinh lại học liệu.
public sealed class LearningRegenerationPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task Concurrent_requests_cannot_pass_the_limit()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var story = new Story
        {
            Title = "Thỏ", Scope = StoryScope.Creator, AgeBand = "6-8", Status = StoryStatus.Ready, AuthorUserId = database.ModeratorId
        };
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            seed.Stories.Add(story);
            await seed.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddScoped(_ => new ApplicationDbContext(database.Options));
        services.AddScoped<IUnitOfWork>(sp => new UnitOfWork(sp.GetRequiredService<ApplicationDbContext>()));
        services.AddScoped<IPlanSettingsProvider, PlanSettingsProvider>();
        await using var provider = services.BuildServiceProvider();

        async Task<bool> TryReserveAsync()
        {
            await using var scope = provider.CreateAsyncScope();
            var ledger = new LearningRegenerationLedger(scope.ServiceProvider.GetRequiredService<IUnitOfWork>(),
                scope.ServiceProvider.GetRequiredService<IPlanSettingsProvider>(), provider.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<LearningRegenerationLedger>.Instance);
            try
            {
                await ledger.ReserveAsync(story.Id, database.ModeratorId, [LearningPart.Quiz]);
                return true;
            }
            catch (ConflictException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => TryReserveAsync()));

        Assert.Equal(3, outcomes.Count(passed => passed));
        await using var db = new ApplicationDbContext(database.Options);
        Assert.Equal(3, await db.StoryLearningRegenerations.CountAsync());
    }
}
