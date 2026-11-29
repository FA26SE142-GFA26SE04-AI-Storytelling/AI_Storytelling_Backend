using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class Age10ListeningMigrationTests
{
    [Fact]
    public void UpgradeAddsOnlyNullableTextLayout_AndKeepsExistingEnumValues()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=metadata_only;Username=unused;Password=unused").Options);
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations.Single(x => x.Key.EndsWith("_AddAge10ListeningInteractions")).Value, db.Database.ProviderName!);
        var column = Assert.IsType<AddColumnOperation>(Assert.Single(migration.UpOperations));
        Assert.Equal("listening_interactions", column.Table);
        Assert.Equal("LayoutJson", column.Name);
        Assert.Equal("text", column.ColumnType);
        Assert.True(column.IsNullable);
        Assert.Null(column.DefaultValue);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(22, (int)ListeningInteractionType.WhatIf);
        Assert.Equal(new[] { 23, 24, 25, 26, 27 }, new[] { ListeningInteractionType.LogicPuzzle, ListeningInteractionType.CompareTable,
            ListeningInteractionType.ProblemPlan, ListeningInteractionType.ConsequenceChain, ListeningInteractionType.ParallelTracks }.Select(x => (int)x));
        Assert.Equal(6, (int)ListeningOptionRole.Fact);
        var entity = db.Model.FindEntityType(typeof(ListeningInteraction))!;
        Assert.True(entity.FindProperty(nameof(ListeningInteraction.LayoutJson))!.IsNullable);
    }
}
