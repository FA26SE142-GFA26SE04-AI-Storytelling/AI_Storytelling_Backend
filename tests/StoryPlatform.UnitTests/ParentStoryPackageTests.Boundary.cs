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

    /// <summary>Kho có cả ảnh gốc (PNG) và bản nhẹ (WebP) của tranh đầu tiên.</summary>
    private static Mock<IMediaStorage> PreviewStorage(MediaAsset asset, Action? whileReadingPreview = null)
    {
        asset.PreviewUrl = asset.Url + ".preview.webp";
        var storage = AssetStorage();
        storage.Setup(x => x.ReadAsync(asset.PreviewUrl, It.IsAny<CancellationToken>()))
            .Callback(() => whileReadingPreview?.Invoke())
            .ReturnsAsync(new GeneratedMedia([7, 8], "image/webp"));
        return storage;
    }

    [Fact]
    public async Task Asset_download_prefers_the_preview()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 1);
        var storage = PreviewStorage(assets[0]);

        var file = Assert.IsType<FileContentResult>(await AssetController(f, storage).Get(grant.Id, assets[0].Id, default));

        Assert.Equal("image/webp", file.ContentType);
        Assert.Equal(new byte[] { 7, 8 }, file.FileContents);
        VerifyReads(storage, Times.Once());
    }

    [Fact]
    public async Task Asset_download_uses_the_audio_preview()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 1);
        (assets[0].Type, assets[0].Url, assets[0].PreviewUrl) = (MediaType.TtsAudio, "voice.wav", "voice.wav.preview.mp3");
        var storage = AssetStorage();
        storage.Setup(x => x.ReadAsync("voice.wav.preview.mp3", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([5, 6], "audio/mpeg"));

        var file = Assert.IsType<FileContentResult>(await AssetController(f, storage).Get(grant.Id, assets[0].Id, default));

        Assert.Equal("audio/mpeg", file.ContentType);
        Assert.True(file.EnableRangeProcessing);
        VerifyReads(storage, Times.Once());
    }

    [Fact]
    public async Task Asset_download_falls_back_to_the_original()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 1);
        var storage = PreviewStorage(assets[0], () => throw new IOException("missing"));

        var file = Assert.IsType<FileContentResult>(await AssetController(f, storage).Get(grant.Id, assets[0].Id, default));

        Assert.Equal("image/png", file.ContentType);
        VerifyReads(storage, Times.Exactly(2));
    }

    [Fact]
    public async Task Cancelled_download_does_not_read_the_original()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 1);
        using var request = new CancellationTokenSource();
        var storage = PreviewStorage(assets[0], () => { request.Cancel(); throw new OperationCanceledException(request.Token); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AssetController(f, storage).Get(grant.Id, assets[0].Id, request.Token));
        VerifyReads(storage, Times.Once());
    }

    [Fact]
    public async Task Preview_download_is_refused_when_access_is_revoked_while_reading()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, assets) = await DeliveredAssets(f, 1);
        var storage = PreviewStorage(assets[0], () => grant.RevokedAt = DateTime.UtcNow);

        await Assert.ThrowsAsync<NotFoundException>(() => AssetController(f, storage).Get(grant.Id, assets[0].Id, default));
        VerifyReads(storage, Times.Once());
    }

    [Fact]
    public async Task Parent_preview_keeps_the_original()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _, assets) = await DeliveredAssets(f, 1);
        var storage = PreviewStorage(assets[0]);
        var controller = new ParentPackageAssetsController(f.Packages, f.Store.Uow.Object, storage.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "test"))
                }
            }
        };

        var file = Assert.IsType<FileContentResult>(await controller.Get(f.StoryId, p.Id, assets[0].Id, default));

        Assert.Equal("image/png", file.ContentType);
        storage.Verify(x => x.ReadAsync(assets[0].PreviewUrl!, It.IsAny<CancellationToken>()), Times.Never);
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

    // ---- Many packages at once: family library, notebook and the reading signal ----

    private static T CopyRow<T>(T row) where T : BaseEntity => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(row))!;

    /// <summary>Delivers <paramref name="count"/> valid family stories to child 3; each has its own story, version, package, grant and two pictures.</summary>
    private static async Task<ParentStoryOperation[]> DeliverCopies(Fixture f, int count)
    {
        var (package, grant, _) = await DeliveredAssets(f, 2);
        var story = f.Store.Items<Story>().Single(x => x.Id == package.StoryId);
        var version = f.Store.Items<StoryVersion>().Single(x => x.Id == package.StoryVersionId);
        var grants = new List<ParentStoryOperation> { grant };
        for (var i = 1; i < count; i++)
        {
            var newStory = CopyRow(story); newStory.CreateOperationId = "copy-" + i;
            await f.Store.Uow.Object.Repository<Story>().AddAsync(newStory);
            var newVersion = CopyRow(version); newVersion.StoryId = newStory.Id; newVersion.Title = "Story copy " + i;
            await f.Store.Uow.Object.Repository<StoryVersion>().AddAsync(newVersion);
            var newPackage = CopyRow(package); newPackage.StoryId = newStory.Id; newPackage.StoryVersionId = newVersion.Id;
            newPackage.SourceFingerprint = ParentPackageContext.Source(newStory, newVersion);
            await f.Store.Uow.Object.Repository<ParentStoryPackage>().AddAsync(newPackage);
            grants.Add(await AddGrant(f, grant, newPackage));
            await AddPictures(f, newPackage);
        }
        foreach (var x in grants) await Reader(f).AuthorizeAsync(3, x.Id, default);
        return grants.ToArray();
    }

    private static async Task<ParentStoryOperation> AddGrant(Fixture f, ParentStoryOperation source, ParentStoryPackage package)
    {
        var grant = CopyRow(source);
        grant.StoryId = package.StoryId; grant.StoryVersionId = package.StoryVersionId; grant.ParentStoryPackageId = package.Id;
        await f.Store.Uow.Object.Repository<ParentStoryOperation>().AddAsync(grant);
        var receipt = JsonSerializer.Deserialize<ParentFamilyConfirmationDto>(source.ResultJson, ParentPackageContext.Json)!;
        grant.ResultJson = JsonSerializer.Serialize(receipt with
            { ConfirmationId = grant.Id, StoryId = package.StoryId, StoryVersionId = package.StoryVersionId }, ParentPackageContext.Json);
        return grant;
    }

    private static async Task AddPictures(Fixture f, ParentStoryPackage package)
    {
        var ids = new List<int>();
        for (var i = 0; i < 2; i++)
            ids.Add((await f.Store.Uow.Object.Repository<MediaAsset>().AddAsync(new()
            {
                StoryVersionId = package.StoryVersionId, ParentStoryPackageId = package.Id, Type = MediaType.Illustration,
                Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, Url = $"picture-{package.Id}-{i}"
            })).Id);
        EditManifest(package, x => x with { MediaAssetIds = ids.ToArray() });
    }

    private static readonly string[] ReadMethods = ["FindAsync", "FirstOrDefaultAsync", "GetByIdAsync", "CountAsync", "ExistsAsync"];

    private static Dictionary<string, IInvocationList> PackageRepositories(Fixture f)
    {
        IInvocationList Of<T>() where T : BaseEntity => Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations;
        return new()
        {
            [nameof(ParentStoryOperation)] = Of<ParentStoryOperation>(), [nameof(ParentStoryPackage)] = Of<ParentStoryPackage>(),
            [nameof(Story)] = Of<Story>(), [nameof(StoryVersion)] = Of<StoryVersion>(), [nameof(UserAccount)] = Of<UserAccount>(),
            [nameof(ChildProfile)] = Of<ChildProfile>(), [nameof(SafetyPolicy)] = Of<SafetyPolicy>(), [nameof(LearningProfile)] = Of<LearningProfile>(),
            [nameof(SafetyPolicyCategory)] = Of<SafetyPolicyCategory>(), [nameof(ContentCategory)] = Of<ContentCategory>(),
            [nameof(ModerationItem)] = Of<ModerationItem>(), [nameof(StoryVocabulary)] = Of<StoryVocabulary>(), [nameof(QuizItem)] = Of<QuizItem>(),
            [nameof(ListeningInteraction)] = Of<ListeningInteraction>(), [nameof(ListeningInteractionOption)] = Of<ListeningInteractionOption>(),
            [nameof(MediaAsset)] = Of<MediaAsset>(), [nameof(StoryScene)] = Of<StoryScene>(), [nameof(StorySegment)] = Of<StorySegment>()
        };
    }

    private static int Reads(IInvocationList calls) => calls.Count(x => ReadMethods.Contains(x.Method.Name));
    private static int PackageReads(Fixture f) => PackageRepositories(f).Values.Sum(Reads);
    private static void ClearPackageReads(Fixture f) { foreach (var calls in PackageRepositories(f).Values) calls.Clear(); }

    private static async Task Break(Fixture f, ParentStoryOperation grant, string problem)
    {
        var package = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == grant.ParentStoryPackageId);
        var version = f.Store.Items<StoryVersion>().Single(x => x.Id == package.StoryVersionId);
        switch (problem)
        {
            case "none": break;
            case "revoked": grant.RevokedAt = DateTime.UtcNow; break;
            case "other-child": grant.ChildProfileId = 4; break;
            case "not-confirmed": package.Status = "Review"; break;
            case "source-changed": version.Content += " Changed."; break;
            case "context-changed": f.Store.Items<SafetyPolicy>().Single(x => x.ChildProfileId == 3).MaxStoryLength--; break;
            case "parent-locked": f.Store.Items<UserAccount>().Single(x => x.Id == package.CreatedByUserId).LockedUntil = DateTime.UtcNow.AddDays(1); break;
            case "moderator-block":
                await f.Store.Uow.Object.Repository<ModerationItem>().AddAsync(new()
                {
                    StoryId = package.StoryId, StoryVersionId = package.StoryVersionId,
                    ItemType = ModerationItemType.GrayZoneStory, Status = ModerationItemStatus.Blocked
                });
                break;
            case "hard-block": version.Moderation.ModerationZone = ModerationZone.HardBlock; break;
            case "media-broken": f.Store.Items<MediaAsset>().First(x => x.ParentStoryPackageId == package.Id).Status = MediaStatus.Failed; break;
            case "vocabulary-missing": EditManifest(package, x => x with { VocabularyIds = [999999] }); break;
            case "listening-incomplete":
                var interaction = await f.Store.Uow.Object.Repository<ListeningInteraction>().AddAsync(new()
                {
                    StoryVersionId = package.StoryVersionId, ParentStoryPackageId = package.Id, TargetAge = 6,
                    Type = ListeningInteractionType.PicturePrediction, Prompt = "Who?"
                });
                EditManifest(package, x => x with { ListeningIds = [interaction.Id] });
                break;
            case "manifest-json": package.ManifestJson = "{"; break;
            default: throw new ArgumentOutOfRangeException(nameof(problem), problem, null);
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("revoked")]
    [InlineData("other-child")]
    [InlineData("not-confirmed")]
    [InlineData("source-changed")]
    [InlineData("context-changed")]
    [InlineData("moderator-block")]
    [InlineData("hard-block")]
    [InlineData("media-broken")]
    [InlineData("vocabulary-missing")]
    [InlineData("listening-incomplete")]
    [InlineData("manifest-json")]
    public async Task Many_packages_match_the_single_check(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var grants = await DeliverCopies(f, 3);
        await Break(f, grants[1], problem);

        var actual = await Reader(f).AuthorizeManyAsync(3, grants.Select(x => x.Id).ToArray(), default);

        Assert.Equal(3, actual.Count);
        for (var i = 0; i < grants.Length; i++)
        {
            var expected = await Record.ExceptionAsync(() => Reader(f).AuthorizeAsync(3, grants[i].Id, default));
            Assert.Equal(problem != "none" && (i == 1 || problem == "context-changed"), expected is not null);
            var access = actual[grants[i].Id];
            Assert.Equal(expected?.GetType(), access.Failure?.GetType());
            Assert.Equal(expected?.Message, access.Failure?.Message);
            Assert.Equal(expected is null, access.Allowed);
            if (!access.Allowed) continue;
            Assert.Equal(grants[i].ParentStoryPackageId, access.Package!.Id);
            Assert.Equal(grants[i].StoryVersionId, access.Version!.Id);
            Assert.Equal(2, access.Media.Count);
        }
    }

    [Fact]
    public async Task Many_packages_use_a_fixed_number_of_reads()
    {
        var f = new Fixture(); await f.Initialize();
        var grants = await DeliverCopies(f, 10);
        ClearPackageReads(f);
        await Reader(f).AuthorizeManyAsync(3, [grants[0].Id], default);
        var one = PackageReads(f);
        ClearPackageReads(f);

        var all = await Reader(f).AuthorizeManyAsync(3, grants.Select(x => x.Id).ToArray(), default);

        Assert.All(all.Values, x => Assert.True(x.Allowed));
        Assert.Equal(one, PackageReads(f));
        Assert.All(PackageRepositories(f), x => Assert.InRange(Reads(x.Value), 0, x.Key == nameof(ChildProfile) ? 2 : 1));
    }

    [Fact]
    public async Task Many_packages_with_no_ids_read_nothing()
    {
        var f = new Fixture(); await f.Initialize();
        ClearPackageReads(f);

        Assert.Empty(await Reader(f).AuthorizeManyAsync(3, [], default));

        Assert.Equal(0, PackageReads(f));
    }

    [Fact]
    public async Task Many_packages_report_unknown_grants()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, _) = await DeliveredAssets(f, 1);

        var result = await Reader(f).AuthorizeManyAsync(3, [grant.Id, 999999], default);

        Assert.True(result[grant.Id].Allowed);
        Assert.False(result[999999].Allowed);
        Assert.IsType<NotFoundException>(result[999999].Failure);
    }

    [Fact]
    public async Task Many_packages_isolate_a_locked_parent()
    {
        var f = new Fixture(); await f.Initialize();
        var grants = await DeliverCopies(f, 3);
        f.Store.Items<UserAccount>().Single(x => x.Id == 2).LockedUntil = DateTime.UtcNow.AddDays(1);
        f.Store.Items<ParentStoryPackage>().Single(x => x.Id == grants[1].ParentStoryPackageId).CreatedByUserId = 2;
        f.Store.Items<Story>().Single(x => x.Id == grants[1].StoryId).AuthorUserId = 2;
        grants[1].ActorUserId = 2;

        var result = await Reader(f).AuthorizeManyAsync(3, grants.Select(x => x.Id).ToArray(), default);

        Assert.True(result[grants[0].Id].Allowed);
        Assert.IsType<ForbiddenException>(result[grants[1].Id].Failure);
        Assert.True(result[grants[2].Id].Allowed);
    }

    [Fact]
    public async Task Many_packages_do_not_swallow_cancellation()
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, _) = await DeliveredAssets(f, 1);
        Mock.Get(f.Store.Uow.Object.Repository<ParentStoryPackage>())
            .Setup(x => x.FindAsync(It.IsAny<System.Linq.Expressions.Expression<Func<ParentStoryPackage, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => Reader(f).AuthorizeManyAsync(3, [grant.Id], default));
    }

    [Fact]
    public async Task Family_library_uses_a_fixed_number_of_reads()
    {
        async Task<int> Measure(int stories)
        {
            var f = new Fixture(); await f.Initialize();
            await DeliverCopies(f, stories);
            ClearPackageReads(f);
            Assert.Equal(stories, (await f.Store.Service.ChildLibraryAsync(3, default)).Count);
            return PackageReads(f);
        }

        Assert.Equal(await Measure(1), await Measure(10));
    }

    [Theory]
    [InlineData("media-broken")]
    [InlineData("moderator-block")]
    [InlineData("manifest-json")]
    public async Task Family_library_hides_only_the_broken_story(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var grants = await DeliverCopies(f, 3);
        await Break(f, grants[1], problem);

        var library = await f.Store.Service.ChildLibraryAsync(3, default);

        Assert.Equal([grants[2].StoryId, grants[0].StoryId], library.Select(x => x.StoryId));
    }

    [Fact]
    public async Task Family_library_falls_back_to_an_older_grant()
    {
        var f = new Fixture(); await f.Initialize();
        var (package, older, _) = await DeliveredAssets(f, 2);
        var newerPackage = CopyRow(package);
        await f.Store.Uow.Object.Repository<ParentStoryPackage>().AddAsync(newerPackage);
        await AddPictures(f, newerPackage);
        var newer = await AddGrant(f, older, newerPackage);
        Assert.Equal(newer.Id, Assert.Single(await f.Store.Service.ChildLibraryAsync(3, default)).ConfirmationId);
        await Break(f, newer, "media-broken");

        Assert.Equal(older.Id, Assert.Single(await f.Store.Service.ChildLibraryAsync(3, default)).ConfirmationId);
    }

    [Fact]
    public async Task Family_library_mixes_legacy_and_package_grants()
    {
        var f = new Fixture(); await f.Initialize();
        var grants = await DeliverCopies(f, 2);
        var legacy = await DeliverLegacyStory(f);

        var library = await f.Store.Service.ChildLibraryAsync(3, default);

        Assert.Equal([legacy.ConfirmationId, grants[1].Id, grants[0].Id], library.Select(x => x.ConfirmationId));
        Assert.All(library, x => Assert.Equal(f.Store.Items<StoryVersion>().Single(v => v.Id == x.StoryVersionId).Title, x.Title));
    }

    /// <summary>A family story confirmed the old way: one child, no package.</summary>
    private static async Task<ParentFamilyConfirmationDto> DeliverLegacyStory(Fixture f)
    {
        var service = f.Store.Service;
        var draft = await service.CreateParentDraftAsync(1, new() { OperationId = "legacy-create", ChildProfileId = 3, Title = "Old way", Language = "en" }, default);
        var saved = await service.SaveContentAsync(1, draft.Story.StoryId, new()
        {
            OperationId = "legacy-save", RevisionToken = draft.Story.RevisionToken, BaseVersionId = draft.Story.SelectedVersionId,
            Title = "Old way", Content = Body
        }, default);
        var story = saved.Story; var id = story.StoryId; var version = saved.Version.VersionId;
        var check = await service.CheckAsync(1, id, new() { OperationId = "legacy-check", RevisionToken = story.RevisionToken, BaseVersionId = version }, default);
        var content = await service.ConfirmContentAsync(1, id, new()
            { OperationId = "legacy-content", RevisionToken = story.RevisionToken, BaseVersionId = version, CheckId = check.CheckId, Checklist = new(true, true, true, true) }, default);
        var prepared = await service.PrepareAsync(1, id, new()
            { OperationId = "legacy-prepare", RevisionToken = story.RevisionToken, BaseVersionId = version, ContentConfirmationId = content.ConfirmationId }, default);
        return await service.ConfirmFamilyAsync(1, id, new()
            { OperationId = "legacy-family", RevisionToken = story.RevisionToken, BaseVersionId = version, PreparationId = prepared.PreparationId }, default);
    }

    private static ChildNotebookService Notebook(Fixture f) => new(f.Store.Uow.Object, Mock.Of<IChildRewardService>());

    private static ParentStoryPackage PackageOf(Fixture f, ParentStoryOperation grant) =>
        f.Store.Items<ParentStoryPackage>().Single(x => x.Id == grant.ParentStoryPackageId);

    /// <summary>Adds a word to child 3's notebook; with a package it is also pinned in the manifest.</summary>
    private static async Task<StoryVocabulary> AddWord(Fixture f, ParentStoryPackage? p, int versionId, string term, bool audio = false)
    {
        var uow = f.Store.Uow.Object;
        var word = await uow.Repository<StoryVocabulary>().AddAsync(new()
            { StoryVersionId = versionId, ParentStoryPackageId = p?.Id, Term = term, Definition = "Meaning of " + term });
        await uow.Repository<VocabularyNotebookEntry>().AddAsync(new() { ChildProfileId = 3, StoryVocabularyId = word.Id, CollectedAt = DateTime.UtcNow });
        if (p is null) return word;
        EditManifest(p, x => x with { VocabularyIds = [.. x.VocabularyIds, word.Id] });
        if (!audio) return word;
        var asset = await uow.Repository<MediaAsset>().AddAsync(new()
        {
            StoryVersionId = versionId, ParentStoryPackageId = p.Id, StoryVocabularyId = word.Id, Type = MediaType.VocabularyAudio,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, Url = "word-audio"
        });
        EditManifest(p, x => x with { MediaAssetIds = [.. x.MediaAssetIds, asset.Id] });
        return word;
    }

    [Fact]
    public async Task Notebook_uses_a_fixed_number_of_package_reads()
    {
        async Task<int> Measure(int words, int packages)
        {
            var f = new Fixture(); await f.Initialize();
            var grants = await DeliverCopies(f, 3);
            for (var i = 0; i < words; i++)
            {
                var p = PackageOf(f, grants[i % packages]);
                await AddWord(f, p, p.StoryVersionId, "word" + i);
            }
            ClearPackageReads(f);
            Assert.Equal(words, (await Notebook(f).ListAsync(3)).Count);
            return PackageReads(f);
        }

        var one = await Measure(1, 1);
        Assert.Equal(one, await Measure(30, 1));
        Assert.Equal(one, await Measure(30, 3));
    }

    [Fact]
    public async Task Notebook_hides_only_words_of_a_revoked_package()
    {
        var f = new Fixture(); await f.Initialize();
        var grants = await DeliverCopies(f, 2);
        foreach (var grant in grants) await AddWord(f, PackageOf(f, grant), grant.StoryVersionId!.Value, "package" + grant.Id);
        await AddWord(f, null, grants[0].StoryVersionId!.Value, "plain");
        grants[0].RevokedAt = DateTime.UtcNow;

        var words = await Notebook(f).ListAsync(3);

        Assert.Equal(new[] { "package" + grants[1].Id, "plain" }.Order(), words.Select(x => x.Term).Order());
    }

    [Fact]
    public async Task Notebook_hides_a_word_missing_from_the_manifest()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _, _) = await DeliveredAssets(f, 1);
        var kept = await AddWord(f, p, p.StoryVersionId, "kept");
        var dropped = await AddWord(f, p, p.StoryVersionId, "dropped");
        EditManifest(p, x => x with { VocabularyIds = [kept.Id] });

        Assert.Equal(kept.Id, Assert.Single(await Notebook(f).ListAsync(3)).VocabularyId);
        Assert.NotEqual(kept.Id, dropped.Id);
    }

    [Fact]
    public async Task Notebook_keeps_a_word_without_audio()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, _) = await DeliveredAssets(f, 1);
        var silent = await AddWord(f, p, p.StoryVersionId, "silent");
        var spoken = await AddWord(f, p, p.StoryVersionId, "spoken", audio: true);
        var audio = f.Store.Items<MediaAsset>().Single(x => x.StoryVocabularyId == spoken.Id);

        var words = (await Notebook(f).ListAsync(3)).ToDictionary(x => x.VocabularyId);

        Assert.Null(words[silent.Id].AudioUrl);
        Assert.Equal($"/api/v1/child/manual-stories/{grant.Id}/assets/{audio.Id}", words[spoken.Id].AudioUrl);
    }

    [Fact]
    public async Task Notebook_ignores_another_childs_grant()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, grant, _) = await DeliveredAssets(f, 1);
        await AddWord(f, p, p.StoryVersionId, "foreign");
        grant.ChildProfileId = 4;

        Assert.Empty(await Notebook(f).ListAsync(3));
    }

    [Fact]
    public async Task Notebook_without_package_words_does_not_check_packages()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _, _) = await DeliveredAssets(f, 1);
        await AddWord(f, null, p.StoryVersionId, "plain");
        ClearPackageReads(f);

        Assert.Single(await Notebook(f).ListAsync(3));

        var calls = PackageRepositories(f);
        Assert.Equal(0, Reads(calls[nameof(ParentStoryOperation)]));
        Assert.Equal(0, Reads(calls[nameof(ParentStoryPackage)]));
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("context-changed")]
    [InlineData("moderator-block")]
    [InlineData("hard-block")]
    [InlineData("not-confirmed")]
    [InlineData("media-broken")]
    [InlineData("parent-locked")]
    [InlineData("session-version")]
    public async Task Signal_stops_reading(string problem)
    {
        var f = new Fixture(); await f.Initialize();
        var (_, grant, _) = await DeliveredAssets(f, 2);
        Assert.False((await FamilyReading(f).GetSignalAsync(3, 100)).ShouldExit);
        if (problem == "session-version") f.Store.Items<ReadingSession>().Single(x => x.Id == 100).StoryVersionId = 999999;
        else await Break(f, grant, problem);

        var expected = await Record.ExceptionAsync(() => FamilyReading(f).GetContentAsync(3, 100));
        var actual = await Record.ExceptionAsync(() => FamilyReading(f).GetSignalAsync(3, 100));

        Assert.NotNull(expected);
        Assert.Equal(expected.GetType(), actual?.GetType());
        Assert.Equal(expected.Message, actual?.Message);
        if (problem == "session-version") Assert.IsType<ForbiddenException>(actual);
    }

    [Fact]
    public async Task Signal_does_not_load_learning_content()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _, _) = await DeliveredAssets(f, 3);
        await AddWord(f, p, p.StoryVersionId, "word");
        ClearPackageReads(f);

        await FamilyReading(f).GetSignalAsync(3, 100);

        var calls = PackageRepositories(f);
        string[] learning = [nameof(StoryVocabulary), nameof(QuizItem), nameof(ListeningInteraction), nameof(ListeningInteractionOption), nameof(StoryScene), nameof(StorySegment)];
        Assert.All(learning, x => Assert.Equal(0, Reads(calls[x])));
        Assert.Equal(1, Reads(calls[nameof(MediaAsset)]));
    }

    [Fact]
    public async Task Signal_keeps_reading_when_a_word_is_missing()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _, _) = await DeliveredAssets(f, 1);
        (await AddWord(f, p, p.StoryVersionId, "word")).IsDeleted = true;

        Assert.False((await FamilyReading(f).GetSignalAsync(3, 100)).ShouldExit);
        var error = await Assert.ThrowsAsync<ConflictException>(() => FamilyReading(f).GetContentAsync(3, 100));
        Assert.Equal("PACKAGE_MANIFEST_INVALID", error.Message);
    }
}
