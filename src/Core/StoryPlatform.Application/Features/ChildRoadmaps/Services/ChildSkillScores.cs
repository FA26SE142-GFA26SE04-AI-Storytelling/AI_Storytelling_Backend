using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public sealed record ScoredInteraction(
    int InteractionId, ListeningInteractionType Type, int? TargetAge, int StoryId, int? ReadingLevel,
    DateTime At, double? Score, bool Participated);

public sealed record VoiceRecord(
    ListeningInteractionType Type, int? TargetAge, int StoryId, DateTime At, int Good, int Retry, int Skipped, int Total);

/// <summary>Nạp điểm tương tác và bản ghi đọc to của một bé để dựng hồ sơ kỹ năng và báo cáo (chỉ đọc).</summary>
public static class ChildSkillScores
{
    public static async Task<List<ScoredInteraction>> LoadAsync(
        IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)
    {
        var attempts = await unitOfWork.Repository<ListeningInteractionAttempt>().FindAsync(
            attempt => attempt.ChildProfileId == childProfileId && !attempt.IsDeleted && !attempt.IsRedo,
            cancellationToken: cancellationToken);
        if (attempts.Count == 0)
        {
            return [];
        }

        var interactionIds = attempts.Select(attempt => attempt.ListeningInteractionId).Distinct().ToList();
        var interactions = await unitOfWork.Repository<ListeningInteraction>().FindAsync(
            interaction => interactionIds.Contains(interaction.Id) && !interaction.IsDeleted
                           && interaction.ParentStoryPackageId == null,
            cancellationToken: cancellationToken);
        if (interactions.Count == 0)
        {
            return [];
        }

        var knownIds = interactions.Select(interaction => interaction.Id).ToList();
        var options = await unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
            option => knownIds.Contains(option.ListeningInteractionId) && !option.IsDeleted,
            cancellationToken: cancellationToken);
        var stories = await StoryByVersionAsync(
            unitOfWork, interactions.Select(interaction => interaction.StoryVersionId), cancellationToken);

        var result = new List<ScoredInteraction>();
        foreach (var interaction in interactions)
        {
            var score = ListeningScoreCalculator.Score(
                interaction, attempts, options.Where(option => option.ListeningInteractionId == interaction.Id).ToList());
            if (!score.Participated || !stories.TryGetValue(interaction.StoryVersionId, out var story))
            {
                continue;
            }

            result.Add(new ScoredInteraction(
                interaction.Id, interaction.Type, interaction.TargetAge, story.StoryId, story.ReadingLevel,
                score.At!.Value, score.Score, true));
        }

        return result;
    }

    public static async Task<List<VoiceRecord>> LoadVoiceAsync(
        IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)
    {
        var recordings = await unitOfWork.Repository<ReadAloudRecording>().FindAsync(
            recording => recording.ChildProfileId == childProfileId && recording.ListeningInteractionId != null
                         && recording.TotalCount > 0 && !recording.IsDeleted,
            cancellationToken: cancellationToken);
        if (recordings.Count == 0)
        {
            return [];
        }

        var interactionIds = recordings.Select(recording => recording.ListeningInteractionId!.Value).Distinct().ToList();
        var interactions = (await unitOfWork.Repository<ListeningInteraction>().FindAsync(
                interaction => interactionIds.Contains(interaction.Id) && !interaction.IsDeleted
                               && interaction.ParentStoryPackageId == null,
                cancellationToken: cancellationToken))
            .ToDictionary(interaction => interaction.Id);
        var stories = await StoryByVersionAsync(
            unitOfWork, interactions.Values.Select(interaction => interaction.StoryVersionId), cancellationToken);

        var result = new List<VoiceRecord>();
        foreach (var recording in recordings)
        {
            if (!interactions.TryGetValue(recording.ListeningInteractionId!.Value, out var interaction)
                || !stories.TryGetValue(interaction.StoryVersionId, out var story))
            {
                continue;
            }

            result.Add(new VoiceRecord(
                interaction.Type, interaction.TargetAge, story.StoryId, recording.RecordedAt,
                recording.GoodCount, recording.RetryCount, recording.SkippedCount, recording.TotalCount));
        }

        return result;
    }

    private static async Task<Dictionary<int, (int StoryId, int? ReadingLevel)>> StoryByVersionAsync(
        IUnitOfWork unitOfWork, IEnumerable<int> versionIds, CancellationToken cancellationToken)
    {
        var ids = versionIds.Distinct().ToList();
        var versions = await unitOfWork.Repository<StoryVersion>().FindAsync(
            version => ids.Contains(version.Id), cancellationToken: cancellationToken);
        var storyIds = versions.Select(version => version.StoryId).Distinct().ToList();
        var stories = (await unitOfWork.Repository<Story>().FindAsync(
                story => storyIds.Contains(story.Id), cancellationToken: cancellationToken))
            .ToDictionary(story => story.Id);
        return versions.ToDictionary(
            version => version.Id,
            version => (version.StoryId, stories.GetValueOrDefault(version.StoryId)?.ReadingLevel));
    }
}
