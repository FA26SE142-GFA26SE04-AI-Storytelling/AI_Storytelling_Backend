using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using StoryPlatform.Infrastructure.Security;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG): index duy nhất theo vị trí neo và các truy vấn khi chép học liệu, khi chốt lượt.
public sealed class ManualLearningCarryOverPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    private static readonly string Content = string.Join("\n\n", Enumerable.Range(1, 6).Select(i => $"Đoạn số {i} kể chuyện chú thỏ."));

    [PostgresFact]
    public async Task Saving_a_story_with_a_full_listening_set_keeps_it_and_abandoning_charges_the_credit()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var (storyId, versionId, userId) = await SeedAsync(database);

        await using (var context = new ApplicationDbContext(database.Options))
        await using (var uow = new UnitOfWork(context))
        {
            var service = new CreatorAuthoringService(uow, new CreatorAuthoringOptions(), new ImportPreviewProtector(new EphemeralDataProtectionProvider()));
            await service.SaveContentAsync(userId, storyId, new SaveCreatorContentRequest
            {
                OperationId = "save", RevisionToken = "r0", BaseVersionId = versionId, Title = "Thỏ", Content = "Ngày xưa. " + Content
            });
        }

        await using var db = new ApplicationDbContext(database.Options);
        var next = await db.StoryVersions.SingleAsync(x => x.StoryId == storyId && x.IsCurrent);
        Assert.NotEqual(versionId, next.Id);
        var blocks = new StoryBlockParser().Parse(next.Content!);
        var plan = ListeningInteractionPlanner.Create(7, blocks);
        var rows = await db.Set<ListeningInteraction>().Where(x => x.StoryVersionId == next.Id).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(plan.Items.Count, rows.Count);
        Assert.Equal(rows.Count, rows.Select(x => x.AnchorOffset).Distinct().Count());
        Assert.All(rows, x => Assert.Contains(blocks, b => b.EndOffset == x.AnchorOffset));
        var ids = rows.Select(x => x.Id).ToList();
        Assert.Equal(rows.Count, await db.Set<ListeningInteractionOption>().CountAsync(x => ids.Contains(x.ListeningInteractionId)));
        Assert.Equal("thỏ", (await db.Set<StoryVocabulary>().SingleAsync(x => x.StoryVersionId == next.Id)).Term);

        await using var settle = new UnitOfWork(db);
        Assert.Equal(new StoryCreditSettlement(0, 1), await TokenQuotaService.SettleStoryCreditAsync(settle, storyId, default));
    }

    private static async Task<(int StoryId, int VersionId, int UserId)> SeedAsync(TestDatabase database)
    {
        await using var db = new ApplicationDbContext(database.Options);
        var user = await db.Users.SingleAsync(x => x.Id == database.ParentUserId);
        user.Role = UserRole.ContentCreator;
        var story = new Story
        {
            Title = "Thỏ", Content = Content, Scope = StoryScope.Creator, Source = StorySource.Manual, OutputMode = StoryOutputMode.Learning,
            AgeBand = "6-8", ListeningTargetAge = 7, Status = StoryStatus.Draft, AuthorUserId = user.Id, AuthoringRevisionToken = "r0"
        };
        db.Stories.Add(story);
        await db.SaveChangesAsync();
        var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = "Thỏ", Content = Content, EditorUserId = user.Id };
        var lot = new CreditLot { UserId = user.Id, CreditType = CreditType.AI, Source = CreditSource.Cycle, Total = 3, Remaining = 2 };
        db.AddRange(version, lot);
        await db.SaveChangesAsync();

        db.Add(new StoryVocabulary { StoryVersionId = version.Id, Term = "thỏ", Definition = "Con vật tai dài" });
        var blocks = new StoryBlockParser().Parse(Content);
        foreach (var item in ListeningInteractionPlanner.Create(7, blocks).Items)
        {
            var row = new ListeningInteraction
            {
                StoryVersionId = version.Id, Type = item.Type, TargetAge = 7, Prompt = "Câu hỏi",
                AnchorOffset = blocks.Single(b => b.BlockId == item.Zones[0][0]).EndOffset
            };
            db.Add(row);
            await db.SaveChangesAsync();
            db.Add(new ListeningInteractionOption { ListeningInteractionId = row.Id, SortOrder = 0, Text = "Một" });
        }
        var held = new CreditUsage { UserId = user.Id, LotId = lot.Id, StoryId = story.Id, Reason = CreditUsageReason.StoryRequest, Amount = 1, TokenBudget = 1000 };
        db.Add(held);
        await db.SaveChangesAsync();
        db.Add(new StoryAiTokenUsage
        {
            StoryId = story.Id, CreditUsageId = held.Id, Endpoint = "api/ai/story-content/listening", HttpStatus = 200, InputTokens = 1, OutputTokens = 1
        });
        await db.SaveChangesAsync();
        return (story.Id, version.Id, user.Id);
    }
}
