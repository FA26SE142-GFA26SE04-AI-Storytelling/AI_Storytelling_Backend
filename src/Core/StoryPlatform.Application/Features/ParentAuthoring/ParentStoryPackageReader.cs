using System.Linq.Expressions;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

/// <summary>Result of checking one family grant. Only <see cref="Allowed"/> grants may reach the child.</summary>
public sealed record PackageAccess(ParentStoryPackage? Package, StoryVersion? Version, IReadOnlyList<MediaAsset> Media, Exception? Failure)
{
    public bool Allowed => Failure is null;
}

public sealed class ParentStoryPackageReader(IUnitOfWork uow, IChildProfileAccessGuard guard)
{
    public static MediaAsset ProxyAsset(MediaAsset asset, int grantId) => new()
    {
        Id = asset.Id, StoryVersionId = asset.StoryVersionId, ParentStoryPackageId = asset.ParentStoryPackageId,
        StorySceneId = asset.StorySceneId, StorySegmentId = asset.StorySegmentId, IllustrationBeatId = asset.IllustrationBeatId,
        StoryVocabularyId = asset.StoryVocabularyId, ListeningInteractionId = asset.ListeningInteractionId,
        ListeningInteractionOptionId = asset.ListeningInteractionOptionId, AudioPartKey = asset.AudioPartKey,
        Type = asset.Type, Status = asset.Status, ValidationStatus = asset.ValidationStatus, WordTimings = asset.WordTimings,
        Url = $"/api/v1/child/manual-stories/{grantId}/assets/{asset.Id}", IsCurrent = true
    };
    public async Task<(ParentStoryPackage Package, ParentStoryOperation Grant, Story Story, StoryVersion Version)> AuthorizeAsync(int childId, int grantId, CancellationToken ct)
    {
        var authorized = await AuthorizePackageAsync(childId, grantId, ct);
        await ValidateManifestAsync(uow, authorized.Package, ct);
        return authorized;
    }
    /// <summary>Same access and safety checks as <see cref="AuthorizeAsync"/>, but validates only the requested asset, not the whole package.</summary>
    public async Task<MediaAsset> AuthorizeAssetAsync(int childId, int grantId, int assetId, CancellationToken ct)
    {
        var (p, _, _, _) = await AuthorizePackageAsync(childId, grantId, ct);
        if (!PinnedMediaIds(p).Contains(assetId)) throw new NotFoundException("MediaAsset", assetId);
        var asset = await uow.Repository<MediaAsset>().FirstOrDefaultAsync(x => x.Id == assetId && !x.IsDeleted, cancellationToken: ct);
        EnsureAssetUsable(p, asset);
        return asset!;
    }
    /// <summary>
    /// Same checks as <see cref="AuthorizeAsync"/> for many grants, loading each table once. Keyed by grant id; every requested id
    /// has a result, and one grant's failure never affects another. Database errors and cancellation still propagate.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, PackageAccess>> AuthorizeManyAsync(int childId, IReadOnlyCollection<int> grantIds, CancellationToken ct)
    {
        var results = new Dictionary<int, PackageAccess>();
        var ids = grantIds.Distinct().ToList();
        if (ids.Count == 0) return results;

        var grants = (await uow.Repository<ParentStoryOperation>().FindAsync(ActiveGrants(childId, ids), cancellationToken: ct)).ToDictionary(x => x.Id);
        var packageIds = grants.Values.Where(x => x.ParentStoryPackageId.HasValue).Select(x => x.ParentStoryPackageId!.Value).Distinct().ToList();
        var packages = packageIds.Count == 0 ? [] :
            (await uow.Repository<ParentStoryPackage>().FindAsync(x => packageIds.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct)).ToDictionary(x => x.Id);
        var matched = new List<(int GrantId, ParentStoryPackage Package)>();
        foreach (var id in ids)
            Check(results, id, () =>
            {
                var grant = grants.GetValueOrDefault(id);
                matched.Add((id, EnsurePackageMatches(childId, id, grant, packages.GetValueOrDefault(PackageIdOf(id, grant)))));
            });
        if (matched.Count == 0) return results;

        var storyIds = matched.Select(x => x.Package.StoryId).Distinct().ToList();
        var versionIds = matched.Select(x => x.Package.StoryVersionId).Distinct().ToList();
        var stories = (await uow.Repository<Story>().FindAsync(x => storyIds.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct)).ToDictionary(x => x.Id);
        var versions = (await uow.Repository<StoryVersion>().FindAsync(x => versionIds.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct)).ToDictionary(x => x.Id);
        var audiences = new Dictionary<int, (ParentPackageAudienceSource? Source, AppException? Failure)>();
        foreach (var actor in matched.Select(x => x.Package.CreatedByUserId).Distinct())
        {
            try { audiences[actor] = (await ParentPackageContext.LoadAudienceAsync(uow, guard, actor, childId, ct), null); }
            catch (AppException error) { audiences[actor] = (null, error); }
        }
        var blocked = await GrayZoneGate.FindModeratorBlockedAsync(uow,
            stories.Values.Where(x => x.Scope == StoryScope.Parent).Select(x => x.Id).ToList(), ct);
        var readable = new List<(int GrantId, ParentStoryPackage Package, StoryVersion Version, ParentPackageManifest Manifest)>();
        foreach (var (grantId, package) in matched)
            Check(results, grantId, () =>
            {
                var story = stories.GetValueOrDefault(package.StoryId);
                var version = versions.GetValueOrDefault(package.StoryVersionId);
                ParentPackageContext.EnsureSourceUnchanged(package, story, version);
                var pinned = ParentPackageContext.PinnedAudience(package);
                var (source, failure) = audiences[package.CreatedByUserId];
                if (failure is not null) throw failure;
                ParentPackageContext.EnsureAudienceUnchanged(package, pinned, source!);
                if (version!.Moderation.ModerationZone == ModerationZone.HardBlock || blocked.Contains((story!.Id, version.Id)))
                    throw new ConflictException("SAFETY_MODERATION_REQUIRED");
                readable.Add((grantId, package, version, ReadManifest(package)));
            });

        var data = await LoadManifestDataAsync(uow, readable.Select(x => x.Manifest).ToArray(), ct);
        foreach (var (grantId, package, version, manifest) in readable)
            Check(results, grantId, () =>
            {
                var media = EnsureManifestUsable(package, manifest, data);
                results[grantId] = new(package, version, media, null);
            });
        return results;
    }
    private static void Check(Dictionary<int, PackageAccess> results, int grantId, Action check)
    {
        try { check(); }
        catch (Exception error) when (error is AppException or JsonException) { results[grantId] = new(null, null, [], error); }
    }
    private static Expression<Func<ParentStoryOperation, bool>> ActiveGrants(int childId, List<int> ids) => x => ids.Contains(x.Id) &&
        x.Kind == "FamilyConfirmation" && x.ChildProfileId == childId && x.RevokedAt == null && !x.IsDeleted;
    private static int PackageIdOf(int grantId, ParentStoryOperation? grant) =>
        (grant ?? throw new NotFoundException("Family confirmation", grantId)).ParentStoryPackageId ?? throw new ConflictException("LEGACY_FAMILY_PACKAGE");
    private static ParentStoryPackage EnsurePackageMatches(int childId, int grantId, ParentStoryOperation? grant, ParentStoryPackage? p)
    {
        if (grant is null || p is null || p.Status != "Confirmed" || p.ChildProfileId != childId || p.CreatedByUserId != grant.ActorUserId ||
            p.StoryId != grant.StoryId || p.StoryVersionId != grant.StoryVersionId || grant.ContextFingerprint != p.ContextFingerprint)
            throw new NotFoundException("Family confirmation", grantId);
        return p;
    }
    private static int[] PinnedMediaIds(ParentStoryPackage p)
    {
        try
        {
            return JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)?.MediaAssetIds
                ?? throw new ConflictException("PACKAGE_MANIFEST_INVALID");
        }
        catch (JsonException) { throw new ConflictException("PACKAGE_MANIFEST_INVALID"); }
    }
    private async Task<(ParentStoryPackage Package, ParentStoryOperation Grant, Story Story, StoryVersion Version)> AuthorizePackageAsync(int childId, int grantId, CancellationToken ct)
    {
        var grant = await uow.Repository<ParentStoryOperation>().FirstOrDefaultAsync(ActiveGrants(childId, [grantId]), cancellationToken: ct);
        var id = PackageIdOf(grantId, grant);
        var p = EnsurePackageMatches(childId, grantId, grant,
            await uow.Repository<ParentStoryPackage>().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken: ct));
        var (story, version, _) = await ParentPackageContext.ValidateAsync(uow, guard, p, ct);
        await GrayZoneGate.EnsureCanContinueAsync(uow, story, version, ct);
        return (p, grant!, story, version);
    }
    public async Task<ParentPreparationDto> ReadAsync(int childId, int grantId, CancellationToken ct)
    {
        var (p, grant, _, version) = await AuthorizeAsync(childId, grantId, ct);
        var receipt = JsonSerializer.Deserialize<ParentFamilyConfirmationDto>(grant.ResultJson, ParentPackageContext.Json)!;
        return await PreparationAsync(uow, p, receipt.PreparationId, version, ct);
    }
    public static async Task<ParentPreparationDto> PreparationAsync(IUnitOfWork uow, ParentStoryPackage p, int preparationId, StoryVersion version, CancellationToken ct)
    {
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)!;
        var ids = manifest.SceneIds.ToList();
        var scenes = (await uow.Repository<StoryScene>().FindAsync(x => ids.Contains(x.Id) && x.StoryVersionId == p.StoryVersionId, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var parts = scenes.Length > 0 ? scenes.Select((x, i) => new ParentSegmentDto(i + 1, x.TextRangeStart, x.TextRangeEnd, x.SceneText)).ToArray()
            : new[] { new ParentSegmentDto(1, 0, version.Content!.Length, version.Content) };
        return new(preparationId, p.StoryId, p.StoryVersionId, p.ChildProfileId, 0, p.ContextFingerprint, version.Title,
            JsonSerializer.Deserialize<ParentPackageAudience>(p.ContextSnapshotJson, ParentPackageContext.Json)!.Profile.Language,
            ParentStoryPackageService.Components(p) is { Narration: true } or { Listening: true } ? "combined" : "reading", parts, true, []) { ParentStoryPackageId = p.Id };
    }
    public static async Task ValidateManifestAsync(IUnitOfWork uow, ParentStoryPackage p, CancellationToken ct)
    {
        var manifest = ReadManifest(p);
        EnsureManifestUsable(p, manifest, await LoadManifestDataAsync(uow, [manifest], ct));
    }
    private static ParentPackageManifest ReadManifest(ParentStoryPackage p)
    {
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)
            ?? throw new ConflictException("PACKAGE_MANIFEST_INVALID");
        if (manifest.VocabularyIds is null || manifest.QuizIds is null || manifest.ListeningIds is null || manifest.MediaAssetIds is null || manifest.SceneIds is null || manifest.SegmentIds is null)
            throw new ConflictException("PACKAGE_MANIFEST_INVALID");
        return manifest;
    }
    private sealed record ManifestData(IReadOnlyList<StoryVocabulary> Words, IReadOnlyList<QuizItem> Quiz, IReadOnlyList<ListeningInteraction> Listening,
        IReadOnlyList<ListeningInteractionOption> Options, IReadOnlyList<MediaAsset> Media, IReadOnlyList<StoryScene> Scenes, IReadOnlyList<StorySegment> Segments);
    /// <summary>Loads the rows every given manifest pins, at most one query per table. Decides nothing.</summary>
    private static async Task<ManifestData> LoadManifestDataAsync(IUnitOfWork uow, IReadOnlyCollection<ParentPackageManifest> manifests, CancellationToken ct)
    {
        // List, not an array: EF Core on .NET 10 cannot translate int[].Contains.
        List<int> Ids(Func<ParentPackageManifest, int[]> pinned) => manifests.SelectMany(pinned).Distinct().ToList();
        async Task<IReadOnlyList<T>> Rows<T>(List<int> ids, Expression<Func<T, bool>> filter) where T : BaseEntity =>
            ids.Count == 0 ? [] : await uow.Repository<T>().FindAsync(filter, cancellationToken: ct);
        var words = Ids(x => x.VocabularyIds); var quiz = Ids(x => x.QuizIds); var listening = Ids(x => x.ListeningIds); var media = Ids(x => x.MediaAssetIds);
        // Scenes and segments are only needed to check listening audio.
        var withListening = manifests.Where(x => x.ListeningIds.Length > 0).ToArray();
        var scenes = withListening.SelectMany(x => x.SceneIds).Distinct().ToList(); var segments = withListening.SelectMany(x => x.SegmentIds).Distinct().ToList();
        return new(
            await Rows<StoryVocabulary>(words, x => words.Contains(x.Id) && !x.IsDeleted),
            await Rows<QuizItem>(quiz, x => quiz.Contains(x.Id) && !x.IsDeleted),
            await Rows<ListeningInteraction>(listening, x => listening.Contains(x.Id) && !x.IsDeleted),
            await Rows<ListeningInteractionOption>(listening, x => listening.Contains(x.ListeningInteractionId) && !x.IsDeleted),
            await Rows<MediaAsset>(media, x => media.Contains(x.Id) && !x.IsDeleted),
            await Rows<StoryScene>(scenes, x => scenes.Contains(x.Id) && !x.IsDeleted),
            await Rows<StorySegment>(segments, x => segments.Contains(x.Id) && !x.IsDeleted));
    }
    /// <summary>The whole-package rule, shared by the single and the many-grant check. Returns the package's media.</summary>
    private static IReadOnlyList<MediaAsset> EnsureManifestUsable(ParentStoryPackage p, ParentPackageManifest manifest, ManifestData data)
    {
        var words = manifest.VocabularyIds.ToHashSet(); var quiz = manifest.QuizIds.ToHashSet(); var listening = manifest.ListeningIds.ToHashSet();
        if (data.Words.Count(x => words.Contains(x.Id) && x.ParentStoryPackageId == p.Id && x.StoryVersionId == p.StoryVersionId) != manifest.VocabularyIds.Length ||
            data.Quiz.Count(x => quiz.Contains(x.Id) && x.ParentStoryPackageId == p.Id && x.StoryVersionId == p.StoryVersionId) != manifest.QuizIds.Length ||
            data.Listening.Count(x => listening.Contains(x.Id) && x.ParentStoryPackageId == p.Id && x.StoryVersionId == p.StoryVersionId) != manifest.ListeningIds.Length)
            throw new ConflictException("PACKAGE_MANIFEST_INVALID");
        var media = EnsureMediaUsable(p, manifest.MediaAssetIds, data.Media);
        if (listening.Count > 0)
        {
            var options = data.Options.Where(x => listening.Contains(x.ListeningInteractionId)).ToArray();
            var assets = media.Select(x => ProxyAsset(x, 0)).ToArray();
            var sceneIds = manifest.SceneIds.ToHashSet(); var segmentIds = manifest.SegmentIds.ToHashSet();
            var scenes = data.Scenes.Where(x => sceneIds.Contains(x.Id) && x.StoryVersionId == p.StoryVersionId).ToArray();
            var segments = data.Segments.Where(x => segmentIds.Contains(x.Id)).ToArray();
            foreach (var interaction in data.Listening.Where(x => listening.Contains(x.Id) && x.TargetAge.HasValue))
                if (StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningMediaRequirements.Missing(interaction, options, assets).Count > 0 ||
                    interaction.Type == ListeningInteractionType.RolePlay &&
                    StoryPlatform.Application.Features.ReadingSessions.ChildListeningContent.ModelAudioUrl(interaction, scenes, segments, assets) is null)
                    throw new ConflictException("PACKAGE_LISTENING_MEDIA_INCOMPLETE");
        }
        return media;
    }
    private static MediaAsset[] EnsureMediaUsable(ParentStoryPackage p, int[] pinnedIds, IReadOnlyList<MediaAsset> loaded)
    {
        var pinned = pinnedIds.ToHashSet();
        var media = loaded.Where(x => pinned.Contains(x.Id)).ToArray();
        var byId = media.ToDictionary(x => x.Id);
        foreach (var id in pinnedIds) EnsureAssetUsable(p, byId.GetValueOrDefault(id));
        return media;
    }
    /// <summary>One pinned asset must still be usable; shared by the whole-package check and the single-file check.</summary>
    private static void EnsureAssetUsable(ParentStoryPackage p, MediaAsset? asset)
    {
        if (asset is null || asset.StoryVersionId != p.StoryVersionId || asset.Status != MediaStatus.Ready ||
            asset.ValidationStatus != ValidationStatus.Passed || string.IsNullOrWhiteSpace(asset.Url)) throw new ConflictException("PACKAGE_MEDIA_UNAVAILABLE");
        if (asset.ParentStoryPackageId != p.Id && asset.Type is not (MediaType.Illustration or MediaType.TtsAudio)) throw new ConflictException("PACKAGE_MANIFEST_INVALID");
    }
    public static async Task<ParentStoryPackage?> ForSessionAsync(IUnitOfWork uow, ReadingSession session, CancellationToken ct)
    {
        if (session.ParentStoryPackageId is not int id) return null;
        var reader = new ParentStoryPackageReader(uow, new StoryPlatform.Application.Features.ChildProfiles.Profiles.Services.ChildProfileAccessGuard(uow));
        var result = await reader.AuthorizeAsync(session.ChildProfileId, session.FamilyConfirmationId ?? throw new ForbiddenException(), ct);
        EnsureSessionMatches(session, id, result.Package);
        return result.Package;
    }
    /// <summary>
    /// The frequent check while a child is reading: access, consent, safety policy, moderation and media, as in <see cref="ForSessionAsync"/>.
    /// It skips whether the learning items are complete; opening the story, its content and every activity still check that.
    /// </summary>
    public static async Task EnsureSessionStillAllowedAsync(IUnitOfWork uow, ReadingSession session, CancellationToken ct)
    {
        if (session.ParentStoryPackageId is not int id) return;
        var reader = new ParentStoryPackageReader(uow, new StoryPlatform.Application.Features.ChildProfiles.Profiles.Services.ChildProfileAccessGuard(uow));
        var (package, _, _, _) = await reader.AuthorizePackageAsync(session.ChildProfileId, session.FamilyConfirmationId ?? throw new ForbiddenException(), ct);
        var pinned = PinnedMediaIds(package); var ids = pinned.ToList();
        EnsureMediaUsable(package, pinned, ids.Count == 0 ? [] :
            await uow.Repository<MediaAsset>().FindAsync(x => ids.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct));
        EnsureSessionMatches(session, id, package);
    }
    private static void EnsureSessionMatches(ReadingSession session, int packageId, ParentStoryPackage package)
    {
        if (package.Id != packageId || package.StoryVersionId != session.StoryVersionId || package.StoryId != session.StoryId) throw new ForbiddenException();
    }
}
