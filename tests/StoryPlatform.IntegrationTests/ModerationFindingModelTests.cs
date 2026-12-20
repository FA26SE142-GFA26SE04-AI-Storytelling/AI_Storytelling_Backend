using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.IntegrationTests;

public sealed class ModerationFindingModelTests
{
    [Fact]
    public void ModerationReviewFinding_MapsToTableWithStringEnumsAndIndexes()
    {
        using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);
        var entity = context.Model.FindEntityType(typeof(ModerationReviewFinding))!;

        Assert.Equal("moderation_findings", entity.GetTableName());
        Assert.Equal(typeof(string), entity.FindProperty(nameof(ModerationReviewFinding.CreatorResponse))!.GetProviderClrType());
        Assert.Equal(typeof(string), entity.FindProperty(nameof(ModerationReviewFinding.Verdict))!.GetProviderClrType());
        Assert.Equal("jsonb", entity.FindProperty(nameof(ModerationReviewFinding.TargetSnapshotJson))!.GetColumnType());
        Assert.Equal(32, entity.FindProperty(nameof(ModerationReviewFinding.PartType))!.GetMaxLength());
        Assert.Equal(500, entity.FindProperty(nameof(ModerationReviewFinding.Quote))!.GetMaxLength());
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(ModerationReviewFinding.ModerationItemId));
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(ModerationReviewFinding.StoryId));
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(ModerationReviewFinding.PreviousFindingId));
    }
}
