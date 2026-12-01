using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>Single media completion rule used by both progress and finalization.</summary>
public sealed class MediaReadinessService : IMediaReadinessService
{
    private readonly IUnitOfWork _unitOfWork;

    public MediaReadinessService(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

    public async Task<MediaReadinessResult> CheckAsync(int storyVersionId, int? expectedSceneCount,
        CancellationToken cancellationToken = default)
    {
        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == storyVersionId, cancellationToken: cancellationToken);
        // EF parameter extraction on .NET 10 can bind array Contains to the span overload.
        // List<T>.Contains remains a stable, translatable instance method.
        var sceneIds = scenes.Select(x => x.Id).ToList();
        var beats = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(
            x => sceneIds.Contains(x.StorySceneId), cancellationToken: cancellationToken);
        var segments = await _unitOfWork.Repository<StorySegment>().FindAsync(
            x => sceneIds.Contains(x.StorySceneId), cancellationToken: cancellationToken);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
            x => x.ParentStoryPackageId == null && x.IsCurrent && x.StoryVersionId == storyVersionId && x.StorySceneId != null,
            cancellationToken: cancellationToken);

        var scenesWithoutValidBeats = scenes.Where(scene =>
        {
            var sceneBeats = beats.Where(x => x.StorySceneId == scene.Id)
                .OrderBy(x => x.BeatOrder).ToArray();
            return sceneBeats.Length is < 1 or > 3 ||
                   sceneBeats.Where((beat, index) => beat.BeatOrder != index + 1).Any();
        }).Select(x => x.Id).ToArray();

        var missingBeats = beats.Where(beat => !assets.Any(asset =>
            asset.IllustrationBeatId == beat.Id && asset.StorySceneId == beat.StorySceneId &&
            asset.Type == MediaType.Illustration && asset.Status == MediaStatus.Ready &&
            asset.ValidationStatus == ValidationStatus.Passed)).Select(x => x.Id).ToArray();
        var missingAudio = segments.Where(segment => !assets.Any(asset =>
            asset.StorySegmentId == segment.Id && asset.Type == MediaType.TtsAudio &&
            asset.Status == MediaStatus.Ready)).Select(x => x.Id).ToArray();
        var manualReview = assets.Where(x => x.Status == MediaStatus.ManualReview)
            .Select(x => x.Id).ToArray();

        var missingListening = await MissingListeningMediaAsync(storyVersionId, cancellationToken);

        var ready = scenes.Count > 0 && (!expectedSceneCount.HasValue || scenes.Count == expectedSceneCount.Value) &&
                    scenesWithoutValidBeats.Length == 0 && missingBeats.Length == 0 &&
                    missingAudio.Length == 0 && manualReview.Length == 0 && missingListening.Count == 0;
        return new MediaReadinessResult(ready, scenes.Count, beats.Count,
            beats.Count(beat => !missingBeats.Contains(beat.Id)),
            segments.Count - missingAudio.Length,
            scenesWithoutValidBeats, missingBeats, missingAudio, manualReview)
        {
            MissingListeningMedia = missingListening
        };
    }

    // Tương tác cần scene, audio Ready và ảnh Đoán tranh Ready đã qua kiểm tra.
    private async Task<IReadOnlyList<string>> MissingListeningMediaAsync(int storyVersionId, CancellationToken ct)
    {
        var version = await _unitOfWork.Repository<StoryVersion>().GetByIdAsync(storyVersionId, ct);
        var story = version is null ? null : await _unitOfWork.Repository<Story>().GetByIdAsync(version.StoryId, ct);
        var eligible = CreatorManualListeningService.UsesLegacyListening(story) ||
            story is { OutputMode: StoryOutputMode.Learning } &&
            (story.Source == StorySource.Ai ||
             story is { Source: StorySource.Manual, Scope: StoryScope.Creator, ListeningTargetAge: not null });
        var ages = eligible && ListeningInteractionGenerator.HasPlan(version?.Content, ListeningInteractionGenerator.ToAgeBand(story!.AgeBand))
            ? ListeningAgeSets.RequiredAgesFor(ListeningInteractionGenerator.ToAgeBand(story!.AgeBand), story.ListeningTargetAge).ToList() : [];
        var interactions = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.ParentStoryPackageId == null && x.StoryVersionId == storyVersionId && x.TargetAge != null && !x.IsDeleted, cancellationToken: ct);
        interactions = interactions.Where(x => x.TargetAge.HasValue && ages.Contains(x.TargetAge.Value)).ToList();
        var missing = ages.Where(age => interactions.All(x => x.TargetAge != age)).Select(age => $"age:{age}:listening-set").ToList();
        if (interactions.Count == 0) return missing;
        var ids = interactions.Select(x => x.Id).ToList();
        var options = await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
            x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.ParentStoryPackageId == null && x.StoryVersionId == storyVersionId && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready &&
            (x.Type == MediaType.ListeningAudio || x.Type == MediaType.ListeningImage || x.Type == MediaType.Illustration), cancellationToken: ct);
        IReadOnlyList<StoryScene> scenes = [];
        IReadOnlyList<IllustrationBeat> beats = [];
        if (interactions.Any(x => x.Type == ListeningInteractionType.PictureSearch))
        {
            scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(x =>
                x.StoryVersionId == storyVersionId && !x.IsDeleted, cancellationToken: ct);
            var sceneIds = scenes.Select(x => x.Id).ToList();
            beats = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(x =>
                sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        }

        foreach (var interaction in interactions.OrderBy(x => x.AnchorOffset))
        {
            if (interaction.StorySceneId is null) missing.Add($"{interaction.Id}:scene");
            missing.AddRange(ListeningMediaRequirements.Missing(interaction, options, assets));
            if (interaction.Type == ListeningInteractionType.PictureSearch &&
                (HotspotBox.TryParse(interaction.HotspotJson) is not { } hotspot ||
                 ChildListeningContent.StoryPicture(interaction.SourceStart, scenes, beats, assets, true)?.Id != hotspot.AssetId) &&
                !missing.Contains($"{interaction.Id}:i:hotspot"))
                missing.Add($"{interaction.Id}:i:hotspot");
        }
        return missing;
    }
}
