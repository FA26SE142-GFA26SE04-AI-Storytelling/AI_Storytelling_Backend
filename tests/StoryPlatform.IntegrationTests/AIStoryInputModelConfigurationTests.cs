using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.IntegrationTests;

public sealed class AIStoryInputModelConfigurationTests
{
    [Fact]
    public void Model_has_phase_one_persistence_constraints()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options;
        using var context = new ApplicationDbContext(options);

        var story = context.Model.FindEntityType(typeof(Story))!;
        Assert.True(story.FindProperty(nameof(Story.Title))!.IsNullable);
        Assert.Equal(20, story.FindProperty(nameof(Story.VocabularyLevel))!.GetMaxLength());
        var outputMode = story.FindProperty(nameof(Story.OutputMode))!;
        Assert.False(outputMode.IsNullable);
        Assert.Equal(StoryOutputMode.Learning, outputMode.GetDefaultValue());
        Assert.Equal(30, outputMode.GetMaxLength());

        var request = context.Model.FindEntityType(typeof(StoryGenerationRequest))!;
        Assert.Equal("story_generation_requests", request.GetTableName());

        Assert.True(request.FindProperty(nameof(StoryGenerationRequest.ConcurrencyToken))!.IsConcurrencyToken);

        Assert.Contains(request.GetIndexes(), index =>
            index.IsUnique &&
            index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(StoryGenerationRequest.SubmittedByUserId), nameof(StoryGenerationRequest.IdempotencyKey)]));
        Assert.Contains(request.GetIndexes(), index => index.IsUnique && index.GetFilter() is not null);
    }

    [Fact]
    public void Model_has_phase_two_current_version_and_active_job_constraints()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options;
        using var context = new ApplicationDbContext(options);

        var version = context.Model.FindEntityType(typeof(StoryVersion))!;
        Assert.Contains(version.GetIndexes(), index =>
            index.IsUnique && index.Properties.Select(property => property.Name).SequenceEqual([nameof(StoryVersion.StoryId)]) &&
            index.GetFilter()!.Contains(nameof(StoryVersion.IsCurrent)));

        var job = context.Model.FindEntityType(typeof(StoryGenerationJob))!;
        Assert.True(job.FindProperty(nameof(StoryGenerationJob.ConcurrencyToken))!.IsConcurrencyToken);
        Assert.True(job.FindProperty(nameof(StoryGenerationJob.LeaseExpiresAt))!.IsNullable);
        Assert.Contains(job.GetIndexes(), index => index.IsUnique && index.GetFilter()!.Contains("Processing"));
        Assert.Contains(job.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual([
                nameof(StoryGenerationJob.Status),
                nameof(StoryGenerationJob.Stage),
                nameof(StoryGenerationJob.LeaseExpiresAt)]));
    }

    [Fact]
    public void Attempt_answer_text_fits_the_placements_of_a_six_card_compare_table()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options;
        using var context = new ApplicationDbContext(options);

        // Cách ChildListeningService lưu bài nộp tuổi 10: JSON vị trí từng thẻ.
        var placements = Enumerable.Range(0, 6).Select(i =>
            new StoryPlatform.Application.Features.ReadingSessions.PlacementDto(0, 1_000_000 + i) { SlotKey = $"column:{i % 3 + 1}" });
        var json = System.Text.Json.JsonSerializer.Serialize(placements);

        var maxLength = context.Model.FindEntityType(typeof(ListeningInteractionAttempt))!
            .FindProperty(nameof(ListeningInteractionAttempt.AnswerText))!.GetMaxLength();
        Assert.True(json.Length > 200, "six placements used to overflow the old 200-character column");
        Assert.True(json.Length <= maxLength, $"{json.Length} > {maxLength}");
    }
}
