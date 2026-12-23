using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class ParentStoryPackageTests
{
    [Fact]
    public async Task Parent_package_media_coordinator_strips_nested_audience_and_preserves_internal_tts_pinning()
    {
        var f = new Fixture();
        await f.Initialize();
        var (p, _) = await QueueMedia(f, new(Images: true, Narration: true), child: 3);
        var packageId = p.Id;
        var version = f.Store.Items<StoryVersion>().Single(x => x.Id == p.StoryVersionId);

        var voice = new ConfigurableVoice();
        var capturingImages = new CapturingBoundaryImageProvider();
        var result = await MediaWorker(f, voice, capturingImages).ProcessNextAsync(default);

        Assert.True(result.Success, result.ErrorCode);
        var persistedPackage = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == packageId);
        Assert.Equal("Review", persistedPackage.Status);
        Assert.NotEmpty(capturingImages.Payloads);

        // Internal MediaContext keeps nested acceptedContext.audience and ttsConfigurationFingerprint.
        var persistedContext = f.Store.Items<MediaContext>().Single(x => x.ParentStoryPackageId == packageId);
        using var internalDoc = JsonDocument.Parse(persistedContext.ContextJson);
        var acceptedContext = internalDoc.RootElement.GetProperty("storyFacts").GetProperty("acceptedContext");
        Assert.True(acceptedContext.TryGetProperty("audience", out _));
        Assert.Equal(voice.ConfigurationFingerprint, acceptedContext.GetProperty("ttsConfigurationFingerprint").GetString());

        // Provider payload receives only projected story facts & visual design.
        foreach (var payload in capturingImages.Payloads)
        {
            using var providerDoc = JsonDocument.Parse(payload);
            var storyFacts = providerDoc.RootElement.GetProperty("storyFacts");
            Assert.Equal(version.Title, storyFacts.GetProperty("title").GetString());
            Assert.Equal(version.Content, storyFacts.GetProperty("canonicalContent").GetString());
            Assert.DoesNotContain("acceptedContext", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("acceptedInput", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("audience", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("ttsConfigurationFingerprint", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("childId", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("childProfileId", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("sourceStoryVersionId", payload, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Parent_package_media_coordinator_fails_permanently_on_invalid_persisted_context_without_provider_or_retry()
    {
        var f = new Fixture();
        await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Images: true), child: 3);
        var packageId = p.Id;
        var jobId = job.Id;

        await f.Store.Uow.Object.Repository<MediaContext>().AddAsync(new MediaContext
        {
            StoryVersionId = p.StoryVersionId,
            ParentStoryPackageId = packageId,
            Revision = p.Revision,
            ContextJson = """{"schemaVersion":1,"storyFacts":{"title":"Old","canonicalContent":"Body"}}"""
        });

        var voice = new ConfigurableVoice();
        var images = new CountingImage();
        var result = await MediaWorker(f, voice, images).ProcessNextAsync(default);

        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("MEDIA_PROVIDER_CONTEXT_INVALID", result.ErrorCode);
        Assert.Equal(0, images.Calls);
        Assert.Equal(0, voice.Calls);

        // Re-read persisted rows from f.Store after rollback/commit.
        var persistedJob = f.Store.Items<StoryGenerationJob>().Single(x => x.Id == jobId);
        var persistedPackage = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == packageId);
        Assert.Equal(GenerationJobStatus.Failed, persistedJob.Status);
        Assert.Equal("MEDIA_PROVIDER_CONTEXT_INVALID", persistedJob.ErrorCode);
        Assert.Null(persistedJob.NextAttemptAt);
        Assert.Equal("Failed", persistedPackage.Status);
        Assert.Equal("MEDIA_PROVIDER_CONTEXT_INVALID", persistedPackage.LastErrorCode);
    }

    [Fact]
    public async Task Parent_package_ready_asset_reuse_does_not_call_image_provider_or_modify_delivered_references()
    {
        var f = new Fixture();
        await f.Initialize();
        var (p, _) = await QueueMedia(f, new(Images: true), child: 3);
        var packageId = p.Id;

        var scenes = await ParentStoryPackageLayout.EnsureAsync(
            f.Store.Uow.Object,
            f.Store.Items<StoryVersion>().Single(x => x.Id == p.StoryVersionId),
            new StorySegmentService(),
            default);
        Assert.True(scenes.Count >= 2);

        var expectedUrls = new Dictionary<int, string>();
        foreach (var scene in scenes.OrderBy(x => x.SceneIndex))
        {
            var beat = await f.Store.Uow.Object.Repository<IllustrationBeat>().AddAsync(new IllustrationBeat
            {
                StorySceneId = scene.Id,
                BeatOrder = 1,
                StartOffset = 0,
                EndOffset = scene.SceneText.Length,
                VisualFocus = $"Main visual moment {scene.SceneIndex}"
            });
            var url = $"already-delivered-image-{scene.SceneIndex}.png";
            var readyAsset = await f.Store.Uow.Object.Repository<MediaAsset>().AddAsync(new MediaAsset
            {
                StoryVersionId = p.StoryVersionId,
                ParentStoryPackageId = packageId,
                StorySceneId = scene.Id,
                SceneIndex = scene.SceneIndex,
                IllustrationBeatId = beat.Id,
                Type = MediaType.Illustration,
                Status = MediaStatus.Ready,
                ValidationStatus = ValidationStatus.Passed,
                Url = url,
                IsCurrent = true
            });
            expectedUrls[readyAsset.Id] = url;
        }

        var voice = new ConfigurableVoice();
        var images = new CountingImage();
        var result = await MediaWorker(f, voice, images).ProcessNextAsync(default);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(0, images.Calls);
        Assert.Equal(0, voice.Calls);

        var persistedPackage = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == packageId);
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(persistedPackage.ManifestJson, ParentPackageContext.Json)!;
        Assert.Equal(expectedUrls.Keys.OrderBy(x => x), manifest.MediaAssetIds.OrderBy(x => x));
        foreach (var (assetId, expectedUrl) in expectedUrls)
        {
            var asset = f.Store.Items<MediaAsset>().Single(x => x.Id == assetId);
            Assert.Equal(expectedUrl, asset.Url);
        }

        // Confirm and deliver, then verify manifest and asset URLs remain unchanged.
        var current = await f.Packages.GetAsync(1, f.StoryId, packageId, default);
        var confirmed = await f.Packages.ConfirmAsync(1, f.StoryId, packageId,
            new() { OperationId = "confirm-ready-reuse", PackageToken = current.PackageToken }, default);
        var grant = Assert.Single(await f.Packages.DeliverAsync(1, f.StoryId, f.Grant("deliver-ready-reuse", confirmed), default));
        Assert.Equal(packageId, grant.ParentStoryPackageId);
        var deliveredPackage = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == packageId);
        Assert.Equal(persistedPackage.ManifestJson, deliveredPackage.ManifestJson);
        foreach (var (assetId, expectedUrl) in expectedUrls)
            Assert.Equal(expectedUrl, f.Store.Items<MediaAsset>().Single(x => x.Id == assetId).Url);
    }

    private sealed class CapturingBoundaryImageProvider : IImageGenerationProvider
    {
        public List<string> Payloads { get; } = [];

        public Task<GeneratedMedia> GenerateAsync(
            SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Payloads.Add(ProviderMediaContextSerializer.Serialize(specification.MediaContext));
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }
}

public sealed partial class ParentStoryPackageTests
{
    /// <summary>Gói đã giao cho bé 3, manifest có <paramref name="count"/> tranh hợp lệ.</summary>
    private static async Task<(ParentStoryPackage Package, ParentStoryOperation Grant, MediaAsset[] Assets)> DeliveredAssets(Fixture f, int count)
    {
        await DeliveredSession(f, pinned: null);
        var p = f.Store.Items<ParentStoryPackage>().Single();
        var assets = new List<MediaAsset>();
        for (var i = 0; i < count; i++)
            assets.Add(await f.Store.Uow.Object.Repository<MediaAsset>().AddAsync(new()
            {
                StoryVersionId = p.StoryVersionId, ParentStoryPackageId = p.Id, Type = MediaType.Illustration,
                Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, Url = "asset-" + i
            }));
        EditManifest(p, x => x with { MediaAssetIds = assets.Select(a => a.Id).ToArray() });
        return (p, f.Store.Items<ParentStoryOperation>().Single(x => x.Kind == "FamilyConfirmation"), assets.ToArray());
    }

    private static void EditManifest(ParentStoryPackage p, Func<ParentPackageManifest, ParentPackageManifest> edit) =>
        p.ManifestJson = JsonSerializer.Serialize(
            edit(JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)!), ParentPackageContext.Json);

    private static ParentStoryPackageReader Reader(Fixture f) => new(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object));

    private static void ClearCalls<T>(Fixture f) where T : BaseEntity => Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations.Clear();

    private static int Calls<T>(Fixture f, string method) where T : BaseEntity =>
        Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations.Count(x => x.Method.Name == method);

    private static void Damage(MediaAsset asset, string problem)
    {
        if (problem == "deleted") asset.IsDeleted = true;
        if (problem == "not-ready") asset.Status = MediaStatus.Failed;
        if (problem == "not-passed") asset.ValidationStatus = ValidationStatus.Pending;
        if (problem == "no-url") asset.Url = null;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manifest_check_loads_media_in_one_query(bool listening)
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, _) = await DeliveredAssets(f, 5);
        if (listening)
        {
            var interaction = await f.Store.Uow.Object.Repository<ListeningInteraction>().AddAsync(new()
            { StoryVersionId = p.StoryVersionId, ParentStoryPackageId = p.Id, Type = ListeningInteractionType.PicturePrediction, Prompt = "Who?" });
            EditManifest(p, x => x with { ListeningIds = [interaction.Id] });
        }
        ClearCalls<MediaAsset>(f);

        await Reader(f).AuthorizeAsync(3, grant.Id, default);

        Assert.Equal(1, Calls<MediaAsset>(f, "FindAsync"));
        Assert.Equal(0, Calls<MediaAsset>(f, "FirstOrDefaultAsync"));
    }

    [Fact]
    public async Task Manifest_check_without_media_does_not_query_media()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, _) = await DeliveredAssets(f, 0);
        ClearCalls<MediaAsset>(f);

        await Reader(f).AuthorizeAsync(3, grant.Id, default);

        Assert.Equal(0, Calls<MediaAsset>(f, "FindAsync") + Calls<MediaAsset>(f, "FirstOrDefaultAsync"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("deleted")]
    [InlineData("not-ready")]
    [InlineData("not-passed")]
    [InlineData("no-url")]
    public async Task Manifest_check_rejects_unusable_media(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 3);
        if (problem == "missing") f.Store.Items<MediaAsset>().Remove(assets[^1]);
        else Damage(assets[^1], problem);

        var error = await Assert.ThrowsAsync<ConflictException>(() => Reader(f).AuthorizeAsync(3, grant.Id, default));
        Assert.Equal("PACKAGE_MEDIA_UNAVAILABLE", error.Message);
    }

    [Fact]
    public async Task Manifest_check_rejects_foreign_learning_media()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 2);
        assets[^1].ParentStoryPackageId = 999; assets[^1].Type = MediaType.VocabularyAudio;

        var error = await Assert.ThrowsAsync<ConflictException>(() => Reader(f).AuthorizeAsync(3, grant.Id, default));
        Assert.Equal("PACKAGE_MANIFEST_INVALID", error.Message);
    }

    [Fact]
    public async Task Manifest_check_accepts_repeated_ids()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, assets) = await DeliveredAssets(f, 1);
        EditManifest(p, x => x with { MediaAssetIds = [assets[0].Id, assets[0].Id] });

        Assert.Equal(p.Id, (await Reader(f).AuthorizeAsync(3, grant.Id, default)).Package.Id);
    }

    private static Mock<IMediaStorage> AssetStorage(Action? whileReading = null)
    {
        var storage = new Mock<IMediaStorage>();
        storage.Setup(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => whileReading?.Invoke())
            .ReturnsAsync(new GeneratedMedia([1, 2, 3], "image/png"));
        return storage;
    }

    private static void VerifyReads(Mock<IMediaStorage> storage, Times times) =>
        storage.Verify(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), times);

    private static ChildPackageAssetsController AssetController(Fixture f, Mock<IMediaStorage> storage, int childId = 3) =>
        new(Reader(f), storage.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, childId.ToString())], "test"))
                }
            }
        };

    [Fact]
    public async Task Asset_download_returns_the_file()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 3);
        var storage = AssetStorage();

        var file = Assert.IsType<FileContentResult>(await AssetController(f, storage).Get(grant.Id, assets[0].Id, default));

        Assert.Equal(new byte[] { 1, 2, 3 }, file.FileContents);
        Assert.Equal("image/png", file.ContentType);
        Assert.True(file.EnableRangeProcessing);
        storage.Verify(x => x.ReadAsync(assets[0].Url!, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Asset_download_does_not_load_the_rest_of_the_package()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 5);
        ClearCalls<MediaAsset>(f);

        await AssetController(f, AssetStorage()).Get(grant.Id, assets[0].Id, default);

        Assert.Equal(0, Calls<MediaAsset>(f, "FindAsync"));
        Assert.Equal(2, Calls<MediaAsset>(f, "FirstOrDefaultAsync")); // once before and once after reading storage
    }

    [Fact]
    public async Task Asset_download_survives_another_broken_asset()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 2);
        Damage(assets[1], "not-ready");

        Assert.IsType<FileContentResult>(await AssetController(f, AssetStorage()).Get(grant.Id, assets[0].Id, default));
        var error = await Assert.ThrowsAsync<ConflictException>(() => Reader(f).AuthorizeAsync(3, grant.Id, default));
        Assert.Equal("PACKAGE_MEDIA_UNAVAILABLE", error.Message);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("not-ready")]
    [InlineData("not-passed")]
    [InlineData("no-url")]
    public async Task Asset_download_rejects_an_unusable_file(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 2);
        Damage(assets[0], problem);
        var storage = AssetStorage();

        var error = await Assert.ThrowsAsync<ConflictException>(() => AssetController(f, storage).Get(grant.Id, assets[0].Id, default));
        Assert.Equal("PACKAGE_MEDIA_UNAVAILABLE", error.Message);
        VerifyReads(storage, Times.Never());
    }

    [Theory]
    [InlineData("outside-manifest")]
    [InlineData("other-child")]
    [InlineData("revoked")]
    public async Task Asset_download_hides_files_outside_the_grant(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, assets) = await DeliveredAssets(f, 2);
        if (problem == "outside-manifest") EditManifest(p, x => x with { MediaAssetIds = [assets[1].Id] });
        if (problem == "revoked") grant.RevokedAt = DateTime.UtcNow;
        var storage = AssetStorage();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            AssetController(f, storage, problem == "other-child" ? 4 : 3).Get(grant.Id, assets[0].Id, default));
        VerifyReads(storage, Times.Never());
    }

    [Theory]
    [InlineData("null-media")]
    [InlineData("broken-json")]
    public async Task Asset_download_rejects_an_invalid_manifest(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, assets) = await DeliveredAssets(f, 1);
        if (problem == "null-media") EditManifest(p, x => x with { MediaAssetIds = null! });
        else p.ManifestJson = "{";
        var storage = AssetStorage();

        var error = await Assert.ThrowsAsync<ConflictException>(() => AssetController(f, storage).Get(grant.Id, assets[0].Id, default));
        Assert.Equal("PACKAGE_MANIFEST_INVALID", error.Message);
        VerifyReads(storage, Times.Never());
    }

    [Fact]
    public async Task Asset_download_rejects_a_moderator_block()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, assets) = await DeliveredAssets(f, 1);
        f.Store.Items<ModerationItem>().Add(new() { Id = 900, StoryId = p.StoryId, StoryVersionId = p.StoryVersionId,
            ItemType = ModerationItemType.GrayZoneStory, Status = ModerationItemStatus.Blocked });
        var storage = AssetStorage();

        var error = await Assert.ThrowsAsync<ConflictException>(() => AssetController(f, storage).Get(grant.Id, assets[0].Id, default));
        Assert.Equal("SAFETY_MODERATION_REQUIRED", error.Message);
        VerifyReads(storage, Times.Never());
    }

    [Theory]
    [InlineData("revoked", typeof(NotFoundException))]
    [InlineData("policy", typeof(ConflictException))]
    [InlineData("stale", typeof(NotFoundException))]
    public async Task Asset_download_rechecks_after_reading_storage(string change, Type expected)
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, assets) = await DeliveredAssets(f, 1);
        var storage = AssetStorage(() =>
        {
            if (change == "revoked") grant.RevokedAt = DateTime.UtcNow;
            if (change == "policy") f.Store.Items<SafetyPolicy>().Single(x => x.ChildProfileId == 3).MaxStoryLength = 10;
            if (change == "stale") p.Status = "Stale";
        });

        var error = await Assert.ThrowsAsync(expected, () => AssetController(f, storage).Get(grant.Id, assets[0].Id, default));
        if (change == "policy") Assert.Equal("CHILD_CONTEXT_CHANGED", error.Message);
        VerifyReads(storage, Times.Once());
    }

    private static ChildReadingService FamilyReading(Fixture f) => new(f.Store.Uow.Object, Mock.Of<IChildRoadmapEligibility>(),
        Mock.Of<IChildRoadmapProgressRecorder>(), Mock.Of<IChildRewardService>());

    [Fact]
    public async Task Family_content_checks_the_package_once()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _, _) = await DeliveredAssets(f, 2);
        ClearCalls<ParentStoryPackage>(f);

        var content = await FamilyReading(f).GetContentAsync(3, 100);

        Assert.Equal(100, content.SessionId);
        Assert.Equal(f.StoryId, content.StoryId);
        Assert.Equal(f.Store.Items<StoryScene>().Count(x => x.StoryVersionId == p.StoryVersionId && !x.IsDeleted), content.Scenes.Count);
        Assert.Equal(1, Calls<ParentStoryPackage>(f, "FirstOrDefaultAsync"));
    }

    [Fact]
    public async Task Revoked_family_story_stops_content_and_signal()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, _) = await DeliveredAssets(f, 1);
        grant.RevokedAt = DateTime.UtcNow;

        await Assert.ThrowsAsync<NotFoundException>(() => FamilyReading(f).GetContentAsync(3, 100));
        await Assert.ThrowsAsync<NotFoundException>(() => FamilyReading(f).GetSignalAsync(3, 100));
    }
}
