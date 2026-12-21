using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.IntegrationTests;

public sealed class ModerationFindingModelTests
{
    [Fact]
    public void ModerationReviewFinding_MapsToTableWithStringEnumsAndIndexes()
    {
        using var context = CreateModelOnlyContext();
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

    private static ApplicationDbContext CreateModelOnlyContext() =>
        new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

    [Fact]
    public void ModerationSeverity_MapsFourNewColumns()
    {
        using var db = CreateModelOnlyContext();
        var finding = db.Model.FindEntityType(typeof(ModerationReviewFinding))!;
        var severity = finding.FindProperty(nameof(ModerationReviewFinding.Severity))!;
        Assert.False(severity.IsNullable);
        Assert.Equal(16, severity.GetMaxLength());
        Assert.Equal(typeof(string), severity.GetProviderClrType());
        Assert.Equal(FindingSeverity.Minor, severity.GetDefaultValue());

        var reasons = finding.FindProperty(nameof(ModerationReviewFinding.SafetyReasonsJson))!;
        Assert.True(reasons.IsNullable);
        Assert.Equal("jsonb", reasons.GetColumnType());

        var item = db.Model.FindEntityType(typeof(ModerationItem))!;
        Assert.True(item.FindProperty(nameof(ModerationItem.RevisionDueAt))!.IsNullable);
        Assert.True(item.FindProperty(nameof(ModerationItem.RevisionReminderSentAt))!.IsNullable);
    }

    [Fact]
    public void FindingSuggestion_MapsTableStringStatusJsonbAndIndex()
    {
        using var context = CreateModelOnlyContext();
        var entity = context.Model.FindEntityType(typeof(StoryPlatform.Domain.Entities.ModerationFindingSuggestion))!;

        Assert.Equal("moderation_finding_suggestions", entity.GetTableName());
        var status = entity.FindProperty("Status")!;
        Assert.Equal(typeof(string), status.GetProviderClrType());
        Assert.Equal(16, status.GetMaxLength());
        Assert.Equal(32, entity.FindProperty("PartType")!.GetMaxLength());
        Assert.Equal(500, entity.FindProperty("Explanation")!.GetMaxLength());
        Assert.Equal("jsonb", entity.FindProperty("OriginalJson")!.GetColumnType());
        Assert.Equal("jsonb", entity.FindProperty("SuggestedJson")!.GetColumnType());
        Assert.False(entity.FindProperty("OriginalJson")!.IsNullable);
        Assert.True(entity.FindProperty("SuggestedJson")!.IsNullable);
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "FindingId", "CreatedAt" }));
    }

    [Fact]
    public void MediaAsset_has_finding_regeneration_columns()
    {
        using var context = CreateModelOnlyContext();
        var entity = context.Model.FindEntityType(typeof(StoryPlatform.Domain.Entities.MediaAsset))!;

        Assert.True(entity.FindProperty("ModerationFindingId")!.IsNullable);
        var feedback = entity.FindProperty("RegenerationFeedback")!;
        Assert.True(feedback.IsNullable);
        Assert.Equal(1000, feedback.GetMaxLength());
        Assert.Contains(entity.GetIndexes(), i => i.Properties.SingleOrDefault(p => p.Name == "ModerationFindingId") != null && i.GetFilter() == "\"ModerationFindingId\" IS NOT NULL");
    }
}
