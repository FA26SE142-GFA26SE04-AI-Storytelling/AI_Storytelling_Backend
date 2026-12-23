using System.Text.Json;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class ParentStoryPackageTests
{
    // Seed the durable handoff to the media worker; these tests exercise the consumer, not learning providers.
    private static async Task<(ParentStoryPackage Package, StoryGenerationJob Job)> QueueMedia(
        Fixture f, ParentPackageComponents components, int child = 3)
    {
        var created = await f.Packages.CreateAsync(1, f.StoryId, f.Create("media-child-" + child, child) with
        { Recipients = [new ParentPackageRecipient(child, components)] }, default);
        Assert.True(await f.Worker.ProcessNextAsync(default));
        var p = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == created[0].PackageId);
        p.Status = "Generating";
        await f.Store.Uow.Object.Repository<StoryGenerationJob>().AddAsync(new()
        {
            StoryId = f.StoryId, StoryVersionId = p.StoryVersionId, ParentStoryPackageId = p.Id,
            Operation = GenerationJobOperation.BuildParentPackage, Status = GenerationJobStatus.Completed
        });
        var job = await f.Store.Uow.Object.Repository<StoryGenerationJob>().AddAsync(new()
        {
            StoryId = f.StoryId, StoryVersionId = p.StoryVersionId, ParentStoryPackageId = p.Id,
            RequestedByUserId = 1, Operation = GenerationJobOperation.GenerateMediaPackage,
            Status = GenerationJobStatus.Pending, MediaPackageRevision = p.Revision, MaxAttempts = 3
        });
        return (p, job);
    }

    private static MediaAsset AddMedia(Fixture f, ParentStoryPackage p, MediaStatus status = MediaStatus.Queued, string? url = null)
    {
        var asset = new MediaAsset
        {
            Id = f.Store.Items<MediaAsset>().Select(x => x.Id).DefaultIfEmpty().Max() + 1, ParentStoryPackageId = p.Id,
            StoryVersionId = p.StoryVersionId, Type = MediaType.Illustration, Status = status, Url = url,
            ValidationStatus = status == MediaStatus.Ready ? ValidationStatus.Passed : ValidationStatus.Pending
        };
        f.Store.Items<MediaAsset>().Add(asset);
        return asset;
    }

    private static ParentStoryPackage AddPackage(Fixture f, int id, ParentPackageComponents components, int actor = 1)
    {
        var p = new ParentStoryPackage
        {
            Id = id, StoryId = f.StoryId, StoryVersionId = f.Saved.Version.VersionId, ChildProfileId = 3, CreatedByUserId = actor,
            Revision = id, Status = "Generating", ConcurrencyToken = "token-" + id,
            ComponentsJson = JsonSerializer.Serialize(components, ParentPackageContext.Json)
        };
        f.Store.Items<ParentStoryPackage>().Add(p);
        return p;
    }

    private static int PackageListReads(Fixture f)
    {
        int Reads<T>() where T : BaseEntity => Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations.Count;
        return Reads<Story>() + Reads<UserAccount>() + Reads<ParentStoryPackage>() + PackageProgressReads(f);
    }

    private static int PackageProgressReads(Fixture f)
    {
        int Reads<T>() where T : BaseEntity => Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations.Count;
        return Reads<StoryGenerationJob>() + Reads<StoryVocabulary>() + Reads<QuizItem>() + Reads<ListeningInteraction>() + Reads<MediaAsset>();
    }

    private static async Task<string> MediaRevision(Fixture f, ParentStoryPackage p) =>
        (await f.Packages.GetAsync(1, f.StoryId, p.Id, default)).MediaRevision;

    [Fact]
    public async Task Media_revision_is_empty_without_assets()
    {
        var f = new Fixture(); await f.Initialize();
        Assert.Equal("", await MediaRevision(f, AddPackage(f, 1, new(Images: true))));
    }

    [Fact]
    public async Task Media_revision_changes_when_media_is_added_or_changes_state()
    {
        var f = new Fixture(); await f.Initialize();
        var p = AddPackage(f, 1, new(Images: true));
        var seen = new List<string> { await MediaRevision(f, p) };
        var asset = AddMedia(f, p); seen.Add(await MediaRevision(f, p));
        asset.Status = MediaStatus.Processing; seen.Add(await MediaRevision(f, p));
        asset.Status = MediaStatus.Ready; asset.ValidationStatus = ValidationStatus.Passed; seen.Add(await MediaRevision(f, p));
        asset.Url = "stories/1.png"; seen.Add(await MediaRevision(f, p));
        asset.Status = MediaStatus.Failed; seen.Add(await MediaRevision(f, p));
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.All(seen.Skip(1), revision => Assert.Equal(16, revision.Length));
    }

    [Fact]
    public async Task Media_revision_ignores_attempts_timestamps_and_read_order()
    {
        var f = new Fixture(); await f.Initialize();
        var p = AddPackage(f, 1, new(Images: true));
        var asset = AddMedia(f, p, MediaStatus.Ready, "stories/1.png"); AddMedia(f, p, MediaStatus.Processing);
        var before = await MediaRevision(f, p);
        asset.AttemptCount = 2; asset.UpdatedAt = DateTime.UtcNow; f.Store.Items<MediaAsset>().Reverse();
        Assert.Equal(before, await MediaRevision(f, p));
        Assert.NotEqual("", before);
    }

    [Fact]
    public async Task Media_revision_ignores_deleted_replaced_and_other_package_media()
    {
        var f = new Fixture(); await f.Initialize();
        var p = AddPackage(f, 1, new(Images: true)); var other = AddPackage(f, 2, new(Images: true));
        AddMedia(f, p, MediaStatus.Ready, "stories/1.png");
        var before = await MediaRevision(f, p);
        AddMedia(f, p).IsDeleted = true; AddMedia(f, p).IsCurrent = false; AddMedia(f, other);
        Assert.Equal(before, await MediaRevision(f, p));
    }

    [Fact]
    public async Task Preview_and_package_return_the_same_media_revision()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _) = await QueueMedia(f, new(Images: true));
        AddMedia(f, p, MediaStatus.Ready, "stories/1.png");
        var preview = await f.Packages.PreviewAsync(1, f.StoryId, p.Id, default);
        Assert.NotEqual("", preview.Package.MediaRevision);
        Assert.Equal(await MediaRevision(f, p), preview.Package.MediaRevision);
    }

    [Fact]
    public async Task Listing_packages_reads_the_same_number_of_times_for_one_and_five()
    {
        var f = new Fixture(); await f.Initialize();
        AddMedia(f, AddPackage(f, 1, new(Images: true)));
        var start = PackageListReads(f);
        Assert.Single(await f.Packages.ListAsync(1, f.StoryId, default));
        var one = PackageListReads(f) - start;
        for (var id = 2; id <= 5; id++) AddMedia(f, AddPackage(f, id, new(Images: true)));
        start = PackageListReads(f);
        Assert.Equal(5, (await f.Packages.ListAsync(1, f.StoryId, default)).Length);
        Assert.Equal(one, PackageListReads(f) - start);
        Assert.Equal(8, one);
    }

    [Fact]
    public async Task Listed_packages_match_single_reads()
    {
        var f = new Fixture(); await f.Initialize();
        var first = AddPackage(f, 1, new(Vocabulary: true, Quiz: true));
        var second = AddPackage(f, 2, new(Vocabulary: true, Images: true));
        var third = AddPackage(f, 3, new(Listening: true));
        void Job(ParentStoryPackage p, GenerationJobOperation operation, GenerationJobStatus status) => f.Store.Items<StoryGenerationJob>().Add(new()
        { Id = f.Store.Items<StoryGenerationJob>().Count + 100, StoryId = f.StoryId, ParentStoryPackageId = p.Id, Operation = operation, Status = status });
        Job(first, GenerationJobOperation.BuildParentPackage, GenerationJobStatus.Processing);
        Job(second, GenerationJobOperation.GenerateMediaPackage, GenerationJobStatus.Failed);
        Job(third, GenerationJobOperation.BuildParentPackage, GenerationJobStatus.Completed);
        for (var id = 1; id <= 2; id++) f.Store.Items<StoryVocabulary>().Add(new() { Id = id, ParentStoryPackageId = first.Id, Term = "Tom" });
        f.Store.Items<QuizItem>().Add(new() { Id = 1, ParentStoryPackageId = second.Id, Question = "Who?" });
        f.Store.Items<ListeningInteraction>().Add(new() { Id = 1, ParentStoryPackageId = third.Id });
        AddMedia(f, second, MediaStatus.Processing);

        var listed = await f.Packages.ListAsync(1, f.StoryId, default);

        Assert.Equal([3, 2, 1], listed.Select(x => x.PackageId));
        foreach (var item in listed)
            Assert.Equal(JsonSerializer.Serialize(await f.Packages.GetAsync(1, f.StoryId, item.PackageId, default)), JsonSerializer.Serialize(item));
        Assert.Equal([0, 0, 2], listed.Select(x => x.VocabularyCount));
        Assert.Equal([0, 1, 0], listed.Select(x => x.QuizCount));
        Assert.Equal([1, 0, 0], listed.Select(x => x.ListeningCount));
        Assert.Equal(["NotRequested", "NotStarted", "Completed"], listed.Select(x => x.ComponentStatus["vocabulary"]));
        Assert.Equal(["NotRequested", "NotRequested", "Processing"], listed.Select(x => x.ComponentStatus["quiz"]));
        Assert.Equal(["Completed", "NotRequested", "NotRequested"], listed.Select(x => x.ComponentStatus["listening"]));
        Assert.Equal(["NotStarted", "Failed", "NotRequested"], listed.Select(x => x.ComponentStatus["media"]));
        Assert.Equal([true, false, true], listed.Select(x => x.MediaRevision == ""));
    }

    [Fact]
    public async Task Listing_without_packages_skips_progress_reads()
    {
        var f = new Fixture(); await f.Initialize();
        var before = PackageProgressReads(f);
        Assert.Empty(await f.Packages.ListAsync(1, f.StoryId, default));
        Assert.Equal(before, PackageProgressReads(f));
    }

    [Fact]
    public async Task Listing_loads_approved_conversation_once_per_story_version()
    {
        var f = new Fixture(); await f.Initialize();
        var talking = new ParentPackageComponents(Narration: true) { Conversation = true };
        AddPackage(f, 1, new(Narration: true));
        await f.Packages.ListAsync(1, f.StoryId, default);
        f.Storytelling.Verify(x => x.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        AddPackage(f, 2, talking); AddPackage(f, 3, talking);
        f.Storytelling.Setup(x => x.LoadApprovedForVersionAsync(f.StoryId, f.Saved.Version.VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Approved(f.StoryId, f.Saved.Version.VersionId, 1));
        var listed = await f.Packages.ListAsync(1, f.StoryId, default);
        Assert.Equal(["Completed", "Completed", "NotRequested"], listed.Select(x => x.ComponentStatus["conversation"]));
        f.Storytelling.Verify(x => x.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Listing_rejects_other_parents_and_foreign_packages()
    {
        var f = new Fixture(); await f.Initialize();
        AddPackage(f, 1, new());
        f.Store.Items<UserAccount>().Single(x => x.Id == 2).Role = UserRole.User;
        await Assert.ThrowsAsync<NotFoundException>(() => f.Packages.ListAsync(2, f.StoryId, default));
        await Assert.ThrowsAsync<ForbiddenException>(() => f.Packages.ListAsync(9, f.StoryId, default));
        AddPackage(f, 2, new(), actor: 2);
        await Assert.ThrowsAsync<NotFoundException>(() => f.Packages.ListAsync(1, f.StoryId, default));
    }

    private static async Task<ListeningInteraction> AddPicture(Fixture f, ParentStoryPackage p)
    {
        var scene = f.Store.Items<StoryScene>().OrderBy(x => x.SceneIndex).First();
        var interaction = await f.Store.Uow.Object.Repository<ListeningInteraction>().AddAsync(new()
        {
            StoryVersionId = p.StoryVersionId, ParentStoryPackageId = p.Id, Type = ListeningInteractionType.PicturePrediction,
            AnchorOffset = scene.TextRangeEnd, RevealOffset = Body.Length, Prompt = "Who comes next?", WaitFeedback = "Keep listening."
        });
        await f.Store.Uow.Object.Repository<ListeningInteractionOption>().AddAsync(new()
        { ListeningInteractionId = interaction.Id, SortOrder = 1, Text = "The dog", Feedback = "The dog comes.", ImageDescription = "A small dog", IsMatch = true });
        return interaction;
    }

    private static MediaGenerationService MediaWorker(Fixture f, ITtsProvider voice, IImageGenerationProvider? images = null,
        BinaryStorage? storage = null) => MediaGenerationServiceTests.Create(f.Store.Uow.Object, image: images ?? new CountingImage(), tts: voice,
            storage: storage ?? new BinaryStorage(), evaluator: new CountEvaluation(), supervision: new ChildProfileAccessGuard(f.Store.Uow.Object));

    [Fact]
    public async Task Listening_manifest_ignores_history_and_reuses_newest_valid_assets_in_its_own_scope()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _) = await QueueMedia(f, new(Listening: true));
        var interaction = await AddPicture(f, p);
        var options = f.Store.Items<ListeningInteractionOption>().ToArray();
        var originals = new List<MediaAsset>();
        foreach (var part in ListeningAudioParts.For(interaction, options))
            originals.Add(new() { Type = MediaType.ListeningAudio, ListeningInteractionId = interaction.Id,
                ListeningInteractionOptionId = part.OptionId, AudioPartKey = part.PartKey });
        originals.Add(new() { Type = MediaType.ListeningImage, ListeningInteractionId = interaction.Id, ListeningInteractionOptionId = options[0].Id });
        var expected = new List<int>();
        foreach (var template in originals)
        {
            foreach (var state in new[] { MediaStatus.Queued, MediaStatus.Failed, MediaStatus.ManualReview, MediaStatus.Ready, MediaStatus.Ready })
            {
                var asset = JsonSerializer.Deserialize<MediaAsset>(JsonSerializer.Serialize(template))!;
                asset.StoryVersionId = p.StoryVersionId; asset.ParentStoryPackageId = p.Id; asset.Status = state;
                asset.ValidationStatus = state == MediaStatus.Ready ? ValidationStatus.Passed : ValidationStatus.Pending;
                asset.Url = state == MediaStatus.Ready ? "existing-media" : null;
                asset.CompletedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                await f.Store.Uow.Object.Repository<MediaAsset>().AddAsync(asset);
                if (state == MediaStatus.Ready)
                {
                    if (expected.Count > 0 && expected[^1] == asset.Id - 1) expected.RemoveAt(expected.Count - 1);
                    expected.Add(asset.Id);
                }
            }
            // Newer rows in another package, another version, or the legacy scope must not win.
            foreach (var (packageId, versionId) in new (int?, int)[] { (999, p.StoryVersionId), (null, p.StoryVersionId), (p.Id, p.StoryVersionId + 1) })
            {
                var foreign = JsonSerializer.Deserialize<MediaAsset>(JsonSerializer.Serialize(template))!;
                foreign.ParentStoryPackageId = packageId; foreign.StoryVersionId = versionId;
                foreign.Status = MediaStatus.Ready; foreign.ValidationStatus = ValidationStatus.Passed;
                foreign.Url = "foreign-media"; foreign.CompletedAt = DateTime.UtcNow;
                await f.Store.Uow.Object.Repository<MediaAsset>().AddAsync(foreign);
            }
        }
        var snapshot = JsonSerializer.Serialize(f.Store.Items<MediaAsset>());
        var voice = new ConfigurableVoice(); var images = new CountingImage();
        var result = await MediaWorker(f, voice, images).ProcessNextAsync(default);
        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(0, voice.Calls); Assert.Equal(0, images.Calls);
        Assert.Equal(snapshot, JsonSerializer.Serialize(f.Store.Items<MediaAsset>()));
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)!;
        Assert.Equal(expected.Order(), manifest.MediaAssetIds.Order());
        var current = await f.Packages.GetAsync(1, f.StoryId, p.Id, default);
        var confirmed = await f.Packages.ConfirmAsync(1, f.StoryId, p.Id, new() { OperationId = "confirm-listening", PackageToken = current.PackageToken }, default);
        var grant = Assert.Single(await f.Packages.DeliverAsync(1, f.StoryId, f.Grant("deliver-listening", confirmed), default));
        Assert.Equal(p.Id, grant.ParentStoryPackageId);
        var frozen = p.ManifestJson;
        var (second, _) = await QueueMedia(f, new(Listening: true), 4);
        await AddPicture(f, second);
        Assert.True((await MediaWorker(f, voice, images).ProcessNextAsync(default)).Success);
        Assert.True(voice.Calls > 0); Assert.True(images.Calls > 0);
        Assert.Equal(frozen, p.ManifestJson);
        foreach (var asset in f.Store.Items<MediaAsset>().Where(x => expected.Contains(x.Id))) Assert.Equal("existing-media", asset.Url);
        var secondIds = JsonSerializer.Deserialize<ParentPackageManifest>(second.ManifestJson, ParentPackageContext.Json)!.MediaAssetIds;
        Assert.All(secondIds, id => Assert.Equal(second.Id, f.Store.Items<MediaAsset>().Single(x => x.Id == id).ParentStoryPackageId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Listening_retry_keeps_partial_audio_and_images_without_duplicate_rows(bool failImage)
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Listening: true));
        var interaction = await AddPicture(f, p);
        var parts = ListeningAudioParts.For(interaction, f.Store.Items<ListeningInteractionOption>());
        var voice = new ScriptedVoice { FailCall = failImage ? -1 : 2, Failure = new TransientMediaGenerationException("GEMINI_TTS_HTTP_429", retryAfter: TimeSpan.FromSeconds(180)) };
        var images = new ScriptedImage { FailOnce = failImage };
        var media = MediaWorker(f, voice, images);
        var first = await media.ProcessNextAsync(default);
        Assert.False(first.Success); Assert.Equal(GenerationJobStatus.Pending, job.Status);
        var completed = f.Store.Items<MediaAsset>().Where(x => x.Status == MediaStatus.Ready).ToDictionary(x => x.Id, x => x.Url);
        job.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
        var retried = await media.ProcessNextAsync(default);
        Assert.True(retried.Success, retried.ErrorCode);
        Assert.Equal(parts.Count + 1, f.Store.Items<MediaAsset>().Count);
        // Prefetch chạy trước tối đa (cửa sổ - 1 = 3) câu nên khi câu giữa lỗi 429 có thể phải gọi lại các câu chưa kịp lưu.
        Assert.InRange(voice.Calls, parts.Count + (failImage ? 0 : 1), parts.Count + (failImage ? 0 : 3));
        Assert.Equal(failImage ? 2 : 1, images.Calls);
        foreach (var asset in f.Store.Items<MediaAsset>().Where(x => completed.ContainsKey(x.Id))) Assert.Equal(completed[asset.Id], asset.Url);
        Assert.Single(f.Store.Items<StoryVersion>());
    }

    [Fact]
    public async Task Image_provider_quota_waits_without_exhausting_package_or_asset_attempts()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Images: true));
        var image = new ScriptedImage { FailuresRemaining = job.MaxAttempts };
        var media = MediaWorker(f, new ScriptedVoice(), image);
        for (var i = 0; i < job.MaxAttempts; i++)
        {
            var result = await media.ProcessNextAsync(default);
            Assert.False(result.Success);
            Assert.Equal("GEMINI_IMAGE_HTTP_429", result.ErrorCode);
            Assert.Equal(GenerationJobStatus.Pending, job.Status);
            Assert.Equal("Generating", p.Status);
            Assert.Equal(0, job.AttemptNo);
            Assert.All(f.Store.Items<MediaAsset>().Where(a => a.Type == MediaType.Illustration),
                asset => Assert.Equal(0, asset.AttemptCount));
            job.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
        }
        var completed = await media.ProcessNextAsync(default);
        Assert.True(completed.Success, completed.ErrorCode);
        Assert.NotEmpty(JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)!.MediaAssetIds);
    }

    [Fact]
    public async Task Preview_links_each_ready_image_to_its_scene_while_media_is_still_running()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Images: true));
        var image = new ScriptedImage { FailCall = 2 };
        var media = MediaWorker(f, new ScriptedVoice(), image);
        var first = await media.ProcessNextAsync(default);
        Assert.False(first.Success);
        Assert.Equal(GenerationJobStatus.Pending, job.Status);
        var preview = await f.Packages.PreviewAsync(1, f.StoryId, p.Id, default);
        Assert.NotEmpty(preview.Scenes);
        var readyImage = Assert.Single(preview.Media, x => x.Type == "Illustration" && x.Status == "Ready");
        Assert.NotNull(readyImage.SceneIndex);
        Assert.False(string.IsNullOrWhiteSpace(readyImage.Excerpt));
        Assert.Contains(readyImage.AssetId, preview.Manifest.MediaAssetIds);
        Assert.NotNull(readyImage.PreviewUrl);
        var unfinished = Assert.Single(preview.Media, x => x.Type == "Illustration" && x.Status != "Ready");
        Assert.Null(unfinished.PreviewUrl);
        Assert.DoesNotContain(unfinished.AssetId, preview.Manifest.MediaAssetIds);
    }

    [Fact]
    public async Task Preview_still_opens_when_optional_scene_metadata_cannot_be_loaded()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, _) = await QueueMedia(f, new(Images: true));
        Assert.True((await MediaWorker(f, new ScriptedVoice()).ProcessNextAsync(default)).Success);
        var beatRepository = Mock.Get(f.Store.Uow.Object.Repository<IllustrationBeat>());
        beatRepository.Setup(x => x.FindAsync(
            It.IsAny<System.Linq.Expressions.Expression<Func<IllustrationBeat, bool>>>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Optional metadata unavailable"));
        var preview = await f.Packages.PreviewAsync(1, f.StoryId, p.Id, default);
        Assert.Equal(f.Saved.Version.Content, preview.Content);
        Assert.NotEmpty(preview.Manifest.MediaAssetIds);
        Assert.Equal(preview.Manifest.MediaAssetIds.Length, preview.Media.Length);
        Assert.Contains(preview.Media, item => item.Type == "Illustration");
    }

    [Theory]
    [InlineData("quota", true, "GEMINI_TTS_HTTP_429")]
    [InlineData("timeout", true, "MEDIA_PROVIDER_TIMEOUT")]
    [InlineData("cancelled-request", true, "MEDIA_PROVIDER_TIMEOUT")]
    [InlineData("permanent", false, "GEMINI_TTS_CONFIGURATION_REJECTED")]
    [InlineData("legacy-incomplete", false, "MEDIA_PACKAGE_INCOMPLETE")]
    public async Task Required_vocabulary_audio_preserves_error_retry_delay_and_completed_work(string failure, bool retryable, string expectedCode)
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Vocabulary: true, Quiz: true, Narration: true));
        await f.Store.Uow.Object.Repository<StoryVocabulary>().AddAsync(new() { ParentStoryPackageId = p.Id, StoryVersionId = p.StoryVersionId, Term = "Tom", Definition = "A boy" });
        await f.Store.Uow.Object.Repository<QuizItem>().AddAsync(new() { ParentStoryPackageId = p.Id, StoryVersionId = p.StoryVersionId, Question = "Who has a ball?" });
        Exception error = failure switch
        {
            "quota" => new TransientMediaGenerationException(expectedCode, retryAfter: TimeSpan.FromSeconds(180)),
            "timeout" => new TimeoutException(),
            "cancelled-request" => new OperationCanceledException(),
            "permanent" => new PermanentMediaGenerationException(expectedCode),
            _ => new InvalidOperationException("PACKAGE_MEDIA_INCOMPLETE")
        };
        var voice = new ScriptedVoice { FailText = "Tom", Failure = error };
        var media = MediaWorker(f, voice);
        var before = DateTime.UtcNow;
        var result = await media.ProcessNextAsync(default);
        Assert.False(result.Success); Assert.Equal(expectedCode, result.ErrorCode); Assert.Equal(expectedCode, job.ErrorCode);
        Assert.Equal(retryable ? GenerationJobStatus.Pending : GenerationJobStatus.Failed, job.Status);
        Assert.Equal(retryable ? "Generating" : "Failed", p.Status);
        if (!retryable) Assert.Null(job.NextAttemptAt);
        else Assert.True(job.NextAttemptAt >= before.AddSeconds(failure == "quota" ? 179 : 59));
        var paths = f.Store.Items<MediaAsset>().Where(x => x.Status == MediaStatus.Ready).ToDictionary(x => x.Id, x => x.Url);
        Assert.NotEmpty(paths);
        var assetCount = f.Store.Items<MediaAsset>().Count;
        var calls = voice.Calls;
        if (retryable)
        {
            voice.FailText = null; job.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
            var success = await media.ProcessNextAsync(default); Assert.True(success.Success, success.ErrorCode);
            Assert.Equal(calls + 1, voice.Calls); Assert.Null(job.ErrorCode); Assert.Null(p.LastErrorCode);
        }
        Assert.Equal(assetCount, f.Store.Items<MediaAsset>().Count);
        foreach (var asset in f.Store.Items<MediaAsset>().Where(x => paths.ContainsKey(x.Id))) Assert.Equal(paths[asset.Id], asset.Url);
        Assert.Single(f.Store.Items<StoryVocabulary>()); Assert.Single(f.Store.Items<QuizItem>()); Assert.Single(f.Store.Items<StoryVersion>());
        f.Batches.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Required_vocabulary_audio_stops_automatic_retry_at_job_limit()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Vocabulary: true, Narration: true));
        await f.Store.Uow.Object.Repository<StoryVocabulary>().AddAsync(new() { ParentStoryPackageId = p.Id, StoryVersionId = p.StoryVersionId, Term = "Tom" });
        var voice = new ScriptedVoice { FailText = "Tom", Failure = new TransientMediaGenerationException("GEMINI_TTS_HTTP_429", retryAfter: TimeSpan.FromSeconds(180)) };
        var media = MediaWorker(f, voice);
        for (var attempt = 1; attempt <= job.MaxAttempts; attempt++)
        {
            Assert.False((await media.ProcessNextAsync(default)).Success);
            Assert.Equal(attempt, job.AttemptNo);
            Assert.Equal(attempt < job.MaxAttempts ? GenerationJobStatus.Pending : GenerationJobStatus.Failed, job.Status);
            if (attempt < job.MaxAttempts) job.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
        }
        Assert.Null(job.NextAttemptAt); Assert.Equal("GEMINI_TTS_HTTP_429", p.LastErrorCode);
        var calls = voice.Calls;
        Assert.False((await media.ProcessNextAsync(default)).JobFound); Assert.Equal(calls, voice.Calls);
    }

    [Fact]
    public async Task Media_with_no_usable_url_cannot_complete_or_be_confirmed()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Narration: true));
        var storage = new Mock<IMediaStorage>();
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("");
        var media = MediaGenerationServiceTests.Create(f.Store.Uow.Object, storage: storage.Object,
            supervision: new ChildProfileAccessGuard(f.Store.Uow.Object));
        var result = await media.ProcessNextAsync(default);
        Assert.False(result.Success); Assert.Equal("MEDIA_PACKAGE_INCOMPLETE", result.ErrorCode);
        var failed = await f.Packages.GetAsync(1, f.StoryId, p.Id, default);
        Assert.Equal("Failed", failed.Status); Assert.Equal("MEDIA_PACKAGE_INCOMPLETE", failed.LastErrorCode);
        Assert.Equal(GenerationJobStatus.Failed, f.Store.Items<StoryGenerationJob>().Single(x => x.Id == job.Id).Status);
        var error = await Assert.ThrowsAsync<ConflictException>(() => f.Packages.ConfirmAsync(1, f.StoryId, p.Id,
            new() { OperationId = "cannot-confirm-missing", PackageToken = failed.PackageToken }, default));
        Assert.Equal("PACKAGE_NOT_READY", error.Message);
        Assert.DoesNotContain(f.Store.Items<ParentStoryOperation>(), x => x.Kind == "FamilyConfirmation");
    }

    private sealed class ScriptedVoice : ITtsProvider
    {
        public string ConfigurationFingerprint => "test-voice-v1";
        public int Calls;
        public int FailCall = -1;
        public string? FailText;
        public Exception Failure = new TimeoutException();
        public Task<GeneratedMedia> GenerateAsync(string text, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls == FailCall || text == FailText) throw Failure;
            return Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg"));
        }
    }

    private sealed class ScriptedImage : IImageGenerationProvider
    {
        public int Calls;
        public bool FailOnce;
        public int FailCall = -1;
        public int FailuresRemaining;
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (FailOnce && Calls == 1 || Calls == FailCall || FailuresRemaining-- > 0)
                throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.FromSeconds(180));
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }
}
