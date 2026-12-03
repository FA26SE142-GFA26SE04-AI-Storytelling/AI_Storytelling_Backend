using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Nạp đúng dữ liệu mà bé thấy khi đọc (cảnh, đoạn, tranh, media, tương tác) để dựng bằng ChildListeningContent.Build.
/// Dùng chung cho màn đọc của bé và báo cáo phụ huynh để hai bên không lệch nhau.
/// </summary>
public static class ChildListeningCatalog
{
    public sealed record Loaded(List<StoryScene> Scenes, IReadOnlyList<StorySegment> Segments, IReadOnlyList<IllustrationBeat> Beats,
        List<MediaAsset> Assets, IReadOnlyList<ListeningInteraction> Interactions, IReadOnlyList<ListeningInteractionOption> Options);

    public static ParentPackageManifest? ManifestOf(ParentStoryPackage? package) => package is null
        ? null : JsonSerializer.Deserialize<ParentPackageManifest>(package.ManifestJson, ParentPackageContext.Json)!;

    public static async Task<Loaded> LoadAsync(IUnitOfWork uow, ReadingSession session, int versionId,
        ParentPackageManifest? manifest, CancellationToken ct)
    {
        var allowedAssets = manifest?.MediaAssetIds.ToList() ?? [];
        var allowedListening = manifest?.ListeningIds.ToList() ?? [];
        var scenes = (await uow.Repository<StoryScene>().FindAsync(
                scene => scene.StoryVersionId == versionId && !scene.IsDeleted, cancellationToken: ct))
            .OrderBy(scene => scene.SceneIndex).ToList();
        var sceneIds = scenes.Select(scene => scene.Id).ToList();
        var segments = await uow.Repository<StorySegment>().FindAsync(
            segment => sceneIds.Contains(segment.StorySceneId) && !segment.IsDeleted, cancellationToken: ct);
        var beats = await uow.Repository<IllustrationBeat>().FindAsync(
            beat => sceneIds.Contains(beat.StorySceneId) && !beat.IsDeleted, cancellationToken: ct);
        var assets = (await uow.Repository<MediaAsset>().FindAsync(
            asset => asset.StoryVersionId == versionId && (manifest == null ? asset.ParentStoryPackageId == null : allowedAssets.Contains(asset.Id)) && asset.Status == MediaStatus.Ready && !asset.IsDeleted,
            cancellationToken: ct))
            .OrderByDescending(asset => asset.CompletedAt ?? asset.CreatedAt).ThenByDescending(asset => asset.Id).ToList();
        if (manifest is not null) assets = assets.Select(x => ParentStoryPackageReader.ProxyAsset(x, session.FamilyConfirmationId!.Value)).ToList();
        var interactions = await uow.Repository<ListeningInteraction>().FindAsync(
            interaction => interaction.StoryVersionId == versionId && interaction.ParentStoryPackageId == session.ParentStoryPackageId && (manifest == null || allowedListening.Contains(interaction.Id)) && !interaction.IsDeleted, cancellationToken: ct);
        var interactionIds = interactions.Select(interaction => interaction.Id).ToList();
        IReadOnlyList<ListeningInteractionOption> options = interactionIds.Count == 0 ? [] :
            await uow.Repository<ListeningInteractionOption>().FindAsync(
                option => interactionIds.Contains(option.ListeningInteractionId) && !option.IsDeleted, cancellationToken: ct);
        return new Loaded(scenes, segments, beats, assets, interactions, options);
    }
}
