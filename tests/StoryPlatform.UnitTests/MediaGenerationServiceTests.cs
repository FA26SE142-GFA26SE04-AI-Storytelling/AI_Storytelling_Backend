using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

using StoryPlatform.Application.Features.Moderation;
namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AiIllustrationPlanningHonorsConcurrencyAndQueuesEveryScene(int concurrency)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        var starts = Enumerable.Range(0, 3)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planner = new Mock<IIllustrationBeatPlanner>(MockBehavior.Strict);
        planner.Setup(x => x.PlanAsync(It.IsAny<IllustrationBeatPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (IllustrationBeatPlanRequest request, CancellationToken ct) =>
            {
                starts[request.SceneText.Trim()[0] - 'A'].SetResult();
                await release.Task.WaitAsync(ct);
                return new IllustrationBeatSelection[] { new(1, 0, request.SceneText.Length, request.SceneText.Trim()) };
            });
        var service = Create(store, planner: planner.Object,
            options: new() { IllustrationPlanningConcurrency = concurrency, IllustrationsPerSceneWithoutInteractions = 3 });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var preparation = service.ProcessNextAsync(deadline.Token);
        try
        {
            await Task.WhenAll(starts.Take(concurrency).Select(start => start.Task)).WaitAsync(deadline.Token);
            Assert.False(starts[concurrency].Task.IsCompleted);
        }
        finally
        {
            release.SetResult();
            await preparation;
        }

        Assert.True((await preparation).Success);
        Assert.Equal(3, store.Items<MediaAssetGenerationTask>().Count);
        Assert.Equal(new[] { "A", "B", "C" }, store.Items<IllustrationBeat>().OrderBy(x => x.Id).Select(x => x.VisualFocus));
    }

    [Theory]
    [InlineData(true, 1, 0, 1)]
    [InlineData(true, 2, 2, 2)]
    [InlineData(false, 1, 0, 1)]
    [InlineData(false, 3, 2, 3)]
    public async Task InteractionImageLimitControlsPlannerAndWholeSceneCoverage(
        bool interactions, int limit, int calls, int expectedMaximum)
    {
        var store = Seed();
        if (interactions)
            store.Seed(new ListeningInteraction { Id = 70, StoryVersionId = 10,
                Type = ListeningInteractionType.Checkpoint, AnchorOffset = FirstBlockEnd });
        var requests = new List<IllustrationBeatPlanRequest>();
        var planner = new Mock<IIllustrationBeatPlanner>(MockBehavior.Strict);
        planner.Setup(x => x.PlanAsync(It.IsAny<IllustrationBeatPlanRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IllustrationBeatPlanRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                return new IllustrationBeatSelection[] { new(1, 0, request.SceneText.Length, "Whole scene") };
            });
        // Loại truyện kia đặt số khác hẳn, để biết mỗi loại chỉ đọc đúng cài đặt của mình.
        var other = limit == 1 ? 3 : 1;
        Assert.True((await Create(store, planner: planner.Object, options: new()
            {
                IllustrationsPerSceneWithInteractions = interactions ? limit : other,
                IllustrationsPerSceneWithoutInteractions = interactions ? other : limit
            }).RunPackageAsync()).Success);
        Assert.Equal(calls, requests.Count);
        Assert.All(requests, request => Assert.Equal(expectedMaximum, request.MaxBeats));
        Assert.All(store.Items<StoryScene>(), scene =>
        {
            var beat = Assert.Single(store.Items<IllustrationBeat>(), x => x.StorySceneId == scene.Id);
            Assert.Equal(0, beat.StartOffset);
            Assert.Equal(scene.SceneText.Length, beat.EndOffset);
            Assert.Single(store.Items<MediaAsset>(), x => x.StorySceneId == scene.Id && x.Type == MediaType.Illustration);
        });
    }

    [Fact]
    public async Task WholeSceneImageCanBeSelectedAtBothEndsOfTheScene()
    {
        var store = Seed();
        store.Seed(new ListeningInteraction { Id = 70, StoryVersionId = 10,
            Type = ListeningInteractionType.Checkpoint, AnchorOffset = FirstBlockEnd });
        var service = Create(store, storage: new ReadableStorage(), locator: new FakeLocator(Found));
        Assert.True((await service.RunPackageAsync()).Success);
        var id = 19000;
        foreach (var scene in store.Items<StoryScene>())
        {
            var picture = Assert.Single(store.Items<MediaAsset>(), x => x.StorySceneId == scene.Id && x.Type == MediaType.Illustration);
            foreach (var offset in new[] { scene.TextRangeStart, scene.TextRangeEnd - 1 })
            {
                var interaction = SeedSearch(store, id++, sceneId: scene.Id);
                interaction.SourceStart = offset;
                Assert.True(await service.BackfillListeningHotspotsAsync());
                Assert.Equal(picture.Id, StoryPlatform.Application.Features.ListeningInteractions.Services.HotspotBox.TryParse(interaction.HotspotJson)!.AssetId);
            }
        }
    }

    [Fact]
    public async Task PlannerCannotExceedInteractionImageLimit()
    {
        var store = Seed();
        store.Seed(new ListeningInteraction { Id = 70, StoryVersionId = 10,
            Type = ListeningInteractionType.Checkpoint, AnchorOffset = FirstBlockEnd });
        var planner = new FixedBeatPlanner([new(1, 0, 1, "One"), new(2, 1, 2, "Two"), new(3, 2, 3, "Three")]);
        Assert.True((await Create(store, planner: planner, options: new()
            { IllustrationsPerSceneWithInteractions = 2 }).RunPackageAsync()).Success);
        Assert.All(store.Items<StoryScene>(), scene =>
            Assert.Single(store.Items<IllustrationBeat>(), x => x.StorySceneId == scene.Id));
    }

    [Fact]
    public async Task Diagnostics_FailedAssetWithFailedValidation_ReportsTtsFailedNotManualReview()
    {
        var store = Seed();
        store.Seed(new StoryScene { Id = 100, StoryVersionId = 10, SceneIndex = 1 });
        store.Seed(new StorySegment { Id = 200, StorySceneId = 100, SegmentOrder = 1 });
        store.Seed(new MediaAsset
        {
            Id = 300,
            StoryVersionId = 10,
            StorySceneId = 100,
            StorySegmentId = 200,
            Type = MediaType.TtsAudio,
            IsCurrent = true,
            Status = MediaStatus.Failed,
            ValidationStatus = ValidationStatus.Failed
        });

        var progress = await Create(store).GetProgressAsync(1, 1);

        var issue = Assert.Single(progress.Issues);
        Assert.Equal("Failed", issue.Status);
        Assert.Equal("TTS_GENERATION_FAILED", issue.ErrorCode);
    }

    [Theory]
    [InlineData(ValidationStatus.Failed)]
    [InlineData(ValidationStatus.Pending)]
    public async Task Diagnostics_ManualReviewReportsManualReview(ValidationStatus validationStatus)
    {
        var store = Seed();
        store.Seed(new StoryScene { Id = 100, StoryVersionId = 10, SceneIndex = 1 });
        store.Seed(new StorySegment { Id = 200, StorySceneId = 100, SegmentOrder = 1 });
        store.Seed(new MediaAsset
        {
            Id = 300,
            StoryVersionId = 10,
            StorySceneId = 100,
            StorySegmentId = 200,
            Type = MediaType.TtsAudio,
            IsCurrent = true,
            Status = MediaStatus.ManualReview,
            ValidationStatus = validationStatus
        });

        var progress = await Create(store).GetProgressAsync(1, 1);

        var issue = Assert.Single(progress.Issues);
        Assert.Equal("ManualReview", issue.Status);
        Assert.Equal("MEDIA_MANUAL_REVIEW_REQUIRED", issue.ErrorCode);
    }

    [Fact]
    public async Task Diagnostics_ManualReviewAssetWithPendingBranch_ReportsManualReview()
    {
        var store = Seed();
        store.Seed(new StoryGenerationJob
        {
            Id = 2,
            ParentJobId = 20,
            MediaPackageRevision = 0,
            Operation = GenerationJobOperation.GenerateTts,
            Status = GenerationJobStatus.Pending
        });
        store.Seed(new StoryScene { Id = 100, StoryVersionId = 10, SceneIndex = 1 });
        store.Seed(new StorySegment { Id = 200, StorySceneId = 100, SegmentOrder = 1 });
        store.Seed(new MediaAsset
        {
            Id = 300,
            StoryVersionId = 10,
            StorySceneId = 100,
            StorySegmentId = 200,
            Type = MediaType.TtsAudio,
            IsCurrent = true,
            Status = MediaStatus.ManualReview,
            ValidationStatus = ValidationStatus.Failed
        });

        var progress = await Create(store).GetProgressAsync(1, 1);

        var issue = Assert.Single(progress.Issues);
        Assert.Equal("ManualReview", issue.Status);
        Assert.Equal("MEDIA_MANUAL_REVIEW_REQUIRED", issue.ErrorCode);
    }

    [Fact]
    public async Task TransientUploadRetriesWithTheSameImageAndObjectKey()
    {
        var store = Seed();
        var storage = new Mock<IMediaStorage>();
        var imageUploads = new List<(string Path, byte[] Bytes)>();
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string path, Stream content, string mime, CancellationToken ct) =>
            {
                if (mime.StartsWith("image/", StringComparison.Ordinal))
                {
                    using var buffer = new MemoryStream();
                    await content.CopyToAsync(buffer, ct);
                    imageUploads.Add((path, buffer.ToArray()));
                    if (imageUploads.Count == 1)
                        throw new TransientMediaGenerationException("MEDIA_STORAGE_UPLOAD_UNAVAILABLE");
                }
                return path;
            });

        Assert.True((await Create(store, storage: storage.Object).RunPackageAsync()).Success);

        Assert.True(imageUploads.Count >= 2);
        Assert.Equal(imageUploads[0].Path, imageUploads[1].Path);
        Assert.Equal(imageUploads[0].Bytes, imageUploads[1].Bytes);
        Assert.All(store.Items<MediaAsset>().Where(x => x.Type == MediaType.Illustration),
            asset => Assert.Equal(1, asset.AttemptCount));
    }

    [Fact]
    public async Task ManualReadySubmitsTheSameVersionToModeratorWithoutPublishing()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        Assert.True((await Create(store).RunPackageAsync()).Success);
        var queue = new Moq.Mock<StoryPlatform.Application.Features.Moderation.Interfaces.IModerationQueueService>();
        queue.Setup(x => x.EnqueueAsync(Moq.It.IsAny<StoryPlatform.Application.Features.Moderation.DTOs.EnqueueModerationItemCommand>(), Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync((StoryPlatform.Application.Features.Moderation.DTOs.EnqueueModerationItemCommand cmd, CancellationToken _) =>
                new ModerationItem
                {
                    Id = 99,
                    ItemType = cmd.ItemType,
                    StoryId = cmd.StoryId,
                    StoryVersionId = cmd.StoryVersionId,
                    CreatedByUserId = cmd.CreatedByUserId,
                    Status = ModerationItemStatus.Pending
                });
        var evaluator = new Moq.Mock<StoryPlatform.Application.Features.Moderation.IGrayZoneEvaluator>();
        evaluator.SetupGet(x => x.IsConfigured).Returns(true);
        evaluator.Setup(x => x.CanReuseAsync(Moq.It.IsAny<StoryPlatform.Application.Features.Moderation.GrayZoneAssessment>(), Moq.It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var submission = new StoryPlatform.Application.Features.Moderation.Services.PublicStorySubmissionService(store, queue.Object,
            new MediaReadinessService(store), new Moq.Mock<StoryPlatform.Application.Features.AuditLogs.Interfaces.IAuditLogWriter>().Object, evaluator.Object);
        store.Seed(new ContentCategory { Id = 5, Code = "friendship", DisplayName = "Tình bạn", IsActive = true });
        store.Items<Story>().Single().CoverImageUrl = "scene:1";
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.BadRequestException>(() =>
            submission.SubmitAsync(1, new() { StoryId = 1, StoryVersionId = 10, ContentCategoryIds = [5] }));
        await Create(store).ConfirmAsync(1, 1, new(10, store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision));
        var result = await submission.SubmitAsync(1, new() { StoryId = 1, StoryVersionId = 10, ContentCategoryIds = [5] });
        Assert.Equal(10, result.StoryVersionId);
        Assert.Equal(VersionReviewStatus.Pending, store.Items<StoryVersion>().Single().Moderation.ReviewStatus);
        Assert.False(store.Items<Story>().Single().IsPublished);
    }

    [Fact]
    public async Task ConfirmedManualUsesSamePhase5WorkerAndReturnsReadyWithNoGeneratedContent()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        var worker = Create(store);
        Assert.True((await worker.RunPackageAsync()).Success);
        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
        Assert.False(store.Items<Story>().Single().IsPublished);
        Assert.False((await worker.GetProgressAsync(1, 1)).IsReady);
        Assert.True((await worker.GetProgressAsync(1, 1)).IsAwaitingConfirmation);
        var package = await worker.GetPackageAsync(1, 1);
        Assert.NotEmpty(package.Scenes);
        Assert.All(package.Scenes, scene => Assert.NotEmpty(scene.Audio));
        Assert.All(package.Scenes.SelectMany(scene => scene.Audio), audio => Assert.NotNull(audio.Url));
        Assert.Contains(store.Items<MediaAsset>(), x => x.Type == MediaType.TtsAudio && x.Status == MediaStatus.Ready);
        Assert.Single(store.Items<StoryVersion>());
        Assert.Empty(store.Items<StoryGenerationRequest>());
        Assert.Null(store.Items<StoryVersion>().Single().OutlineOpening);
        Assert.Equal("Na giúp bạn sửa đồ chơi.", store.Items<StoryVersion>().Single().Content);
        // A later manual draft must not report an old version's media as its own.
        store.Items<StoryVersion>().Single().IsCurrent = false;
        store.Seed(new StoryVersion { Id = 11, StoryId = 1, IsCurrent = true, Content = "Bản mới" });
        store.Items<Story>().Single().Status = StoryStatus.Draft;
        var progress = await worker.GetProgressAsync(1, 1);
        Assert.Equal("NotStarted", progress.JobStatus);
        Assert.False(progress.IsReady);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => worker.RetryAsync(1, 1));
    }

    [Fact]
    public async Task ManualPhase5RetryUsesTheSameJobAndPinnedContext()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        var job = Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        job.Status = GenerationJobStatus.Failed;
        var context = Assert.Single(store.Items<MediaContext>()).ContextJson;
        var worker = Create(store);
        await worker.RetryAsync(1, 1);
        Assert.True((await worker.RunPackageAsync()).Success);
        Assert.Same(job, Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage));
        Assert.Equal(context, Assert.Single(store.Items<MediaContext>()).ContextJson);
        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
    }

    [Theory]
    [InlineData(VersionReviewStatus.Pending)]
    [InlineData(VersionReviewStatus.Approved)]
    [InlineData(VersionReviewStatus.ChangesRequested)]
    public async Task Creator_SubmittedMediaCannotBeRegeneratedOrLoseItsUrl(VersionReviewStatus reviewStatus)
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator; story.Source = StorySource.Ai; story.ChildProfileId = null;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var version = store.Items<StoryVersion>().Single();
        version.Moderation.ReviewStatus = reviewStatus;
        story.IsPublished = reviewStatus == VersionReviewStatus.Approved;
        var before = store.Items<MediaAsset>().Select(x => (x.Id, x.Url, x.Status)).ToArray();
        var beat = store.Items<IllustrationBeat>().First();
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.RegenerateIllustrationBeatAsync(1, story.Id, beat.Id, RegenerationRequest(store)));
        Assert.Equal(before, store.Items<MediaAsset>().Select(x => (x.Id, x.Url, x.Status)).ToArray());
        Assert.Equal(StoryStatus.MediaReview, story.Status);
    }

    [Fact]
    public async Task Creator_MediaReachesReadyWithoutPublishingAndRejectsAnotherAuthor()
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator; story.Source = StorySource.Ai; story.ChildProfileId = null;
        story.Status = StoryStatus.MediaProcessing;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Equal(StoryStatus.MediaReview, story.Status);
        Assert.False(story.IsPublished);
        await service.GetProgressAsync(1, 1);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.NotFoundException>(() => service.GetProgressAsync(99, 1));
    }

    [Fact]
    public async Task ProcessNext_CreatesExactScenesAndTwoAssetsPerSceneThenMarksReady()
    {
        var uow = Seed();
        var tts = new RecordingTtsProvider();
        var storage = new RecordingMediaStorage();
        var service = Create(uow, tts: tts, storage: storage);

        var result = await service.RunPackageAsync();
        Assert.True(result.Success);

        Assert.Equal(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
        var scenes = uow.Items<StoryScene>().OrderBy(x => x.SceneIndex).ToArray();
        Assert.Equal(2, scenes.Length);
        Assert.Equal("A\n\nB", string.Concat(scenes.Select(x => x.SceneText)));
        Assert.Equal(4, uow.Items<MediaAsset>().Count);
        Assert.All(scenes, scene => Assert.Equal(2,
            uow.Items<MediaAsset>().Count(asset => asset.StorySceneId == scene.Id && asset.Status == MediaStatus.Ready)));
        // Phase 5: audio is generated per-segment (one paragraph per scene → one segment per scene).
        Assert.Equal(new[] { "A", "B" }, tts.Inputs);
        Assert.Equal(4, storage.UploadedPaths.Count);
        Assert.StartsWith("1/versions/10/v1/scene-0-beat-1-asset-", storage.UploadedPaths[0]);
        Assert.Contains(storage.UploadedPaths, x => x.StartsWith("1/versions/10/v1/audio-s0-1-asset-"));
        Assert.Contains(storage.UploadedPaths, x => x.StartsWith("1/versions/10/v1/scene-1-beat-1-asset-"));
        Assert.Contains(storage.UploadedPaths, x => x.StartsWith("1/versions/10/v1/audio-s1-1-asset-"));
        Assert.All(uow.Items<MediaAsset>(), asset => Assert.DoesNotContain("://", asset.Url));
    }

    [Fact]
    public async Task ProcessNext_SplitsAiSceneAtListeningInteractionAnchor()
    {
        var uow = Seed();
        uow.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        uow.Seed(new ListeningInteraction
        {
            Id = 70, StoryVersionId = 10, Type = ListeningInteractionType.Checkpoint, AnchorOffset = "A\n\n".Length
        });
        var service = Create(uow, segmenter: new WholeStorySegmenter());

        Assert.True((await service.RunPackageAsync()).Success);

        var scenes = uow.Items<StoryScene>().OrderBy(x => x.SceneIndex).ToArray();
        Assert.Equal(new[] { 0, 1 }, scenes.Select(x => x.SceneIndex));
        Assert.Equal(new[] { "A\n\n", "B\n\nC" }, scenes.Select(x => x.SceneText));
        Assert.Equal("A\n\n".Length, scenes[0].TextRangeEnd);
        Assert.All(scenes, x => Assert.Equal("whole story", x.VisualDescription));
    }

    [Fact]
    public async Task ProcessNext_FailsPermanentlyWhenInteractionAnchorIsNotABlockEnd()
    {
        var uow = Seed();
        uow.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        uow.Seed(new ListeningInteraction
        {
            Id = 70, StoryVersionId = 10, Type = ListeningInteractionType.Checkpoint, AnchorOffset = 1
        });
        var finalizer = new RecordingFinalizer();
        var service = Create(uow, finalizer: finalizer, segmenter: new WholeStorySegmenter());

        Assert.False((await service.RunPackageAsync()).Success);
        Assert.Equal("INTERACTION_BOUNDARY_UNRESOLVED", finalizer.ErrorCode);
        Assert.Empty(uow.Items<StoryScene>());
    }

    [Fact]
    public async Task ManualVersionsKeepSeparateAudioFiles()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        var storage = new RecordingMediaStorage();
        var worker = Create(store, storage: storage);
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        Assert.True((await worker.RunPackageAsync()).Success);
        var firstAudio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).Select(x => x.Url).ToArray();
        Assert.NotEmpty(firstAudio);
        var oldVersion = store.Items<StoryVersion>().Single();
        oldVersion.IsCurrent = false;
        store.Seed(new StoryVersion
        {
            Id = 11,
            StoryId = 1,
            IsCurrent = true,
            VersionNo = 2,
            Title = oldVersion.Title,
            Content = "Na cùng bạn trồng cây.",
            AuthoringMetadata = new StoryVersionAuthoringMetadata
            {
                SourceDeclaration = oldVersion.AuthoringMetadata.SourceDeclaration,
                RightsDeclaration = oldVersion.AuthoringMetadata.RightsDeclaration
            }
        });
        var story = store.Items<Story>().Single();
        story.Status = StoryStatus.Draft;
        story.AuthoringRevisionToken = "rev2";
        await confirm.ConfirmAsync(1, 1, new(11, "rev2"));
        Assert.True((await worker.RunPackageAsync()).Success);
        var package = await worker.GetPackageAsync(1, 1);
        Assert.All(package.Scenes.SelectMany(x => x.Audio), audio =>
        {
            Assert.Contains("/versions/11/", audio.Url);
            Assert.DoesNotContain(audio.Url, firstAudio);
        });
        Assert.Equal(storage.UploadedPaths.Count, storage.UploadedPaths.Distinct().Count());
    }

    [Fact]
    public async Task ManualMediaRejectsAnAutomationGenerationRequest()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage).GenerationRequestId = 123;
        var storage = new RecordingMediaStorage();
        var result = await Create(store, storage: storage).RunPackageAsync();
        Assert.False(result.Success);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
        Assert.Empty(storage.UploadedPaths);
    }

    [Fact]
    public async Task ProcessNext_RetryDoesNotDuplicateLogicalAssets()
    {
        var uow = Seed();
        var image = new FlakyImageProvider();
        var service = Create(uow, image: image);

        var result = await service.RunPackageAsync();
        Assert.True(result.Success);

        Assert.Equal(3, image.Calls); // first scene retries once, then second scene succeeds
        Assert.Equal(4, uow.Items<MediaAsset>().Count);
        Assert.Equal(4, uow.Items<MediaAsset>().Select(x => (x.StorySceneId, x.Type)).Distinct().Count());
    }

    [Fact]
    public async Task ProcessNext_IllustrationRetry_UploadsToDistinctAttemptPath()
    {
        var uow = Seed();
        var image = new FlakyImageProvider();
        var storage = new RecordingMediaStorage();
        var service = Create(uow, image: image, storage: storage);

        var result = await service.RunPackageAsync();
        Assert.True(result.Success);

        // First scene's attempt 0 throws "temporary" before upload (no path recorded).
        // Attempt 1 succeeds with a distinct beat/asset/generation path.
        Assert.Contains(storage.UploadedPaths, p => p.Contains("scene-0-beat-1-") && p.EndsWith("-a2.png"));
        Assert.Contains(storage.UploadedPaths, p => p.Contains("scene-1-beat-1-") && p.EndsWith("-a1.png"));

        // Single path per scene after retry — no silent overwrite.
        var scene0Paths = storage.UploadedPaths.Where(p => p.Contains("scene-0")).ToArray();
        Assert.Single(scene0Paths);
        Assert.EndsWith("-a2.png", scene0Paths[0]);
    }

    [Fact]
    public async Task ProcessNext_ImageValidationFailureNeverMarksStoryReady()
    {
        var uow = Seed();
        var finalizer = new RecordingFinalizer();
        var service = Create(uow, evaluator: new RejectingEvaluator(), finalizer: finalizer);

        var result = await service.RunPackageAsync();
        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);

        Assert.Equal(StoryStatus.MediaProcessing, uow.Items<Story>().Single().Status);
        Assert.DoesNotContain(uow.Items<MediaAsset>(), x => x.Type == MediaType.Illustration && x.Status == MediaStatus.Ready);
        Assert.Equal("ILLUSTRATION_RETRY_EXHAUSTED", finalizer.ErrorCode);
    }

    [Fact]
    public async Task ProcessNext_ReusesPersistedMediaContextRevision()
    {
        var uow = Seed();
        uow.Seed(new MediaContext
        {
            Id = 90,
            StoryVersionId = 10,
            Revision = 2,
            ContextJson = new MediaContextBuilder().Build(new MediaContextBuildRequest(
                10, "Seed Story", "One\n\nTwo", "Kindness", null, null, null, null, null))
        });
        var service = Create(uow);

        await service.RunPackageAsync();

        Assert.Single(uow.Items<MediaContext>());
        Assert.Equal(2, uow.Items<MediaContext>().Single().Revision);
    }

    [Fact]
    public async Task ProcessNext_UnconfiguredProvider_IsClassifiedAsPermanentFailure()
    {
        var uow = Seed();
        var finalizer = new RecordingFinalizer();
        var service = Create(uow, image: new UnavailableImageGenerationProvider(), finalizer: finalizer);

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("IMAGE_PROVIDER_NOT_CONFIGURED", result.ErrorCode);
        Assert.Equal(result.ErrorCode, finalizer.ErrorCode);
    }

    [Fact]
    public async Task ProcessNext_UnconfiguredEvaluator_FailsWithConfigurationError()
    {
        var uow = Seed();
        var service = Create(uow, evaluator: new FailClosedMediaEvaluator());

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("MEDIA_EVALUATOR_NOT_CONFIGURED", result.ErrorCode);
        Assert.Equal(StoryStatus.MediaProcessing, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task ProcessNext_TransientProviderError_IsEligibleForQuickRetry()
    {
        var uow = Seed();
        var service = Create(uow, image: new AlwaysTransientImageProvider());

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.False(result.IsPermanentFailure);
        Assert.Equal("MEDIA_PROVIDER_TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task ProcessNext_OpenCircuit_StopsAssetRetriesAndReturnsCircuitCode()
    {
        var uow = Seed();
        var image = new OpenCircuitImageProvider();
        var service = Create(uow, image: image);

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.False(result.IsPermanentFailure);
        Assert.Equal("MEDIA_CIRCUIT_OPEN", result.ErrorCode);
        Assert.Equal(1, image.Calls);
    }

    [Fact]
    public async Task ProcessNext_ContextRemovedBeforePersist_RejectsResultAsStale()
    {
        var uow = Seed();
        var finalizer = new RecordingFinalizer();
        var service = Create(uow, image: new ContextRemovingImageProvider(uow), finalizer: finalizer);

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.False(result.IsPermanentFailure);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Equal(StoryStatus.MediaProcessing, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task ProcessNext_InvalidStoryState_IsPermanentInsteadOfReportedAsNoJob()
    {
        var uow = Seed();
        uow.Items<Story>().Single().Status = StoryStatus.Rejected;
        var finalizer = new RecordingFinalizer();
        var service = Create(uow, finalizer: finalizer);

        var result = await service.RunPackageAsync();

        Assert.True(result.JobFound);
        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Equal(result.ErrorCode, finalizer.ErrorCode);
    }

    [Fact]
    public async Task ProcessNext_DeterministicAudioFailure_FailsFastWithoutRetrying()
    {
        var uow = Seed();
        var tts = new RecordingTtsProvider();
        var finalizer = new RecordingFinalizer();
        var service = Create(uow, tts: tts, audioGate: new DeterministicFailingAudioGate(), finalizer: finalizer);

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal(["A", "B"], tts.Inputs); // Câu lỗi "A" chỉ gọi một lần; "B" là câu được gọi trước song song.
        var audioAsset = uow.Items<MediaAsset>().Single(x => x.Type == MediaType.TtsAudio && x.AttemptCount > 0);
        Assert.Single(uow.Items<MediaAsset>(), x => x.Type == MediaType.TtsAudio && x.AttemptCount == 0 && x.Status == MediaStatus.Queued);
        Assert.Equal(MediaStatus.ManualReview, audioAsset.Status);
        Assert.Equal(ValidationStatus.Failed, audioAsset.ValidationStatus);
        Assert.Equal("AUDIO_QUALITY_GATE_FAILED", result.ErrorCode);
    }

    [Fact]
    public async Task RetryAsync_RequeuesFailedJobAndOnlyResetsUnreadyAssets()
    {
        var uow = Seed();
        var story = uow.Items<Story>().Single();
        story.Status = StoryStatus.MediaProcessing;
        var job = uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        job.Status = GenerationJobStatus.Failed;
        job.Stage = JobStage.MediaGenerating;
        job.AttemptNo = job.MaxAttempts;
        job.ErrorCode = "ILLUSTRATION_RETRY_EXHAUSTED";
        job.CompletedAt = DateTime.UtcNow;
        uow.Seed(new StoryScene
        {
            Id = 30,
            StoryVersionId = 10,
            SceneIndex = 0,
            TextRangeStart = 0,
            TextRangeEnd = 1,
            SceneText = "A"
        });
        uow.Seed(new MediaAsset
        {
            Id = 40,
            StoryVersionId = 10,
            StorySceneId = 30,
            Type = MediaType.Illustration,
            Status = MediaStatus.ManualReview,
            ValidationStatus = ValidationStatus.Failed,
            AttemptCount = 3,
            LastValidationReason = "temporary failure"
        });
        uow.Seed(new MediaAsset
        {
            Id = 41,
            StoryVersionId = 10,
            StorySceneId = 30,
            Type = MediaType.TtsAudio,
            Status = MediaStatus.Ready,
            ValidationStatus = ValidationStatus.Passed,
            AttemptCount = 1,
            Url = "ready.mp3",
            CompletedAt = DateTime.UtcNow
        });
        var service = Create(uow);

        var progress = await service.RetryAsync(1, 1);

        Assert.Equal(GenerationJobStatus.Pending, job.Status);
        Assert.Equal(JobStage.MediaPending, job.Stage);
        Assert.Equal(0, job.AttemptNo);
        Assert.Null(job.ErrorCode);
        Assert.Null(job.CompletedAt);
        var illustration = uow.Items<MediaAsset>().Single(x => x.Id == 40);
        Assert.Equal(MediaStatus.Queued, illustration.Status);
        Assert.Equal(ValidationStatus.Pending, illustration.ValidationStatus);
        Assert.Equal(0, illustration.AttemptCount);
        Assert.Null(illustration.LastValidationReason);
        var audio = uow.Items<MediaAsset>().Single(x => x.Id == 41);
        Assert.Equal(MediaStatus.Ready, audio.Status);
        Assert.Equal("ready.mp3", audio.Url);
        Assert.Equal("Pending", progress.JobStatus);
        Assert.Null(progress.ErrorCode);
    }

    [Fact]
    public async Task ProcessNext_TwoBeatsInOneParagraph_ProducesTwoImagesAndPreservesAudioText()
    {
        var uow = Seed();
        var text = "The fox jumps and waves.\n\nThe rabbit smiles.";
        uow.Items<StoryVersion>().Single().Content = text;
        uow.Seed(new StoryScene
        {
            Id = 30,
            StoryVersionId = 10,
            SceneIndex = 0,
            SceneText = text,
            TextRangeStart = 0,
            TextRangeEnd = text.Length
        });
        var tts = new RecordingTtsProvider();
        var service = Create(uow, tts: tts, planner: new FixedBeatPlanner([
            new(1, 0, 13, "The fox jumps"),
            new(2, 14, 24, "The fox waves")]), options: new() { IllustrationsPerSceneWithoutInteractions = 3 });

        var result = await service.RunPackageAsync();

        Assert.True(result.Success);
        Assert.Equal(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
        Assert.Equal(2, uow.Items<IllustrationBeat>().Count);
        Assert.Equal(2, uow.Items<MediaAsset>().Count(x => x.Type == MediaType.Illustration));
        Assert.Equal(new[] { text }, tts.Inputs);
        var package = await service.GetPackageAsync(1, 1);
        Assert.Equal(new[] { 1, 2 }, package.Scenes.Single().Illustrations.Select(x => x.BeatOrder));
        Assert.Equal(2, (await service.GetProgressAsync(1, 1)).RequiredIllustrations);
    }

    [Fact]
    public async Task ProcessNext_InvalidBeatPlan_FallsBackToOneSceneImage()
    {
        var uow = Seed();
        var service = Create(uow, planner: new FixedBeatPlanner([
            new(1, 0, 1, "A"), new(2, 0, 1, "B"),
            new(3, 0, 1, "C"), new(4, 0, 1, "D")]));

        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Equal(2, uow.Items<IllustrationBeat>().Count); // one fallback beat for each scene
    }

    [Fact]
    public async Task ProcessNext_InvalidBeatOffset_FallsBackToWholeSceneImage()
    {
        var uow = Seed();
        var service = Create(uow, planner: new FixedBeatPlanner([new(1, 0, 999, "Outside text")]));

        Assert.True((await service.RunPackageAsync()).Success);
        Assert.All(uow.Items<IllustrationBeat>(), beat =>
        {
            Assert.Equal(0, beat.StartOffset);
            Assert.Equal(uow.Items<StoryScene>().Single(scene => scene.Id == beat.StorySceneId).SceneText.Length,
                beat.EndOffset);
        });
    }

    [Fact]
    public async Task ProcessNext_ThreeBeats_AllReadyBeforeStoryReady()
    {
        var uow = Seed();
        var text = "The fox jumps, waves, and smiles.";
        uow.Items<StoryVersion>().Single().Content = text;
        uow.Seed(new StoryScene
        {
            Id = 30,
            StoryVersionId = 10,
            SceneIndex = 0,
            SceneText = text,
            TextRangeStart = 0,
            TextRangeEnd = text.Length
        });
        var service = Create(uow, planner: new FixedBeatPlanner([
            new(1, 0, 13, "Jumping"), new(2, 14, 20, "Waving"), new(3, 21, text.Length, "Smiling")]), options: new() { IllustrationsPerSceneWithoutInteractions = 3 });

        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Equal(3, uow.Items<IllustrationBeat>().Count);
        Assert.Equal(3, (await service.GetProgressAsync(1, 1)).ReadyIllustrations);
        Assert.Equal(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task ProcessNext_SecondBeatFails_FirstReadyImageCannotCompleteStory()
    {
        var uow = Seed();
        var text = "The fox jumps and waves.";
        uow.Items<StoryVersion>().Single().Content = text;
        uow.Seed(new StoryScene
        {
            Id = 30,
            StoryVersionId = 10,
            SceneIndex = 0,
            SceneText = text,
            TextRangeStart = 0,
            TextRangeEnd = text.Length
        });
        var service = Create(uow, image: new FailSecondImageProvider(), planner: new FixedBeatPlanner([
            new(1, 0, 13, "Jumping"), new(2, 14, text.Length, "Waving")]), options: new() { IllustrationsPerSceneWithoutInteractions = 3 });

        Assert.False((await service.RunPackageAsync()).Success);
        Assert.Equal(StoryStatus.MediaProcessing, uow.Items<Story>().Single().Status);
        Assert.Single(uow.Items<MediaAsset>(), x => x.Type == MediaType.Illustration && x.Status == MediaStatus.Ready);
        Assert.Equal(2, (await service.GetProgressAsync(1, 1)).RequiredIllustrations);
    }

    [Fact]
    public async Task RegenerateBeat_OnlyRecreatesSelectedImageAndUsesNewPath()
    {
        var uow = Seed();
        var image = new CountingImageProvider();
        var storage = new RecordingMediaStorage();
        var tts = new RecordingTtsProvider();
        var service = Create(uow, image: image, storage: storage, tts: tts);
        Assert.True((await service.RunPackageAsync()).Success);
        var beats = uow.Items<IllustrationBeat>().OrderBy(x => x.Id).ToArray();
        var other = uow.Items<MediaAsset>().Single(x => x.IllustrationBeatId == beats[1].Id);
        var otherUrl = other.Url;
        var firstPath = storage.UploadedPaths.First(p => p.Contains("scene-0-beat-1-"));

        await service.RegenerateIllustrationBeatAsync(1, 1, beats[0].Id, RegenerationRequest(uow));
        Assert.Equal(StoryStatus.MediaProcessing, uow.Items<Story>().Single().Status);
        Assert.True((await service.RunPackageAsync()).Success);

        Assert.Equal(3, image.Calls);
        Assert.Equal(2, tts.Inputs.Count);
        Assert.Equal(otherUrl, other.Url);
        Assert.NotEqual(firstPath, storage.UploadedPaths.Last(p => p.Contains("scene-0-beat-1-")));
        Assert.Equal(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task RegenerateBeat_FromAnotherStory_IsRejected()
    {
        var uow = Seed();
        var service = Create(uow);
        Assert.True((await service.RunPackageAsync()).Success);
        uow.Seed(new StoryScene { Id = 90, StoryVersionId = 99, SceneText = "Other", TextRangeEnd = 5 });
        uow.Seed(new IllustrationBeat
        {
            Id = 91,
            StorySceneId = 90,
            BeatOrder = 1,
            StartOffset = 0,
            EndOffset = 5,
            VisualFocus = "Other"
        });
        await Assert.ThrowsAnyAsync<Exception>(() => service.RegenerateIllustrationBeatAsync(1, 1, 91, RegenerationRequest(uow)));
        Assert.Equal(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task RegenerateBeat_FromOldVersion_IsRejected()
    {
        var uow = Seed();
        var service = Create(uow);
        Assert.True((await service.RunPackageAsync()).Success);
        var current = uow.Items<StoryVersion>().Single();
        current.IsCurrent = false;
        uow.Seed(new StoryVersion { Id = 99, StoryId = 1, VersionNo = 2, IsCurrent = true, Content = "New" });
        var oldBeatId = uow.Items<IllustrationBeat>().First().Id;

        await Assert.ThrowsAnyAsync<Exception>(() => service.RegenerateIllustrationBeatAsync(1, 1, oldBeatId, RegenerationRequest(uow)));
    }

    [Fact]
    public async Task Readiness_TwoBeats_RequiresBothImagesAndAudio()
    {
        var uow = new StoryReviewServiceTests.FakeUnitOfWork();
        uow.Seed(new UserAccount { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        uow.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Status = ChildProfileStatus.Active });
        uow.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, ConsentRecorded = true, ConsentRecordedAt = DateTime.UtcNow, ConsentPolicyVersion = 1 });
        uow.Seed(new StoryScene { Id = 30, StoryVersionId = 10, SceneIndex = 0, SceneText = "A B", TextRangeEnd = 3 });
        uow.Seed(new IllustrationBeat { Id = 31, StorySceneId = 30, BeatOrder = 1, StartOffset = 0, EndOffset = 1, VisualFocus = "A" });
        uow.Seed(new IllustrationBeat { Id = 32, StorySceneId = 30, BeatOrder = 2, StartOffset = 2, EndOffset = 3, VisualFocus = "B" });
        uow.Seed(new StorySegment { Id = 33, StorySceneId = 30, SegmentOrder = 1, StartOffset = 0, EndOffset = 3, TextContent = "A B" });
        uow.Seed(new MediaAsset
        {
            Id = 40,
            StoryVersionId = 10,
            StorySceneId = 30,
            IllustrationBeatId = 31,
            Type = MediaType.Illustration,
            Status = MediaStatus.Ready,
            ValidationStatus = ValidationStatus.Passed
        });
        uow.Seed(new MediaAsset
        {
            Id = 41,
            StoryVersionId = 10,
            StorySceneId = 30,
            IllustrationBeatId = 32,
            Type = MediaType.Illustration,
            Status = MediaStatus.Failed
        });
        uow.Seed(new MediaAsset
        {
            Id = 42,
            StoryVersionId = 10,
            StorySceneId = 30,
            StorySegmentId = 33,
            Type = MediaType.TtsAudio,
            Status = MediaStatus.Ready
        });
        var readiness = new MediaReadinessService(uow);

        var incomplete = await readiness.CheckAsync(10, 1);
        Assert.False(incomplete.IsReady);
        Assert.Equal(2, incomplete.RequiredIllustrations);
        Assert.Equal(1, incomplete.ReadyIllustrations);
        Assert.Equal(new[] { 32 }, incomplete.MissingIllustrationBeatIds);

        var second = uow.Items<MediaAsset>().Single(x => x.Id == 41);
        second.Status = MediaStatus.Ready;
        second.ValidationStatus = ValidationStatus.Passed;
        Assert.True((await readiness.CheckAsync(10, 1)).IsReady);
    }

    [Fact]
    public async Task ProcessNext_VersionChangesAfterFinalUpload_CannotFinalizeReady()
    {
        var uow = Seed();
        var service = Create(uow, storage: new SwitchVersionAfterLastAudioStorage(uow));

        var result = await service.RunPackageAsync();

        Assert.False(result.Success);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Equal(StoryStatus.MediaProcessing, uow.Items<Story>().Single().Status);
        Assert.NotEqual(GenerationJobStatus.Completed, uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GeneratedPackageWaitsForOwnerConfirmationAndReplayIsIdempotent(bool creator)
    {
        var store = Seed();
        if (creator)
        {
            store.Items<Story>().Single().Scope = StoryScope.Creator;
            store.Items<Story>().Single().ChildProfileId = null;
            store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        }
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var pending = await service.GetProgressAsync(1, 1);
        Assert.True(pending.IsGenerated);
        Assert.True(pending.IsAwaitingConfirmation);
        Assert.False(pending.IsReady);
        Assert.False(pending.IsConfirmed);
        var paths = store.Items<MediaAsset>().Select(x => x.Url).ToArray();
        var result = await service.ConfirmAsync(1, 1, new(10, pending.PackageRevision));
        Assert.True(result.IsReady);
        Assert.True(result.IsConfirmed);
        Assert.Equal(1, result.ConfirmedByUserId);
        Assert.NotNull(result.ConfirmedAt);
        Assert.Equal(result, await service.ConfirmAsync(1, 1, new(10, pending.PackageRevision)));
        Assert.Single(store.Items<StoryVersion>());
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        Assert.Equal(paths, store.Items<MediaAsset>().Select(x => x.Url).ToArray());
        var package = await service.GetPackageAsync(1, 1);
        Assert.All(package.Scenes.SelectMany(x => x.Audio), x => Assert.StartsWith("https://media.test/", x.Url));
    }

    [Fact]
    public async Task StorytellingPackage_CreatorStoryWithoutScenes_StillNeedsScenes()
    {
        var store = Seed();
        store.Items<Story>().Single().Status = StoryStatus.MediaReview;
        var service = StorytellingService(store, Mock.Of<IChildProfileAccessGuard>());
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.GenerateAsync(1, 1));
        Assert.Equal("STORYTELLING_SCENES_NOT_READY", error.Message);
        Assert.Empty(store.Items<StoryScene>());
    }

    [Fact]
    public async Task StorytellingPackage_SynthesizesEachDistinctTextOnceAndSharesTheAudio()
    {
        var store = Seed();
        store.Items<Story>().Single().Status = StoryStatus.MediaReview;
        string[] texts =
        [
            "Cáo Nhỏ và Sóc Đuôi Xù đi tìm bác Cú Mèo trong khu rừng đêm. Chiếc đèn đom đóm bỗng tắt sáng.",
            "Bác Cú Mèo mở chiếc hộp gỗ dưới gốc cây cổ thụ. Rừng đêm lại bừng sáng và mọi người reo vui.",
            "Cáo Nhỏ cảm ơn bác Cú Mèo rồi cùng Sóc Đuôi Xù về nhà. Hai bạn hẹn mai lại cùng nhau đi chơi."
        ];
        for (var i = 0; i < texts.Length; i++)
        {
            store.Seed(new StoryScene { Id = 300 + i, StoryVersionId = 10, SceneIndex = i, SceneText = texts[i] });
            store.Seed(new StorySegment { Id = 400 + i, StorySceneId = 300 + i, SegmentOrder = 0, TextContent = texts[i] });
        }
        var tts = new RecordingTtsProvider();
        var storage = new RecordingMediaStorage();
        var service = new StorytellingPackageService(store, tts, new PassingAudioQualityGate(),
            new MediaGenerationOptions { EnableStorytellingAudio = true, StorytellingAudioConcurrency = 1 }, storage,
            NullLogger<StorytellingPackageService>.Instance);

        var package = await service.GenerateAsync(1, 1);

        var items = package.Items;
        Assert.Equal(28, items.Count);
        Assert.All(items, item => Assert.Equal("Ready", item.AudioStatus));
        var distinctTexts = items.Select(x => x.Text).Distinct(StringComparer.Ordinal).Count();
        Assert.True(distinctTexts < items.Count);
        Assert.Equal(distinctTexts, tts.Inputs.Count);
        Assert.Equal(distinctTexts, storage.UploadedPaths.Count);
        Assert.All(items.GroupBy(x => x.Text), group =>
            Assert.Single(group.Select(x => x.AudioUrl).Distinct(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task StorytellingPackage_UploadFailurePreservesOtherAudioAndRetriesOnlyFailedText()
    {
        var store = Seed();
        store.Items<Story>().Single().Status = StoryStatus.MediaReview;
        var text = FoxSceneTexts[0];
        store.Seed(new StoryScene { Id = 300, StoryVersionId = 10, SceneIndex = 0, SceneText = text });
        store.Seed(new StorySegment { Id = 400, StorySceneId = 300, SegmentOrder = 0, TextContent = text });
        var tts = new RecordingTtsProvider();
        var storage = new RecordingMediaStorage { FailNextUpload = true };
        var service = new StorytellingPackageService(store, tts, new PassingAudioQualityGate(),
            new MediaGenerationOptions { EnableStorytellingAudio = true, StorytellingAudioConcurrency = 1 }, storage,
            NullLogger<StorytellingPackageService>.Instance);

        var partial = await service.GenerateAsync(1, 1);
        var failed = Assert.Single(partial.Items, item => item.AudioStatus == "Failed");
        var ready = partial.Items.Where(item => item.AudioStatus == "Ready").ToList();
        Assert.NotEmpty(ready);
        tts.Inputs.Clear();

        var retried = await service.GenerateAsync(1, 1);
        Assert.Equal(failed.Text, Assert.Single(tts.Inputs));
        Assert.All(retried.Items, item => Assert.Equal("Ready", item.AudioStatus));
        Assert.All(ready, old => Assert.Equal(old.AudioUrl, retried.Items.Single(item => item.ItemId == old.ItemId).AudioUrl));
    }

    [Fact]
    public async Task StorytellingPackage_SynthesizesDistinctTextsInParallelUpToTheLimitAndKeepsItemOrder()
    {
        var store = Seed();
        store.Items<Story>().Single().Status = StoryStatus.MediaReview;
        string[] texts =
        [
            "Cáo Nhỏ và Sóc Đuôi Xù đi tìm bác Cú Mèo trong khu rừng đêm. Chiếc đèn đom đóm bỗng tắt sáng.",
            "Bác Cú Mèo mở chiếc hộp gỗ dưới gốc cây cổ thụ. Rừng đêm lại bừng sáng và mọi người reo vui.",
            "Cáo Nhỏ cảm ơn bác Cú Mèo rồi cùng Sóc Đuôi Xù về nhà. Hai bạn hẹn mai lại cùng nhau đi chơi."
        ];
        for (var i = 0; i < texts.Length; i++)
        {
            store.Seed(new StoryScene { Id = 300 + i, StoryVersionId = 10, SceneIndex = i, SceneText = texts[i] });
            store.Seed(new StorySegment { Id = 400 + i, StorySceneId = 300 + i, SegmentOrder = 0, TextContent = texts[i] });
        }
        var tts = new ConcurrencyTrackingTtsProvider();
        var service = new StorytellingPackageService(store, tts, new PassingAudioQualityGate(),
            new MediaGenerationOptions { EnableStorytellingAudio = true, StorytellingAudioConcurrency = 3 },
            new MissingObjectStorage("none"), NullLogger<StorytellingPackageService>.Instance);

        var package = await service.GenerateAsync(1, 1);

        Assert.Equal(3, tts.MaxInFlight);
        Assert.Equal(14, tts.Calls);
        var expectedOrder = Enumerable.Range(0, texts.Length).SelectMany(i =>
            StorytellingAudioCatalog.BuildPartsForScene(
                    store.Items<StoryScene>().Single(s => s.SceneIndex == i),
                    [store.Items<StorySegment>().Single(s => s.StorySceneId == 300 + i)], false)
                .Select(spec => StorytellingAudioCatalog.BuildItemId(i, spec.PartKey)));
        Assert.Equal(expectedOrder, package.Items.Select(x => x.ItemId));
        Assert.All(package.Items, item => Assert.Equal("Ready", item.AudioStatus));
    }

    private static readonly string[] FoxSceneTexts =
    [
        "Cáo Nhỏ và Sóc Đuôi Xù đi tìm bác Cú Mèo trong khu rừng đêm. Chiếc đèn đom đóm bỗng tắt sáng.",
        "Bác Cú Mèo mở chiếc hộp gỗ dưới gốc cây cổ thụ. Rừng đêm lại bừng sáng và mọi người reo vui.",
        "Cáo Nhỏ cảm ơn bác Cú Mèo rồi cùng Sóc Đuôi Xù về nhà. Hai bạn hẹn mai lại cùng nhau đi chơi."
    ];

    private sealed class StubResponseAuthor(Func<StorytellingSceneBrief, AuthoredSceneResponses?> answer) : IStorytellingResponseAuthor
    {
        public List<StorytellingSceneBrief> Briefs { get; } = [];

        public Task<AuthoredSceneResponses?> AuthorAsync(StorytellingSceneBrief brief, CancellationToken ct = default)
        {
            lock (Briefs) Briefs.Add(brief);
            return Task.FromResult(answer(brief));
        }
    }

    private static AuthoredSceneResponses FoxAuthored(string character = "Cáo Nhỏ") => new(
        "Em đang cảm thấy thế nào?",
        "Cáo Nhỏ và Sóc đi tìm bác Cú Mèo.",
        null,
        [new AuthoredQuestion(["Cáo Nhỏ đi tìm ai?"], "Cáo Nhỏ đi tìm bác Cú Mèo trong khu rừng đêm.")],
        [new AuthoredCharacter(character, [], $"{character} là bạn nhỏ trong rừng.")]);

    /// <summary>Truyện Creator đã duyệt và đang công khai: phiên bản đã nộp duyệt nhưng chưa có gói hội thoại.</summary>
    private static void Publish(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        store.Items<UserAccount>().Single(user => user.Id == 1).Role = UserRole.ContentCreator;
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.ChildProfileId = null;
        story.Status = StoryStatus.Ready;
        story.IsPublished = true;
        store.Items<StoryVersion>().Single().Moderation.ReviewStatus = VersionReviewStatus.Approved;
        store.Seed(new ModerationItem
        {
            Id = 900, StoryId = 1, StoryVersionId = 10, ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Approved
        });
    }

    [Fact]
    public async Task StorytellingPackage_PublishedCreatorStory_CanStillBeReviewedAndConfirmedOnce()
    {
        var service = FoxPackageService(null, aiEnabled: false, Publish);

        var draft = await service.GenerateAsync(1, 1);
        var confirmed = await service.ConfirmAsync(1, 1, new(10, draft.PackageRevision));

        Assert.True(confirmed.IsConfirmed);
        var locked = await Assert.ThrowsAsync<ConflictException>(() => service.GenerateAsync(1, 1));
        Assert.Equal("STORYTELLING_PACKAGE_ALREADY_CONFIRMED", locked.Message);
    }

    [Theory]
    [InlineData("trash", "STORY_IN_TRASH")]
    [InlineData("rejected", "CREATOR_PUBLICATION_LOCKED")]
    [InlineData("removed", "STORY_REMOVED_AND_LOCKED")]
    [InlineData("removal-open", "CREATOR_PUBLICATION_LOCKED")]
    [InlineData("review-open", "CREATOR_PUBLICATION_LOCKED")]
    public async Task StorytellingPackage_StoryHeldByModeration_StaysLocked(string state, string error)
    {
        var service = FoxPackageService(null, aiEnabled: false, store =>
        {
            Publish(store);
            var story = store.Items<Story>().Single();
            if (state == "trash") story.TrashedAt = DateTime.UtcNow;
            if (state == "rejected") story.Status = StoryStatus.Rejected;
            if (state == "removed") story.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
            if (state.EndsWith("-open", StringComparison.Ordinal))
                store.Seed(new ModerationItem
                {
                    Id = 901, StoryId = 1, StoryVersionId = 10, Status = ModerationItemStatus.Pending,
                    ItemType = state == "removal-open" ? ModerationItemType.PublicStoryRemoval : ModerationItemType.PublicStoryReview
                });
        });

        var locked = await Assert.ThrowsAsync<ConflictException>(() => service.GenerateAsync(1, 1));

        Assert.Equal(error, locked.Message);
    }

    private static StorytellingPackageService FoxPackageService(
        IStorytellingResponseAuthor? author, bool aiEnabled, Action<StoryReviewServiceTests.FakeUnitOfWork>? arrange = null)
    {
        var store = Seed();
        store.Items<Story>().Single().Status = StoryStatus.MediaReview;
        for (var i = 0; i < FoxSceneTexts.Length; i++)
        {
            store.Seed(new StoryScene { Id = 300 + i, StoryVersionId = 10, SceneIndex = i, SceneText = FoxSceneTexts[i] });
            store.Seed(new StorySegment { Id = 400 + i, StorySceneId = 300 + i, SegmentOrder = 0, TextContent = FoxSceneTexts[i] });
        }
        arrange?.Invoke(store);

        return new StorytellingPackageService(store, new RecordingTtsProvider(), new PassingAudioQualityGate(),
            new MediaGenerationOptions
            {
                EnableStorytellingAudio = true, StorytellingAudioConcurrency = 2, EnableAiStorytellingResponses = aiEnabled
            },
            new RecordingMediaStorage(), NullLogger<StorytellingPackageService>.Instance, responseAuthor: author);
    }

    [Fact]
    public async Task StorytellingPackage_AiAuthorFlagOff_KeepsTemplateItems()
    {
        var author = new StubResponseAuthor(_ => FoxAuthored());

        var package = await FoxPackageService(author, aiEnabled: false).GenerateAsync(1, 1);

        Assert.Empty(author.Briefs);
        Assert.Equal(28, package.Items.Count);
        Assert.All(package.Items, item => Assert.Equal(StorytellingAudioCatalog.OriginTemplate, item.Origin));
    }

    [Fact]
    public async Task StorytellingPackage_AiAuthor_GivesEachSceneOnlyPriorAndCurrentText()
    {
        var author = new StubResponseAuthor(_ => null);

        await FoxPackageService(author, aiEnabled: true).GenerateAsync(1, 1);

        Assert.Equal(3, author.Briefs.Count);
        var second = Assert.Single(author.Briefs, b => b.SceneIndex == 1);
        Assert.Equal(FoxSceneTexts[1], second.SceneText);
        Assert.Equal([FoxSceneTexts[0]], second.PriorScenesText);
        Assert.DoesNotContain(author.Briefs.Where(b => b.SceneIndex < 2).SelectMany(b => b.PriorScenesText.Append(b.SceneText)),
            text => text == FoxSceneTexts[2]);
        Assert.Equal("Bác Cú Mèo mở chiếc hộp gỗ dưới gốc cây cổ thụ.", second.SceneTextBeforeInvite);
    }

    [Fact]
    public async Task StorytellingPackage_AiInviteAboutPartNotYetHeardAtInviteTime_FallsBackToTemplate()
    {
        var author = new StubResponseAuthor(brief => brief.SceneIndex == 1
            ? FoxAuthored() with { Invite = "Em có muốn cùng mọi người reo vui không?" }
            : null);

        var package = await FoxPackageService(author, aiEnabled: true).GenerateAsync(1, 1);

        Assert.Equal(StorytellingAudioCatalog.OriginTemplate, Assert.Single(package.Items, i => i.ItemId == "s1-invite").Origin);
    }

    [Fact]
    public async Task StorytellingPackage_AiAuthor_AddsQuestionAndCharacterItemsWithOrigin()
    {
        var author = new StubResponseAuthor(brief => brief.SceneIndex == 0 ? FoxAuthored() : null);

        var package = await FoxPackageService(author, aiEnabled: true).GenerateAsync(1, 1);

        var qa = Assert.Single(package.Items, i => i.ItemId == "s0-qa1");
        Assert.Equal(["Cáo Nhỏ đi tìm ai?"], qa.MatchPhrases);
        Assert.Equal(StorytellingAudioCatalog.OriginAi, qa.Origin);
        Assert.Equal("Ready", qa.AudioStatus);
        Assert.Single(package.Items, i => i.ItemId == "s0-char1");
        Assert.Equal(StorytellingAudioCatalog.OriginAi, Assert.Single(package.Items, i => i.ItemId == "s0-invite").Origin);
        Assert.Equal(StorytellingAudioCatalog.OriginTemplate, Assert.Single(package.Items, i => i.ItemId == "s0-explain").Origin);
        Assert.Equal(StorytellingAudioCatalog.OriginTemplate, Assert.Single(package.Items, i => i.ItemId == "s1-invite").Origin);
    }

    [Fact]
    public async Task StorytellingPackage_AiAuthorFailsForOneScene_ThatSceneUsesTemplates()
    {
        var author = new StubResponseAuthor(brief => brief.SceneIndex == 1
            ? throw new HttpRequestException("down")
            : FoxAuthored());

        var package = await FoxPackageService(author, aiEnabled: true).GenerateAsync(1, 1);

        Assert.All(package.Items.Where(i => i.SceneIndex == 1), i => Assert.Equal(StorytellingAudioCatalog.OriginTemplate, i.Origin));
        Assert.Equal(StorytellingAudioCatalog.OriginAi, Assert.Single(package.Items, i => i.ItemId == "s0-recap").Origin);
    }

    [Fact]
    public async Task StorytellingPackage_AiAuthor_DeduplicatesCharactersAcrossScenes()
    {
        var author = new StubResponseAuthor(brief => brief.SceneIndex is 0 or 2 ? FoxAuthored() : null);

        var package = await FoxPackageService(author, aiEnabled: true).GenerateAsync(1, 1);

        var character = Assert.Single(package.Items, i => i.PartKey.StartsWith(StorytellingAudioCatalog.CharacterPrefix, StringComparison.Ordinal));
        Assert.Equal("s0-char1", character.ItemId);
    }

    [Fact]
    public async Task StorytellingPackage_DeleteItem_RemovesQuestionButNotRequiredParts()
    {
        var service = FoxPackageService(new StubResponseAuthor(brief => brief.SceneIndex == 0 ? FoxAuthored() : null), aiEnabled: true);
        var draft = await service.GenerateAsync(1, 1);

        var afterDelete = await service.DeleteItemAsync(1, 1, "s0-qa1");

        Assert.DoesNotContain(afterDelete.Items, i => i.ItemId == "s0-qa1");
        Assert.Equal(draft.PackageRevision + 1, afterDelete.PackageRevision);
        var required = await Assert.ThrowsAsync<BadRequestException>(() => service.DeleteItemAsync(1, 1, "s0-recap"));
        Assert.Equal("STORYTELLING_ITEM_NOT_DELETABLE", required.Message);
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteItemAsync(1, 1, "s0-qa9"));

        var confirmed = await service.ConfirmAsync(1, 1, new(10, afterDelete.PackageRevision));
        var locked = await Assert.ThrowsAsync<ConflictException>(() => service.DeleteItemAsync(1, 1, "s0-char1"));
        Assert.Equal("STORYTELLING_PACKAGE_ALREADY_CONFIRMED", locked.Message);
        Assert.True(confirmed.IsConfirmed);
    }

    private static async Task<(StorytellingPackageService Service, StorytellingPackageDto Confirmed)> ConfirmedFoxPackage(
        Func<StorytellingSceneBrief, AuthoredSceneResponses?>? author = null, Action<StoryReviewServiceTests.FakeUnitOfWork>? arrange = null)
    {
        var service = FoxPackageService(
            new StubResponseAuthor(author ?? (brief => brief.SceneIndex == 0 ? FoxAuthored() : null)), aiEnabled: true, arrange);
        var draft = await service.GenerateAsync(1, 1);
        return (service, await service.ConfirmAsync(1, 1, new(10, draft.PackageRevision)));
    }

    [Fact]
    public async Task StorytellingPackage_Reopen_LetsTheAuthorEditWhileChildrenKeepTheConfirmedVersion()
    {
        var (service, confirmed) = await ConfirmedFoxPackage(arrange: Publish);

        var reopened = await service.ReopenAsync(1, 1);
        Assert.False(reopened.IsConfirmed);
        Assert.True(reopened.HasLiveVersion);
        Assert.Equal(confirmed.PackageRevision + 1, reopened.PackageRevision);

        await service.UpdateItemAsync(1, 1, "s0-qa1", new("Cáo Nhỏ đi tìm bác Cú Mèo đó em."));
        await service.DeleteItemAsync(1, 1, "s0-char1");
        var fact = await service.AddFactAsync(1, 1, new("Event", "Đèn tắt", "Chiếc đèn đom đóm bỗng tắt sáng.", ["đèn"], [400]));
        await service.DeleteFactAsync(1, 1, fact.Facts![0].FactId);
        var served = await service.LoadApprovedForVersionAsync(1, 10);
        Assert.Equal(confirmed.PackageRevision, served!.PackageRevision);
        Assert.Equal("Cáo Nhỏ đi tìm bác Cú Mèo trong khu rừng đêm.", served.Items.Single(i => i.ItemId == "s0-qa1").Text);
        Assert.Contains(served.Items, i => i.ItemId == "s0-char1");

        var ready = await service.RegenerateItemAsync(1, 1, "s0-qa1");
        var again = await service.ConfirmAsync(1, 1, new(10, ready.PackageRevision));
        Assert.False(again.HasLiveVersion);
        served = await service.LoadApprovedForVersionAsync(1, 10);
        Assert.Equal(again.PackageRevision, served!.PackageRevision);
        Assert.Null(served.Approved);
    }

    [Fact]
    public async Task StorytellingPackage_RewriteAfterReopen_StillServesTheConfirmedVersion()
    {
        var (service, confirmed) = await ConfirmedFoxPackage();
        await service.ReopenAsync(1, 1);

        var rewritten = await service.GenerateAsync(1, 1);

        Assert.True(rewritten.HasLiveVersion);
        Assert.Equal(confirmed.PackageRevision, (await service.LoadApprovedForVersionAsync(1, 10))!.PackageRevision);
    }

    [Fact]
    public async Task StorytellingPackage_Reopen_NeedsAConfirmedPackage()
    {
        var service = FoxPackageService(null, aiEnabled: false);
        Assert.Equal("STORYTELLING_PACKAGE_MISSING", (await Assert.ThrowsAsync<ConflictException>(() => service.ReopenAsync(1, 1))).Message);
        await service.GenerateAsync(1, 1);
        Assert.Equal("STORYTELLING_PACKAGE_NOT_CONFIRMED", (await Assert.ThrowsAsync<ConflictException>(() => service.ReopenAsync(1, 1))).Message);
    }

    [Fact]
    public async Task StorytellingPackage_AddQuestion_AppendsAVoicedItemNextToTheSceneQuestions()
    {
        var (service, _) = await ConfirmedFoxPackage();
        var reopened = await service.ReopenAsync(1, 1);

        var added = await service.AddQuestionAsync(1, 1,
            new(300, ["Chiếc đèn đom đóm bị làm sao?", " Chiếc đèn đom đóm bị làm sao? "], "Chiếc đèn đom đóm bỗng tắt sáng đó em."));

        Assert.Equal(reopened.Items.Count + 1, added.Items.Count);
        var item = Assert.Single(added.Items, i => i.ItemId == "s0-qa2");
        Assert.Equal(("Ready", StorytellingAudioCatalog.OriginManual, 300), (item.AudioStatus, item.Origin, item.SceneId));
        Assert.Equal(["Chiếc đèn đom đóm bị làm sao?"], item.MatchPhrases);
        Assert.Equal("s0-qa1", added.Items[added.Items.ToList().IndexOf(item) - 1].ItemId);
        Assert.True((await service.ConfirmAsync(1, 1, new(10, added.PackageRevision))).IsConfirmed);
    }

    [Theory]
    [InlineData(300, "Vì sao?", "Vì đêm tối lắm em.")]
    [InlineData(300, "Cáo Nhỏ đang đi tìm ai?", "Bác Cú Mèo.")]
    [InlineData(999, "Chiếc đèn đom đóm bị làm sao?", "Đèn tắt rồi.")]
    public async Task StorytellingPackage_AddQuestion_RejectsWhatTheStorytellerCouldNeverMatch(int sceneId, string phrase, string answer)
    {
        var (service, _) = await ConfirmedFoxPackage();
        await service.ReopenAsync(1, 1);

        await Assert.ThrowsAnyAsync<AppException>(() => service.AddQuestionAsync(1, 1, new(sceneId, [phrase], answer)));
    }

    [Fact]
    public async Task StorytellingPackage_AddQuestion_IsLockedWhileConfirmed()
    {
        var (service, _) = await ConfirmedFoxPackage();
        var locked = await Assert.ThrowsAsync<ConflictException>(() => service.AddQuestionAsync(1, 1,
            new(300, ["Chiếc đèn đom đóm bị làm sao?"], "Chiếc đèn tắt sáng.")));
        Assert.Equal("STORYTELLING_PACKAGE_ALREADY_CONFIRMED", locked.Message);
    }

    [Fact]
    public async Task StorytellingPackage_UpdateItem_ChangesHowTheChildMayAsk_WithoutLosingTheVoice()
    {
        var service = FoxPackageService(new StubResponseAuthor(brief => brief.SceneIndex == 0 ? FoxAuthored() : null), aiEnabled: true);
        var draft = await service.GenerateAsync(1, 1);
        var text = draft.Items.Single(i => i.ItemId == "s0-qa1").Text;

        var updated = await service.UpdateItemAsync(1, 1, "s0-qa1", new(text, ["Cáo Nhỏ đi tìm ai?", "Cáo Nhỏ tìm người nào thế?"]));

        var item = updated.Items.Single(i => i.ItemId == "s0-qa1");
        Assert.Equal(2, item.MatchPhrases!.Count);
        Assert.Equal("Ready", item.AudioStatus);
        await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateItemAsync(1, 1, "s0-recap", new("Tóm tắt.", ["Cáo Nhỏ đi đâu?"])));
    }

    [Fact]
    public async Task StorytellingPackage_SuggestQuestions_KeepsEditedItemsAndAddsOnlyNewOnes()
    {
        var briefs = new List<StorytellingSceneBrief>();
        var (service, _) = await ConfirmedFoxPackage(brief =>
        {
            lock (briefs) briefs.Add(brief);
            if (brief.SceneIndex != 0) return null;
            return brief.ExistingQuestions is null ? FoxAuthored() : FoxAuthored() with
            {
                Questions =
                [
                    new AuthoredQuestion(["Cáo Nhỏ đang đi tìm ai?"], "Cáo Nhỏ đi tìm bác Cú Mèo."),
                    new AuthoredQuestion(["Cáo Nhỏ đi cùng với ai?"], "Cáo Nhỏ đi cùng Sóc Đuôi Xù.")
                ]
            };
        });
        await service.ReopenAsync(1, 1);
        var edited = await service.UpdateItemAsync(1, 1, "s0-recap", new("Câu tóm tắt tôi tự sửa."));

        var suggested = await service.SuggestQuestionsAsync(1, 1);

        Assert.Equal("Câu tóm tắt tôi tự sửa.", suggested.Items.Single(i => i.ItemId == "s0-recap").Text);
        Assert.Equal(edited.Items.Count + 1, suggested.Items.Count);
        Assert.Equal(["Cáo Nhỏ đi cùng với ai?"], suggested.Items.Single(i => i.ItemId == "s0-qa2").MatchPhrases);
        Assert.Contains(briefs, b => b.ExistingQuestions?.Contains("Cáo Nhỏ đi tìm ai?") == true);
    }

    [Fact]
    public async Task StorytellingPackage_SuggestQuestions_SaysSoWhenTheAuthorIsOff()
    {
        var service = FoxPackageService(null, aiEnabled: false);
        await service.GenerateAsync(1, 1);
        Assert.Equal("STORYTELLING_QUESTION_SUGGESTION_UNAVAILABLE",
            (await Assert.ThrowsAsync<ConflictException>(() => service.SuggestQuestionsAsync(1, 1))).Message);
    }

    [Fact]
    public async Task StorytellingPackage_UnansweredQuestions_CountsKindsPerScene_OfThisStoryOnly()
    {
        static TelemetryLog Turn(int id, int storyId, int sceneId, string? kind, int daysAgo = 1) => new()
        {
            Id = id, EventType = TelemetryEventType.StorytellingTurn, OccurredAt = DateTime.UtcNow.AddDays(-daysAgo),
            ReadingSession = new ReadingSession { Id = id, StoryId = storyId },
            EventPayload = System.Text.Json.JsonSerializer.Serialize(new { sceneId, unansweredKind = kind })
        };
        var service = FoxPackageService(null, aiEnabled: false, store =>
        {
            store.Seed(Turn(1, 1, 301, "WHERE"));
            store.Seed(Turn(2, 1, 301, "WHERE"));
            store.Seed(Turn(3, 1, 300, "COLOR"));
            store.Seed(Turn(4, 1, 300, null));
            store.Seed(Turn(5, 2, 300, "WHO"));
            store.Seed(Turn(6, 1, 777, "WHO"));
            store.Seed(Turn(7, 1, 300, "WHO", daysAgo: 400));
        });

        var report = await service.GetUnansweredAsync(1, 1);

        Assert.Equal([new(301, 1, "WHERE", 2), new(300, 0, "COLOR", 1)], report);
    }

    private static (StorytellingPackageService Service, StoryReviewServiceTests.FakeUnitOfWork Store) StorytellingPackageForOneScene()
    {
        var store = Seed();
        store.Items<Story>().Single().Status = StoryStatus.MediaReview;
        const string text = "Cáo Nhỏ và Sóc Đuôi Xù đi tìm bác Cú Mèo trong khu rừng đêm. Chiếc đèn đom đóm bỗng tắt sáng.";
        store.Seed(new StoryScene { Id = 300, StoryVersionId = 10, SceneIndex = 0, SceneText = text });
        store.Seed(new StorySegment { Id = 400, StorySceneId = 300, SegmentOrder = 0, TextContent = text });
        var service = new StorytellingPackageService(store, new RecordingTtsProvider(), new PassingAudioQualityGate(),
            new MediaGenerationOptions { EnableStorytellingAudio = true, StorytellingAudioConcurrency = 1 },
            new RecordingMediaStorage(), NullLogger<StorytellingPackageService>.Instance);
        return (service, store);
    }

    [Fact]
    public async Task StorytellingPackage_ConfirmNeedsTheCurrentRevisionAndThenLocksThePackage()
    {
        var (service, _) = StorytellingPackageForOneScene();
        var draft = await service.GenerateAsync(1, 1);
        Assert.False(draft.IsConfirmed);
        Assert.Null(await service.LoadApprovedForVersionAsync(1, 10));

        var stale = await Assert.ThrowsAsync<ConflictException>(() =>
            service.ConfirmAsync(1, 1, new(10, draft.PackageRevision + 1)));
        Assert.Equal("STALE_STORYTELLING_PACKAGE", stale.Message);
        var wrongVersion = await Assert.ThrowsAsync<ConflictException>(() =>
            service.ConfirmAsync(1, 1, new(11, draft.PackageRevision)));
        Assert.Equal("STALE_STORYTELLING_PACKAGE", wrongVersion.Message);

        var confirmed = await service.ConfirmAsync(1, 1, new(10, draft.PackageRevision));
        Assert.True(confirmed.IsConfirmed);
        Assert.Equal(1, confirmed.ConfirmedByUserId);
        Assert.NotNull(confirmed.ConfirmedAt);
        Assert.NotNull(await service.LoadApprovedForVersionAsync(1, 10));

        var itemId = confirmed.Items[0].ItemId;
        foreach (var locked in new Func<Task>[]
                 {
                     () => service.UpdateItemAsync(1, 1, itemId, new("Lời mới.")),
                     () => service.RegenerateItemAsync(1, 1, itemId),
                     () => service.GenerateAsync(1, 1),
                     () => service.ConfirmAsync(1, 1, new(10, confirmed.PackageRevision))
                 })
        {
            var error = await Assert.ThrowsAsync<ConflictException>(locked);
            Assert.Equal("STORYTELLING_PACKAGE_ALREADY_CONFIRMED", error.Message);
        }
    }

    [Fact]
    public async Task StorytellingPackage_EditedTextBlocksConfirmUntilItsAudioIsRegenerated()
    {
        var (service, _) = StorytellingPackageForOneScene();
        var draft = await service.GenerateAsync(1, 1);
        var item = draft.Items[0];

        var edited = await service.UpdateItemAsync(1, 1, item.ItemId, new("  Em có muốn nghe tiếp không nào?  "));
        var editedItem = edited.Items.Single(x => x.ItemId == item.ItemId);
        Assert.Equal("Em có muốn nghe tiếp không nào?", editedItem.Text);
        Assert.Equal("Stale", editedItem.AudioStatus);
        Assert.Null(editedItem.AudioUrl);
        Assert.Equal(draft.PackageRevision + 1, edited.PackageRevision);
        var incomplete = await Assert.ThrowsAsync<ConflictException>(() =>
            service.ConfirmAsync(1, 1, new(10, edited.PackageRevision)));
        Assert.Equal("STORYTELLING_PACKAGE_INCOMPLETE", incomplete.Message);

        var regenerated = await service.RegenerateItemAsync(1, 1, item.ItemId);
        Assert.Equal("Ready", regenerated.Items.Single(x => x.ItemId == item.ItemId).AudioStatus);
        Assert.Equal(edited.PackageRevision + 1, regenerated.PackageRevision);
        Assert.True((await service.ConfirmAsync(1, 1, new(10, regenerated.PackageRevision))).IsConfirmed);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task StorytellingPackage_RejectsBlankOrTooLongItemText(string? text)
    {
        var (service, _) = StorytellingPackageForOneScene();
        var draft = await service.GenerateAsync(1, 1);
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.UpdateItemAsync(1, 1, draft.Items[0].ItemId, new(text ?? new string('a', 301))));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.UpdateItemAsync(1, 1, "st:missing", new("Lời hợp lệ.")));
    }

    [Fact]
    public async Task StorytellingPackage_EditedText_PassesTheSameSafetyCheckAsNewText()
    {
        var (service, _) = StorytellingPackageForOneScene();
        var draft = await service.GenerateAsync(1, 1);
        Assert.Null(StorytellingResponseValidator.CleanText(UnsafeAnswer));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.UpdateItemAsync(1, 1, draft.Items[0].ItemId, new(UnsafeAnswer)));
    }

    [Theory]
    [InlineData("Nhím Nâu lấy dao đâm chết bạn.", "đâm chết")]
    [InlineData("Nhím Nâu buồn quá nên TỰ  TỬ.", "tự tử")]
    [InlineData("Bạn ấy tự làm đau mình.", "tự làm đau")]
    [InlineData("Sói bị giết, rồi hết truyện.", "giết")]
    public async Task StorytellingPackage_ViolentOrSelfHarmText_IsRefusedEverywhereTheCreatorCanType(string text, string word)
    {
        var (service, store) = StorytellingPackageForOneScene();
        var draft = await service.GenerateAsync(1, 1);
        var sceneId = store.Items<StoryScene>().Single().Id;
        Assert.Null(StorytellingResponseValidator.CleanText(text));
        Assert.Null(StorytellingFactValidator.CleanText(text, 300));

        var edited = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateItemAsync(1, 1, draft.Items[0].ItemId, new(text)));
        var answer = await Assert.ThrowsAsync<BadRequestException>(() => service.AddQuestionAsync(1, 1, new(sceneId, ["Pin Vuông làm đồng hồ gì?"], text)));
        var phrase = await Assert.ThrowsAsync<BadRequestException>(() => service.AddQuestionAsync(1, 1, new(sceneId, [text], "Pin Vuông rất vui.")));

        // Nói rõ chữ nào để người tạo biết mà sửa.
        Assert.All([edited, answer, phrase], error => Assert.Contains($"“{word}”", error.Message));
    }

    [Theory]
    [InlineData("Cây đâm chồi nảy lộc.")]
    [InlineData("Bé không đánh nhau với bạn.")]
    [InlineData("Bạn cắt tay áo cho búp bê.")]
    [InlineData("Ông nội đã mất, bé nhớ ông lắm.")]
    public void StorytellingPackage_OrdinaryStoryWords_AreKept(string text) =>
        Assert.Equal(text, StorytellingResponseValidator.CleanText(text));

    private const string UnsafeAnswer = "Pin Vuông làm đồng hồ, liên hệ lienhe@example.com.";

    [Fact]
    public async Task StorytellingPackage_SceneTextChangedAfterGeneration_IsNotApprovedForChildren()
    {
        var (service, store) = StorytellingPackageForOneScene();
        var draft = await service.GenerateAsync(1, 1);
        await service.ConfirmAsync(1, 1, new(10, draft.PackageRevision));

        store.Items<StoryScene>().Single().SceneText = "Một nội dung cảnh khác hẳn sau khi gói đã được duyệt xong rồi nhé các em.";

        Assert.Null(await service.LoadApprovedForVersionAsync(1, 10));
    }

    [Fact]
    public async Task PackagePreview_MissingStorageObject_LeavesOnlyThatItemWithoutUrl()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        Assert.True((await Create(store).RunPackageAsync()).Success);
        var audioPaths = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio && x.Url != null)
            .Select(x => x.Url!).ToArray();
        Assert.NotEmpty(audioPaths);
        var missing = audioPaths[0];

        var package = await Create(store, storage: new MissingObjectStorage(missing)).GetPackageAsync(1, 1);

        var audio = package.Scenes.SelectMany(x => x.Audio).ToArray();
        Assert.Contains(audio, x => x.Status == "Ready" && x.Url == null);
        Assert.All(audio.Where(x => x.Url != null), x => Assert.StartsWith("https://media.test/", x.Url));
        Assert.Equal(audio.Length - 1, audio.Count(x => x.Url != null));
    }

    [Fact]
    public async Task PackagePreview_SignsLinksInParallelAndKeepsEachLinkOnItsItem()
    {
        var (store, confirm, _) = CreatorManualMediaTests.Setup();
        await confirm.ConfirmAsync(1, 1, new(10, "rev1"));
        Assert.True((await Create(store).RunPackageAsync()).Success);
        var storage = new ParallelOnlyStorage();

        var package = await Create(store, storage: storage).GetPackageAsync(1, 1);

        Assert.InRange(storage.MaxInFlight, 2, 8);
        var paths = store.Items<MediaAsset>().ToDictionary(x => x.Id, x => x.Url);
        var links = package.Scenes.SelectMany(x => x.Audio.Select(a => (a.AssetId, a.Url))
            .Concat(x.Illustrations.Select(i => (i.AssetId, i.Url)))).ToArray();
        Assert.NotEmpty(links);
        Assert.All(links, x => Assert.Equal($"https://media.test/{paths[x.AssetId!.Value]}?token=test", x.Url));
    }

    [Fact]
    public async Task ConfirmRejectsStaleVersionRevisionAndActiveJob()
    {
        var (store, queue, _) = CreatorManualMediaTests.Setup();
        await queue.ConfirmAsync(1, 1, new(10, "rev1"));
        var service = Create(store);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => service.ConfirmAsync(1, 1, new(10, 1)));
        Assert.True((await service.RunPackageAsync()).Success);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => service.ConfirmAsync(1, 1, new(11, 1)));
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => service.ConfirmAsync(1, 1, new(10, 9)));
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.NotFoundException>(() => service.ConfirmAsync(2, 1, new(10, 1)));
        Assert.Null(store.Items<StoryVersion>().Single().MediaState.MediaConfirmedAt);
    }

    [Fact]
    public async Task ConfirmRejectsIncompleteMediaAndRevokedParentPermission()
    {
        var store = Seed();
        var guard = new Mock<IChildProfileAccessGuard>();
        var service = Create(store, supervision: guard.Object);
        Assert.True((await service.RunPackageAsync()).Success);
        var asset = store.Items<MediaAsset>().First();
        asset.Status = MediaStatus.Failed;
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => service.ConfirmAsync(1, 1, new(10, 1)));
        asset.Status = MediaStatus.Ready;
        guard.Setup(x => x.EnsureOwnerAsync(1, 1, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoryPlatform.Application.Common.Exceptions.ForbiddenException());
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ForbiddenException>(() => service.ConfirmAsync(1, 1, new(10, 1)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompletedMediaPackage_ConsumesTheHeldStoryCredit_OnlyWhenCreditsAreTracked(bool tracked)
    {
        var store = Seed();
        store.Items<Story>().Single().Source = StorySource.Manual;
        var usage = new CreditUsage
        {
            Id = 700, UserId = 1, LotId = 1, Amount = 1, StoryId = 1, Reason = CreditUsageReason.StoryRequest
        };
        store.Seed(usage);
        var service = Create(store, tokenQuota: tracked
            ? new Mock<StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService>().Object
            : null);

        Assert.True((await service.RunPackageAsync()).Success);

        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
        Assert.Equal(tracked, usage.ConsumedAt.HasValue);
    }

    [Fact]
    public async Task RegenerateAudioInvalidatesConfirmationAndKeepsOtherFiles()
    {
        var store = Seed();
        var storage = new RecordingMediaStorage();
        var service = Create(store, storage: storage);
        Assert.True((await service.RunPackageAsync()).Success);
        await service.ConfirmAsync(1, 1, new(10, 1));
        var target = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);
        var oldPath = target.Url;
        var other = store.Items<MediaAsset>().Where(x => x.Id != target.Id).Select(x => x.Url).ToArray();
        await service.RegenerateSegmentAudioAsync(1, 1, target.StorySegmentId!.Value, new(10, 1, true, "regenerate-audio"));
        Assert.Equal(2, store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision);
        Assert.Null(store.Items<StoryVersion>().Single().MediaState.MediaConfirmedAt);
        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Equal(oldPath, target.Url);
        Assert.False(target.IsCurrent);
        Assert.NotEqual(oldPath, store.Items<MediaAsset>().Single(x => x.ReplacesMediaAssetId == target.Id).Url);
        Assert.Equal(other, store.Items<MediaAsset>().Where(x => x.Id != target.Id && x.ReplacesMediaAssetId != target.Id).Select(x => x.Url).ToArray());
        Assert.False((await service.GetProgressAsync(1, 1)).IsReady);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => service.ConfirmAsync(1, 1, new(10, 1)));
        Assert.True((await service.ConfirmAsync(1, 1, new(10, 2))).IsReady);
    }

    [Fact]
    public async Task NarrationPreviewUsesCanonicalSegmentAndRestoresPreviousAudioBeforeConfirmation()
    {
        var store = Seed();
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, options: new() { EnableNarrationPreview = true });
        Assert.True((await service.RunPackageAsync()).Success);
        var previous = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);
        var segment = store.Items<StorySegment>().Single(x => x.Id == previous.StorySegmentId);

        await service.RegenerateSegmentAudioAsync(1, 1, segment.Id, new(10, 1, false, "preview-audio", true));
        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Equal(segment.TextContent, Assert.Single(tts.DirectedInputs));
        var scenes = store.Items<StoryScene>().Where(x => x.StoryVersionId == previous.StoryVersionId && !x.IsDeleted).ToList();
        var scene = scenes.Single(x => x.Id == segment.StorySceneId);
        Assert.Equal(
            NarrationDirection.ForScene(segment.TextContent, scene.SceneText, scenes.Min(x => x.SceneIndex) == scene.SceneIndex,
                scenes.Max(x => x.SceneIndex) == scene.SceneIndex),
            Assert.Single(tts.Directions));
        var review = await service.GetPackageAsync(1, 1);
        var audio = review.Scenes.SelectMany(scene => scene.Audio).Single(x => x.SegmentId == segment.Id);
        Assert.True(audio.IsNarrationPreview);
        Assert.True(review.IsAwaitingConfirmation);

        var restored = await service.KeepCurrentAsync(1, 1, audio.AssetId!.Value, new("discard-preview", 10, review.PackageRevision));
        Assert.True(previous.IsCurrent);
        Assert.Equal(review.PackageRevision + 1, restored.PackageRevision);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.ConfirmAsync(1, 1, new(10, review.PackageRevision)));
        Assert.True((await service.ConfirmAsync(1, 1, new(10, restored.PackageRevision))).IsReady);
    }

    [Fact]
    public void NarrationDirection_AlwaysKeepsCanonicalTextRulesAndChildSafeTone()
    {
        var direction = NarrationDirection.ForScene("Bạn Thỏ đi dạo.", "Bạn Thỏ đi dạo.", isFirstScene: false, isLastScene: false);

        Assert.Contains("giọng kể nhất quán", direction);
        Assert.Contains("6 đến 10 tuổi", direction);
        Assert.DoesNotContain("Bạn Thỏ", direction);
        Assert.DoesNotContain("mở đầu", direction);
        Assert.DoesNotContain("phần kết", direction);
        Assert.True(direction.Length <= NarrationDirection.MaxLength);
    }

    [Theory]
    [InlineData("Thỏ con run run nhìn chiếc hộp tối om.", "hồi hộp")]
    [InlineData("Gấu nhỏ ngồi khóc vì nhớ mẹ.", "buồn")]
    [InlineData("Ôi, thật bất ngờ, chiếc hộp trống rỗng!", "bất ngờ")]
    [InlineData("Cả khu rừng reo hò và cười vang.", "vui")]
    public void NarrationDirection_FollowsTheMoodOfTheSegment(string segment, string expectedMood)
    {
        var direction = NarrationDirection.ForScene(segment, segment, isFirstScene: false, isLastScene: false);

        Assert.Contains($"Đoạn này {expectedMood}", direction);
    }

    [Fact]
    public void NarrationDirection_PrefersSegmentMoodOverSceneAndUsesWholeWordsOnly()
    {
        var calm = NarrationDirection.ForScene("Thỏ bước tiếp.", "Thỏ sợ hãi. Thỏ bước tiếp.", false, false);
        var wordInsideAnother = NarrationDirection.ForScene("Cây rung rinh trong gió.", "Cây rung rinh trong gió.", false, false);

        Assert.DoesNotContain("Đoạn này", calm);
        Assert.DoesNotContain("hồi hộp", wordInsideAnother);
    }

    [Theory]
    [InlineData("Thỏ hỏi: “Ai đấy?”")]
    [InlineData("Thỏ hỏi: \"Ai đấy?\"")]
    [InlineData("- Ai đấy? - Thỏ hỏi.")]
    public void NarrationDirection_AsksForADistinctCharacterToneOnDialogue(string segment)
    {
        var direction = NarrationDirection.ForScene(segment, segment, false, false);

        Assert.Contains("lời thoại", direction);
    }

    [Fact]
    public void NarrationDirection_MarksOpeningAndEndingScenes()
    {
        Assert.Contains("mở đầu", NarrationDirection.ForScene("Ngày xưa.", "Ngày xưa.", isFirstScene: true, isLastScene: false));
        Assert.Contains("phần kết", NarrationDirection.ForScene("Hết.", "Hết.", isFirstScene: false, isLastScene: true));
    }

    [Fact]
    public void NarrationDirectionFromPlan_RendersFieldsAfterBaseAndKeepsLimit()
    {
        var d = NarrationDirection.FromPlan(new("hồi hộp", "chậm dần", "ngừng trước câu cuối", ["tối om"], "Thỏ nói khẽ"),
            "Khu rừng tối om. Thỏ nói: “Ai đó?”", isFirstScene: false, isLastScene: false)!;

        Assert.StartsWith("Kể tự nhiên, ấm áp cho trẻ 6 đến 10 tuổi", d);
        Assert.Contains("hồi hộp", d);
        Assert.Contains("chậm dần", d);
        Assert.Contains("ngừng trước câu cuối", d);
        Assert.Contains("“tối om”", d);
        Assert.Contains("Thỏ nói khẽ", d);
        Assert.True(d.Length <= NarrationDirection.MaxLength);
    }

    [Fact]
    public void NarrationDirectionFromPlan_DropsEmphasisNotInSegmentAndCapsAtThree()
    {
        var d = NarrationDirection.FromPlan(new(null, null, null, ["mèo", "rồng", "cá", "chim", "gà"], null),
            "Mèo, cá, chim và gà chơi.", false, false)!;

        Assert.DoesNotContain("rồng", d);
        Assert.Contains("“mèo”", d);
        Assert.Contains("“chim”", d);
        Assert.DoesNotContain("“gà”", d);
    }

    [Fact]
    public void NarrationDirectionFromPlan_StripsInstructionCharactersAndCapsFieldLength()
    {
        var d = NarrationDirection.FromPlan(new("[cười] \"vui\" <b>" + new string('a', 200), null, null, null, null), "Vui.", false, false)!;

        Assert.DoesNotContain("[", d);
        Assert.DoesNotContain("\"", d);
        Assert.DoesNotContain("<", d);
        Assert.DoesNotContain(new string('a', NarrationDirection.MaxPlanFieldLength), d);
    }

    [Fact]
    public void NarrationDirectionFromPlan_ReturnsNullWhenNothingUsable() =>
        Assert.Null(NarrationDirection.FromPlan(new(" ", null, "", ["không có"], null), "Thỏ đi.", false, false));

    [Fact]
    public void NarrationDirectionFromPlan_KeepsOpeningAndEndingHints()
    {
        Assert.Contains("mở đầu", NarrationDirection.FromPlan(new("vui", null, null, null, null), "Ngày xưa.", true, false));
        Assert.Contains("phần kết", NarrationDirection.FromPlan(new("êm", null, null, null, null), "Hết.", false, true));
    }

    private sealed class StubNarrationDirector(Func<NarrationDirectorRequest, NarrationPlan?> answer) : INarrationDirector
    {
        public int Calls { get; private set; }
        public NarrationDirectorRequest? LastRequest { get; private set; }

        public Task<NarrationPlan?> DirectAsync(NarrationDirectorRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(answer(request));
        }
    }

    private sealed class SlowNarrationDirector(TimeSpan delay, NarrationPlan plan) : INarrationDirector
    {
        public async Task<NarrationPlan?> DirectAsync(NarrationDirectorRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, CancellationToken.None);
            return plan;
        }
    }

    [Fact]
    public async Task AiNarrationDirector_SlowDirectorDoesNotConsumeTheTtsTimeout()
    {
        var store = Seed();
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, director: new SlowNarrationDirector(TimeSpan.FromMilliseconds(1500), new("vui", null, null, null, null)),
            options: new()
            {
                EnableNarrationPreview = true, EnableAiNarrationDirector = true, AssetMaxAttempts = 1,
                Audio = new() { ProviderTimeoutSeconds = 1 }
            });
        Assert.True((await service.RunPackageAsync()).Success);
        var previous = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);

        await service.RegenerateSegmentAudioAsync(1, 1, previous.StorySegmentId!.Value, new(10, 1, false, "slow-director", true));

        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Single(tts.Directions);
        Assert.Equal(MediaStatus.Ready, store.Items<MediaAsset>().Single(x => x.ReplacesMediaAssetId == previous.Id).Status);
    }

    private sealed record PreviewRun(
        StoryPlatform.Application.Features.MediaGeneration.Services.MediaGenerationService Service, RecordingTtsProvider Tts,
        StorySegment Segment, string RuleDirection, bool IsFirst, bool IsLast, bool Success, MediaAsset? Preview);

    private static async Task<PreviewRun> RunNarrationPreviewAsync(INarrationDirector? director, bool aiEnabled)
    {
        var store = Seed();
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, director: director,
            options: new() { EnableNarrationPreview = true, EnableAiNarrationDirector = aiEnabled });
        Assert.True((await service.RunPackageAsync()).Success);
        var previous = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);
        var segment = store.Items<StorySegment>().Single(x => x.Id == previous.StorySegmentId);
        var scenes = store.Items<StoryScene>().Where(x => x.StoryVersionId == previous.StoryVersionId && !x.IsDeleted).ToList();
        var scene = scenes.Single(x => x.Id == segment.StorySceneId);
        var isFirst = scenes.Min(x => x.SceneIndex) == scene.SceneIndex;
        var isLast = scenes.Max(x => x.SceneIndex) == scene.SceneIndex;

        await service.RegenerateSegmentAudioAsync(1, 1, segment.Id, new(10, 1, false, "preview-audio", true));
        var success = (await service.RunPackageAsync()).Success;
        var preview = store.Items<MediaAsset>().SingleOrDefault(x => x.ReplacesMediaAssetId == previous.Id);
        return new(service, tts, segment, NarrationDirection.ForScene(segment.TextContent, scene.SceneText, isFirst, isLast),
            isFirst, isLast, success, preview);
    }

    private static System.Text.Json.JsonElement PreviewMetadata(MediaAsset? preview) =>
        System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(preview?.ValidationResultJson)).RootElement;

    [Fact]
    public async Task AiNarrationDirector_PlanIsUsedForPreviewAndRecordedOnAsset()
    {
        var plan = new NarrationPlan("vui tươi", "hơi nhanh", null, null, null);
        var director = new StubNarrationDirector(_ => plan);

        var run = await RunNarrationPreviewAsync(director, aiEnabled: true);

        Assert.True(run.Success);
        var expected = NarrationDirection.FromPlan(plan, run.Segment.TextContent, run.IsFirst, run.IsLast);
        Assert.NotNull(expected);
        Assert.Equal(expected, Assert.Single(run.Tts.Directions));
        Assert.Equal(run.Segment.TextContent, Assert.Single(run.Tts.DirectedInputs));
        Assert.Equal(run.Segment.TextContent, director.LastRequest!.SegmentText);
        var metadata = PreviewMetadata(run.Preview);
        Assert.Equal("ai", metadata.GetProperty("narrationDirectionSource").GetString());
        Assert.Equal(expected, metadata.GetProperty("narrationDirection").GetString());
        Assert.Equal(1, metadata.GetProperty("narrationPreviewVersion").GetInt32());
        Assert.Equal("test-voice-v1", metadata.GetProperty("previewProviderFingerprint").GetString());
        var review = await run.Service.GetPackageAsync(1, 1);
        Assert.True(review.Scenes.SelectMany(s => s.Audio).Single(x => x.SegmentId == run.Segment.Id).IsNarrationPreview);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("throw")]
    [InlineData("empty")]
    [InlineData("timeout")]
    public async Task AiNarrationDirector_UnavailableFallsBackToRuleDirection(string mode)
    {
        var director = new StubNarrationDirector(_ => mode switch
        {
            "throw" => throw new HttpRequestException("boom"),
            "timeout" => throw new TaskCanceledException("director budget elapsed"),
            "empty" => new NarrationPlan(" ", null, null, ["không-có-trong-đoạn"], null),
            _ => null
        });

        var run = await RunNarrationPreviewAsync(director, aiEnabled: true);

        Assert.True(run.Success);
        Assert.Equal(1, director.Calls);
        Assert.Equal(run.RuleDirection, Assert.Single(run.Tts.Directions));
        Assert.Equal("rule", PreviewMetadata(run.Preview).GetProperty("narrationDirectionSource").GetString());
    }

    [Fact]
    public async Task AiNarrationDirector_FlagOffNeverCallsDirector()
    {
        var director = new StubNarrationDirector(_ => new("vui", null, null, null, null));

        var run = await RunNarrationPreviewAsync(director, aiEnabled: false);

        Assert.True(run.Success);
        Assert.Equal(0, director.Calls);
        Assert.Equal(run.RuleDirection, Assert.Single(run.Tts.Directions));
        Assert.Equal("rule", PreviewMetadata(run.Preview).GetProperty("narrationDirectionSource").GetString());
    }

    [Fact]
    public async Task AiNarrationDirector_NotUsedForNormalAudio()
    {
        var director = new StubNarrationDirector(_ => new("vui", null, null, null, null));
        var tts = new RecordingTtsProvider();
        var service = Create(Seed(), tts: tts, director: director,
            options: new() { EnableNarrationPreview = true, EnableAiNarrationDirector = true });

        Assert.True((await service.RunPackageAsync()).Success);

        Assert.Equal(0, director.Calls);
        Assert.Empty(tts.Directions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task NarrationPreviewRejectsDisabledOrConfirmedPackages(bool enabled, bool confirmed)
    {
        var store = Seed();
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, options: new() { EnableNarrationPreview = enabled });
        Assert.True((await service.RunPackageAsync()).Success);
        if (confirmed) await service.ConfirmAsync(1, 1, new(10, 1));
        var previous = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);

        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.RegenerateSegmentAudioAsync(1, 1, previous.StorySegmentId!.Value, new(10, 1, confirmed, "preview-unavailable", true)));
        Assert.Contains("NARRATION_PREVIEW_UNAVAILABLE", error.Message);
        Assert.Empty(tts.DirectedInputs);
        Assert.DoesNotContain(store.Items<MediaAsset>(), asset => asset.ReplacesMediaAssetId == previous.Id);
    }

    [Fact]
    public async Task RegenerateAudio_AfterTwoCountedRegenerations_IsRejected_AndProgressShowsTheLimits()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var target = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);
        var versionId = target.StoryVersionId;
        // Hai lần sinh lại audio đã xong và một lần bị lỗi (không tính); một ảnh đã sinh lại.
        foreach (var (type, status) in new[]
                 {
                     (MediaType.TtsAudio, MediaStatus.Ready), (MediaType.TtsAudio, MediaStatus.Ready),
                     (MediaType.TtsAudio, MediaStatus.Failed), (MediaType.Illustration, MediaStatus.Ready)
                 })
        {
            store.Seed(new MediaAsset
            {
                StoryVersionId = versionId, Type = type, Status = status, IsCurrent = false, ReplacesMediaAssetId = target.Id,
                ReplacementResolvedAt = DateTime.UtcNow
            });
        }

        var progress = await service.GetProgressAsync(1, 1);
        Assert.Equal((2, 2, 0), (progress.AudioRegeneration!.Used, progress.AudioRegeneration.Limit, progress.AudioRegeneration.Remaining));
        Assert.Equal((1, 3, 2), (progress.ImageRegeneration!.Used, progress.ImageRegeneration.Limit, progress.ImageRegeneration.Remaining));

        var revision = store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision;
        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.RegenerateSegmentAudioAsync(1, 1, target.StorySegmentId!.Value, new(10, revision, false, "regenerate-audio-over-limit")));
        Assert.StartsWith("REGENERATION_LIMIT_REACHED", error.Message);
        Assert.Equal(4, store.Items<MediaAsset>().Count(x => x.ReplacesMediaAssetId == target.Id));
    }

    [Fact]
    public async Task LegacyReadyPackageIsPreservedUntilRegeneration()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        store.Items<Story>().Single().Status = StoryStatus.Ready;
        store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision = 0;
        var progress = await service.GetProgressAsync(1, 1);
        Assert.True(progress.IsReady);
        var beat = store.Items<IllustrationBeat>().First();
        await service.RegenerateIllustrationBeatAsync(1, 1, beat.Id, new(10, 0, true, "regenerate-legacy"));
        Assert.Equal(1, store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision);
        Assert.False((await service.GetProgressAsync(1, 1)).IsReady);
    }

    [Fact]
    public async Task ConcurrentConfirmAndRegenerateCannotApplyToTheSameObservedPackage()
    {
        var store = new ParentAuthoringTestStore();
        store.Items<UserAccount>().Single(x => x.Id == 1).Role = UserRole.ContentCreator;
        store.Items<Story>().Add(new Story { Id = 1, AuthorUserId = 1, Scope = StoryScope.Creator, Source = StorySource.Ai, Status = StoryStatus.MediaReview });
        store.Items<StoryVersion>().Add(new StoryVersion
        {
            Id = 10,
            StoryId = 1,
            IsCurrent = true,
            Content = "Story",
            MediaState = new StoryVersionMediaState
            {
                MediaPackageRevision = 1
            }
        });
        store.Items<StoryGenerationJob>().Add(new StoryGenerationJob
        {
            Id = 20,
            StoryId = 1,
            StoryVersionId = 10,
            Operation = GenerationJobOperation.GenerateMediaPackage,
            Status = GenerationJobStatus.Completed
        });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readiness = new Mock<IMediaReadinessService>();
        readiness.Setup(x => x.CheckAsync(10, null, It.IsAny<CancellationToken>())).Returns(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return new MediaReadinessResult(true, 1, 1, 1, 1, [], [], [], []);
        });
        var service = Create(store.Uow.Object, readiness: readiness.Object);
        var confirmation = service.ConfirmAsync(1, 1, new(10, 1));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var regeneration = Create(store.Uow.Object).RegenerateIllustrationBeatAsync(1, 1, 999, new(10, 1, false, "regenerate-race"));
        release.SetResult();
        Assert.True((await confirmation.WaitAsync(TimeSpan.FromSeconds(10))).IsReady);
        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() => regeneration.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("STALE_MEDIA_PACKAGE", error.Message);
        Assert.Equal(StoryStatus.Ready, store.Items<Story>().Single().Status);
    }

    [Theory]
    [InlineData(true, StoryStatus.Ready, true, true)]
    [InlineData(true, StoryStatus.MediaReview, true, true)]
    [InlineData(false, StoryStatus.Ready, true, false)]
    [InlineData(true, StoryStatus.Ready, false, false)]
    [InlineData(true, StoryStatus.MediaProcessing, true, false)]
    public async Task MediaProgress_StorytellingAvailable_FollowsFlagStatusAndScenes(
        bool flagEnabled, StoryStatus status, bool hasScenes, bool expected)
    {
        var store = Seed();
        store.Items<Story>().Single().Status = status;
        var readiness = new Mock<IMediaReadinessService>();
        readiness.Setup(x => x.CheckAsync(10, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaReadinessResult(status == StoryStatus.Ready, hasScenes ? 1 : 0, 0, 0, 0, [], [], [], []));

        var progress = await Create(store, readiness: readiness.Object, options: new() { EnableStorytellingAudio = flagEnabled })
            .GetProgressAsync(1, 1);

        Assert.Equal(expected, progress.StorytellingAvailable);
    }

    [Theory]
    [InlineData(true, StoryStatus.Ready, true, true, true)]
    [InlineData(true, StoryStatus.MediaReview, false, true, true)]
    [InlineData(true, StoryStatus.MediaReview, true, true, true)]
    [InlineData(false, StoryStatus.Ready, true, true, false)]
    [InlineData(true, StoryStatus.Ready, true, false, false)]
    [InlineData(true, StoryStatus.MediaProcessing, false, true, false)]
    public async Task MediaPackage_CanPrepareStorytelling_FollowsFlagStatusAndScenes(
        bool flagEnabled, StoryStatus status, bool mediaConfirmed, bool hasScenes, bool expected)
    {
        var store = Seed();
        store.Items<Story>().Single().Status = status;
        var version = store.Items<StoryVersion>().Single();
        if (mediaConfirmed)
        {
            version.MediaState.MediaPackageRevision = 1;
            version.MediaState.ConfirmedMediaPackageRevision = 1;
            version.MediaState.MediaConfirmedByUserId = 1;
            version.MediaState.MediaConfirmedAt = DateTime.UtcNow;
        }
        if (hasScenes)
        {
            store.Seed(new StoryScene
            {
                Id = 100,
                StoryVersionId = version.Id,
                SceneIndex = 0,
                SceneText = "Cảnh mở đầu"
            });
        }

        var readiness = new Mock<IMediaReadinessService>();
        readiness.Setup(x => x.CheckAsync(version.Id, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaReadinessResult(status == StoryStatus.Ready, hasScenes ? 1 : 0, 0, 0, 0, [], [], [], []));

        var package = await Create(store, readiness: readiness.Object, options: new() { EnableStorytellingAudio = flagEnabled })
            .GetPackageAsync(1, 1);

        Assert.Equal(expected, package.CanPrepareStorytelling);
    }

    private static RegenerateMediaRequest RegenerationRequest(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        var v = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        return new(v.Id, v.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(v), Guid.NewGuid().ToString("N"));
    }

    internal static MediaGenerationService Create(
        StoryPlatform.Application.Abstractions.Persistence.IUnitOfWork uow,
        IImageGenerationProvider? image = null,
        ITtsProvider? tts = null,
        IMediaStorage? storage = null,
        IMediaAlignmentEvaluator? evaluator = null,
        IAudioQualityGate? audioGate = null,
        RecordingFinalizer? finalizer = null,
        IIllustrationBeatPlanner? planner = null,
        IMediaReadinessService? readiness = null, IChildProfileAccessGuard? supervision = null,
        Microsoft.Extensions.Logging.ILogger<MediaGenerationService>? logger = null, MediaGenerationOptions? options = null,
        ISceneSegmentationProvider? segmenter = null,
        StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService? tokenQuota = null,
        IPictureObjectLocator? locator = null, IAudioWordAligner? aligner = null, INarrationDirector? director = null,
        IMediaContextExtractor? extractor = null)
    {
        var evaluatorImpl = evaluator ?? new PassingEvaluator();
        var clock = new MediaTestPump.Clock();
        var recorder = finalizer ?? new RecordingFinalizer();
        recorder.Uow = uow;
        var service = new MediaGenerationService(
            uow,
            new MediaContextBuilder(),
            new StoryBlockParser(),
            segmenter ?? new ParagraphSceneSegmentationProvider(),
            new SceneCoverageValidator(),
            new SceneSpecificationBuilder(),
            planner ?? new SingleBeatPlanner(),
            image ?? new PassingImageProvider(),
            tts ?? new RecordingTtsProvider(),
            storage ?? new RecordingMediaStorage(),
            (IMediaAlignmentEvaluator)evaluatorImpl,
            (IMediaSafetyEvaluator)evaluatorImpl,
            audioGate ?? new PassingAudioQualityGate(),
            new StorySegmentService(),
            recorder,
            readiness ?? new MediaReadinessService(uow),
            options ?? new MediaGenerationOptions { AssetMaxAttempts = 3, JobLeaseMinutes = 5 },
            logger ?? NullLogger<MediaGenerationService>.Instance, supervision ?? new Mock<IChildProfileAccessGuard>().Object, clock, new CreatorMediaUploadValidator(),
            tokenQuota: tokenQuota, pictureObjectLocator: locator, audioWordAligner: aligner, narrationDirector: director,
            contextExtractor: extractor);
        MediaTestPump.Register(service, uow, clock);
        return service;
    }

    private sealed class SingleBeatPlanner : IIllustrationBeatPlanner
    {
        public Task<IReadOnlyList<IllustrationBeatSelection>> PlanAsync(
            IllustrationBeatPlanRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IllustrationBeatSelection>>([
                new(1, 0, request.SceneText.Length, "Main visual moment")]);
    }

    // Giả lập AI gom cả truyện vào một scene.
    private sealed class WholeStorySegmenter : ISceneSegmentationProvider
    {
        public Task<IReadOnlyList<SceneSelection>> SegmentAsync(
            SceneSegmentationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SceneSelection>>([
                new SceneSelection(0, request.Blocks.Select(x => x.BlockId).ToArray(), "whole story")]);
    }

    private sealed class FixedBeatPlanner(IReadOnlyList<IllustrationBeatSelection> beats) : IIllustrationBeatPlanner
    {
        public Task<IReadOnlyList<IllustrationBeatSelection>> PlanAsync(
            IllustrationBeatPlanRequest request, CancellationToken cancellationToken = default) => Task.FromResult(beats);
    }

    private sealed class CountingImageProvider : IImageGenerationProvider
    {
        public int Calls { get; private set; }
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    private sealed class FailSecondImageProvider : IImageGenerationProvider
    {
        private int _calls;
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            if (++_calls > 1) throw new PermanentMediaGenerationException("IMAGE_PROVIDER_TEST_FAILURE");
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    internal static StoryReviewServiceTests.FakeUnitOfWork Seed()
    {
        var uow = new StoryReviewServiceTests.FakeUnitOfWork();
        uow.Seed(new UserAccount { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        uow.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Age = 10, AgeBand = AgeBand.Age_9_10, Status = ChildProfileStatus.Active });
        uow.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, ConsentRecorded = true, ConsentRecordedAt = DateTime.UtcNow, ConsentPolicyVersion = 1 });
        // General media fixtures use age 10, whose listening set is not built yet.
        // Listening-specific tests explicitly configure the age-6 story and interactions.
        uow.Seed(new Story { Id = 1, AuthorUserId = 1, ChildProfileId = 1, AgeBand = "9-10", OutputMode = StoryOutputMode.ReadingMediaOnly, Status = StoryStatus.Approved });
        uow.Seed(new StoryVersion
        {
            Id = 10,
            StoryId = 1,
            VersionNo = 1,
            IsCurrent = true,
            Title = "Story",
            Content = "A\n\nB"
        });
        uow.Seed(new StoryGenerationJob
        {
            Id = 20,
            StoryId = 1,
            StoryVersionId = 10,
            BaseStoryVersionId = 10,
            Operation = GenerationJobOperation.GenerateMediaPackage,
            Stage = JobStage.MediaPending,
            Status = GenerationJobStatus.Pending,
            MaxAttempts = 3,
            ConcurrencyToken = "initial"
        });
        return uow;
    }

    private sealed class PassingImageProvider : IImageGenerationProvider
    {
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
    }

    private sealed class FlakyImageProvider : IImageGenerationProvider
    {
        public int Calls { get; private set; }
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls == 1) throw new InvalidOperationException("temporary");
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    private sealed class ContextRemovingImageProvider : IImageGenerationProvider
    {
        private readonly StoryReviewServiceTests.FakeUnitOfWork _unitOfWork;
        public ContextRemovingImageProvider(StoryReviewServiceTests.FakeUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        public Task<GeneratedMedia> GenerateAsync(
            SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            var context = _unitOfWork.Items<MediaContext>().Single();
            _unitOfWork.Repository<MediaContext>().Delete(context);
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    private sealed class AlwaysTransientImageProvider : IImageGenerationProvider
    {
        public Task<GeneratedMedia> GenerateAsync(
            SceneSpecification specification, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("temporary provider timeout");
    }

    private sealed class OpenCircuitImageProvider : IImageGenerationProvider
    {
        public int Calls { get; private set; }

        public Task<GeneratedMedia> GenerateAsync(
            SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new TransientMediaGenerationException("MEDIA_CIRCUIT_OPEN");
        }
    }

    /// <summary>Dịch vụ gói hội thoại với TTS/kho giả, cho test ngoài lớp này (ví dụ truyện tự viết của phụ huynh).</summary>
    internal static StorytellingPackageService StorytellingService(StoryPlatform.Application.Abstractions.Persistence.IUnitOfWork uow,
        IChildProfileAccessGuard supervision, StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService? aiActivity = null) =>
        new(uow, new RecordingTtsProvider(), new PassingAudioQualityGate(),
            new MediaGenerationOptions { EnableStorytellingAudio = true, StorytellingAudioConcurrency = 1 },
            new RecordingMediaStorage(), NullLogger<StorytellingPackageService>.Instance, supervision,
            segments: new StorySegmentService(),
            aiActivity: aiActivity ?? Mock.Of<StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService>());

    private sealed class RecordingTtsProvider : ITtsProvider
    {
        public string ConfigurationFingerprint => "test-voice-v1";
        public bool SupportsNarrationDirection => true;
        public List<string> Inputs { get; } = [];
        public List<string> DirectedInputs { get; } = [];
        public List<string> Directions { get; } = [];
        public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
        {
            Inputs.Add(exactSceneText);
            return Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg"));
        }

        public Task<GeneratedMedia> GenerateAsync(string exactSceneText, string? narrationDirection, CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrWhiteSpace(narrationDirection))
            {
                DirectedInputs.Add(exactSceneText);
                Directions.Add(narrationDirection);
            }
            return GenerateAsync(exactSceneText, cancellationToken);
        }
    }

    private sealed class PassingEvaluator : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public Task<MediaEvaluationResult> EvaluateAsync(
            SceneSpecification specification, GeneratedMedia illustration, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
    }

    private sealed class PassingAudioQualityGate : IAudioQualityGate
    {
        public AudioQualityGateResult Validate(GeneratedMedia audio, IReadOnlyList<TimingMark> expectedMarks) =>
            AudioQualityGateResult.Pass();
    }

    private sealed class DeterministicFailingAudioGate : IAudioQualityGate
    {
        public AudioQualityGateResult Validate(GeneratedMedia audio, IReadOnlyList<TimingMark> expectedMarks) =>
            AudioQualityGateResult.Fail("AUDIO_MAGIC_BYTES_INVALID: UNRECOGNIZED_AUDIO_HEADER");
    }

    private sealed class RejectingEvaluator : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public Task<MediaEvaluationResult> EvaluateAsync(
            SceneSpecification specification, GeneratedMedia illustration, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Fail, "wrong scene"));
    }

    private sealed class RecordingMediaStorage : IMediaStorage
    {
        public List<string> UploadedPaths { get; } = [];
        public bool FailNextUpload { get; set; }

        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType,
            CancellationToken cancellationToken = default)
        {
            if (FailNextUpload)
            {
                FailNextUpload = false;
                throw new HttpRequestException("Upload failed");
            }
            UploadedPaths.Add(storagePath);
            return Task.FromResult(storagePath);
        }

        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry,
            CancellationToken cancellationToken = default) =>
            Task.FromResult($"https://media.test/{storagePath}?token=test");

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>TTS chậm có đếm số lượt đang chạy cùng lúc, để kiểm giới hạn song song.</summary>
    private sealed class ConcurrencyTrackingTtsProvider : ITtsProvider
    {
        private int _inFlight;
        private int _maxInFlight;
        private int _calls;
        public int MaxInFlight => Volatile.Read(ref _maxInFlight);
        public int Calls => Volatile.Read(ref _calls);

        public async Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxInFlight)) &&
                   Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen) { }
            try
            {
                await Task.Delay(60, cancellationToken);
                return new GeneratedMedia([4, 5, 6], "audio/mpeg");
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    /// <summary>Kho media đã mất một file: ký link cho file đó lỗi như Supabase trả 400.</summary>
    /// <summary>Lượt ký đầu chỉ xong khi đã có lượt thứ hai chạy cùng lúc; ký lần lượt thì hết giờ và mất link.</summary>
    private sealed class ParallelOnlyStorage : IMediaStorage
    {
        private readonly TaskCompletionSource _second = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _sync = new();
        private int _inFlight;
        public int MaxInFlight { get; private set; }

        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType,
            CancellationToken cancellationToken = default) => Task.FromResult(storagePath);

        public async Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                MaxInFlight = Math.Max(MaxInFlight, ++_inFlight);
                if (_inFlight == 2) _second.TrySetResult();
            }
            try { await _second.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken); }
            finally { lock (_sync) _inFlight--; }
            return $"https://media.test/{storagePath}?token=test";
        }

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MissingObjectStorage(string missingPath) : IMediaStorage
    {
        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType,
            CancellationToken cancellationToken = default) => Task.FromResult(storagePath);

        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry,
            CancellationToken cancellationToken = default) =>
            storagePath == missingPath
                ? throw new HttpRequestException("Object not found")
                : Task.FromResult($"https://media.test/{storagePath}?token=test");

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SwitchVersionAfterLastAudioStorage(StoryReviewServiceTests.FakeUnitOfWork uow) : IMediaStorage
    {
        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType,
            CancellationToken cancellationToken = default)
        {
            if (storagePath.Contains("audio-s1-1-", StringComparison.Ordinal))
                uow.Items<StoryVersion>().Single().IsCurrent = false;
            return Task.FromResult(storagePath);
        }

        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry,
            CancellationToken cancellationToken = default) => Task.FromResult(storagePath);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal sealed class RecordingFinalizer : IMediaGenerationJobFailureFinalizer
    {
        public string? ErrorCode { get; private set; }
        public StoryPlatform.Application.Abstractions.Persistence.IUnitOfWork? Uow { get; set; }
        public async Task MarkFailedAsync(int jobId, string expectedConcurrencyToken, string errorCode,
            CancellationToken cancellationToken = default)
        {
            ErrorCode = errorCode;
            if (Uow is not null)
            {
                var job = await Uow.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.Id == jobId, cancellationToken: cancellationToken);
                if (job?.ConcurrencyToken == expectedConcurrencyToken)
                {
                    job.Status = GenerationJobStatus.Failed;
                    job.ErrorCode = errorCode;
                    job.LeaseExpiresAt = null;
                    Uow.Repository<StoryGenerationJob>().Update(job);
                    await Uow.SaveChangesAsync(cancellationToken);
                }
            }
        }
    }

    [Fact]
    public async Task Progress_DoesNotCountFindingDrivenImageRegenerationsTowardsThePlanLimit()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var target = store.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration);
        foreach (var findingId in new int?[] { null, 7, 7 })
        {
            store.Seed(new MediaAsset
            {
                StoryVersionId = target.StoryVersionId, Type = MediaType.Illustration, Status = MediaStatus.Ready, IsCurrent = false,
                ReplacesMediaAssetId = target.Id, ReplacementResolvedAt = DateTime.UtcNow, ModerationFindingId = findingId
            });
        }

        var progress = await service.GetProgressAsync(1, 1);

        // Chỉ ảnh sinh lại thường (findingId null) tính vào hạn mức gói.
        Assert.Equal((1, 3, 2), (progress.ImageRegeneration!.Used, progress.ImageRegeneration.Limit, progress.ImageRegeneration.Remaining));
    }

    private sealed class CapturingImageProvider : IImageGenerationProvider
    {
        public System.Collections.Concurrent.ConcurrentBag<SceneSpecification> Specifications { get; } = new();

        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Specifications.Add(specification);
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    [Fact]
    public async Task ReplacementImage_WithModeratorNote_SendsTheNoteToTheImageProvider()
    {
        var store = Seed();
        var provider = new CapturingImageProvider();
        var service = Create(store, image: provider);
        Assert.True((await service.RunPackageAsync()).Success);
        var current = store.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration && x.IsCurrent);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        await service.RegenerateIllustrationBeatAsync(1, 1, current.IllustrationBeatId!.Value,
            new(version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), Guid.NewGuid().ToString("N")));
        var candidate = store.Items<MediaAsset>().Single(x => x.ReplacesMediaAssetId == current.Id);
        candidate.RegenerationFeedback = "Bỏ chi tiết trèo cửa sổ nguy hiểm";
        provider.Specifications.Clear();

        Assert.True((await service.RunPackageAsync()).Success);

        var spec = Assert.Single(provider.Specifications);
        Assert.Contains("Bỏ chi tiết trèo cửa sổ nguy hiểm", spec.PromptFeedback);
    }

    [Fact]
    public void ApplyModeratorFeedback_KeepsExistingFeedback_AndIgnoresBlankNotes()
    {
        var spec = new SceneSpecification(1, 1, 1, "scene", null, null!, [], [], "- [PREVIOUS] lỗi cũ");

        var combined = MediaGenerationService.ApplyModeratorFeedback(spec, "  đổi góc nhìn  ");

        Assert.Contains("- [PREVIOUS] lỗi cũ", combined.PromptFeedback);
        Assert.Contains("đổi góc nhìn", combined.PromptFeedback);
        Assert.Same(spec, MediaGenerationService.ApplyModeratorFeedback(spec, "   "));
        Assert.Same(spec, MediaGenerationService.ApplyModeratorFeedback(spec, null));
    }

    // ───── Bản sửa theo yêu cầu của Moderator: giữ tranh và giọng đọc không phải sửa ─────

    [Fact]
    public async Task RevisionAfterChangeRequest_KeepsOldMedia_AndRedoesOnlyFlaggedPicturesAndEditedOrFlaggedNarration()
    {
        var (store, images, tts) = await RunRevisionAsync("A\n\nB moi\n\nC", flag: s =>
        {
            FlagMedia(s, 0, MediaType.Illustration, 91, "Tranh khong khop noi dung");
            FlagMedia(s, 2, MediaType.TtsAudio, 92, "Doc sai");
        });

        Assert.Contains("Tranh khong khop noi dung", Assert.Single(images.Specifications).PromptFeedback);
        Assert.Equal(["B moi", "C"], tts.Inputs.Select(x => x.Trim()).OrderBy(x => x, StringComparer.Ordinal));
        Assert.NotEqual(SceneUrl(store, 10, 0, MediaType.Illustration), SceneUrl(store, 11, 0, MediaType.Illustration));
        Assert.Equal(SceneUrl(store, 10, 1, MediaType.Illustration), SceneUrl(store, 11, 1, MediaType.Illustration));
        Assert.Equal(SceneUrl(store, 10, 2, MediaType.Illustration), SceneUrl(store, 11, 2, MediaType.Illustration));
        Assert.Equal(SceneUrl(store, 10, 0, MediaType.TtsAudio), SceneUrl(store, 11, 0, MediaType.TtsAudio));
        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task ShortParagraphsOfOneScene_AreReadAsOneRecording()
    {
        var uow = Seed();
        uow.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        var tts = new RecordingTtsProvider();

        Assert.True((await Create(uow, tts: tts, segmenter: new WholeStorySegmenter()).RunPackageAsync()).Success);

        Assert.Equal(["A\n\nB\n\nC"], tts.Inputs);
        Assert.Single(uow.Items<StorySegment>());
    }

    [Fact]
    public async Task RevisionOfAStoryVoicedParagraphByParagraph_OnlyRereadsTheEditedParagraph()
    {
        // Truyện tạo trước khi có gộp đoạn: một cảnh, mỗi đoạn văn một giọng đọc.
        var (store, _, tts) = await RunRevisionAsync("A\n\nB moi\n\nC", segmenter: new WholeStorySegmenter(), flag: s =>
        {
            var whole = s.Items<StorySegment>().Single();
            var voice = s.Items<MediaAsset>().Single(x => x.StorySegmentId == whole.Id);
            (whole.TextContent, whole.EndOffset, voice.Url) = ("A", 1, "old-a.wav");
            foreach (var (text, order) in new[] { ("B", 2), ("C", 3) })
            {
                var start = (order - 1) * 3;
                s.Seed(new StorySegment { Id = 500 + order, StorySceneId = whole.StorySceneId, SegmentOrder = order, StartOffset = start, EndOffset = start + 1, TextContent = text });
                s.Seed(new MediaAsset
                {
                    Id = 600 + order, StoryVersionId = 10, StorySceneId = whole.StorySceneId, StorySegmentId = 500 + order, Type = MediaType.TtsAudio,
                    Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true, Url = $"old-{text.ToLowerInvariant()}.wav"
                });
            }
        });

        Assert.Equal(["B moi"], tts.Inputs);
        var scene = store.Items<StoryScene>().Single(x => x.StoryVersionId == 11);
        var segments = store.Items<StorySegment>().Where(x => x.StorySceneId == scene.Id).OrderBy(x => x.SegmentOrder).ToArray();
        Assert.Equal(["A", "B moi", "C"], segments.Select(x => x.TextContent));
        string? Voice(int i) => store.Items<MediaAsset>().Single(x => x.StorySegmentId == segments[i].Id && x.IsCurrent).Url;
        Assert.Equal("old-a.wav", Voice(0));
        Assert.Equal("old-c.wav", Voice(2));
    }

    [Fact]
    public async Task RevisionSavedAgainWithOnlyANewTitle_KeepsAllMedia()
    {
        // Tạo bản sửa (11) rồi lưu tiêu đề ở bước Duyệt (12): bản có media cách hai đời.
        var (store, images, tts) = await RunRevisionAsync("A\n\nB\n\nC", flag: s =>
        {
            s.Items<StoryVersion>().Single(x => x.Id == 11).IsCurrent = false;
            s.Seed(new StoryVersion { Id = 12, StoryId = 1, VersionNo = 3, IsCurrent = true, BaseVersionId = 11, Title = "New title", Content = "A\n\nB\n\nC" });
            var job = s.Items<StoryGenerationJob>().Single(x => x.Id == 200);
            job.StoryVersionId = job.BaseStoryVersionId = 12;
        });

        Assert.Empty(images.Specifications);
        Assert.Empty(tts.Inputs);
        for (var scene = 0; scene < 3; scene++)
        {
            Assert.Equal(SceneUrl(store, 10, scene, MediaType.Illustration), SceneUrl(store, 12, scene, MediaType.Illustration));
            Assert.Equal(SceneUrl(store, 10, scene, MediaType.TtsAudio), SceneUrl(store, 12, scene, MediaType.TtsAudio));
        }
    }

    [Fact]
    public async Task RevisionFindingTheCreatorExplained_KeepsThatPicture()
    {
        var (store, images, _) = await RunRevisionAsync("A\n\nB\n\nC", flag: s =>
        {
            FlagMedia(s, 0, MediaType.Illustration, 91, "Tranh khong khop noi dung");
            s.Items<ModerationReviewFinding>().Single().CreatorResponse = FindingCreatorResponse.Explained;
        });

        Assert.Empty(images.Specifications);
        Assert.Equal(SceneUrl(store, 10, 0, MediaType.Illustration), SceneUrl(store, 11, 0, MediaType.Illustration));
    }

    [Fact]
    public async Task RevisionWithAnAddedParagraph_OnlyReadsTheNewParagraph()
    {
        var (store, images, tts) = await RunRevisionAsync("A\n\nX\n\nB\n\nC");

        Assert.Empty(images.Specifications);
        Assert.Equal("X", Assert.Single(tts.Inputs).Trim());
        Assert.Equal(SceneUrl(store, 10, 2, MediaType.Illustration), SceneUrl(store, 11, 2, MediaType.Illustration));
    }

    [Fact]
    public async Task RevisionThatIsNotAModeratorChangeRequest_RegeneratesEverything()
    {
        var (_, images, tts) = await RunRevisionAsync("A\n\nB\n\nC", outcome: StoryModerationOutcome.None);

        Assert.Equal(3, images.Specifications.Count);
        Assert.Equal(3, tts.Inputs.Count);
    }

    [Fact]
    public async Task RevisionInChooseMode_WithEverythingKept_ReachesMediaReviewWithoutAsking()
    {
        var (store, images, tts) = await RunRevisionAsync("A\n\nB\n\nC", manual: true,
            jobMetadata: "{\"mediaMode\":\"choose\"}");

        Assert.Empty(images.Specifications);
        Assert.Empty(tts.Inputs);
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.StoryVersionId == 11 && x.Source == MediaAssetSource.Unspecified);
        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task RevisionKeepsInteractionPictures_Hotspot_Speech_AndQuizAudio_OfUnchangedContent()
    {
        var locator = new FakeLocator(Found);
        var (store, images, tts) = await RunRevisionAsync("A\n\nB\n\nC", seed: SeedLearningContent, locator: locator);

        Assert.Empty(images.Specifications);
        Assert.Empty(tts.Inputs);
        Assert.Equal(OptionImageUrl(store, 90), OptionImageUrl(store, 1090));
        Assert.Equal(OptionImageUrl(store, 91), OptionImageUrl(store, 1091));
        // Chỉ định vị một lần ở bản gốc; bản sửa dùng lại khung trên đúng tranh đó.
        Assert.Single(locator.Labels);
        var box = HotspotBox.TryParse(store.Items<ListeningInteraction>().Single(x => x.Id == 1834).HotspotJson);
        Assert.Equal(11, store.Items<MediaAsset>().Single(x => x.Id == box!.AssetId).StoryVersionId);
        Assert.Equal("quiz-question.mp3", Assert.Single(store.Items<MediaAsset>(), x => x.QuizItemId == 1500).Url);
    }

    [Fact]
    public async Task RevisionWithAChangedAnswerAndQuizQuestion_RedoesOnlyThose()
    {
        var (store, images, _) = await RunRevisionAsync("A\n\nB\n\nC", seed: SeedLearningContent, locator: new FakeLocator(Found),
            flag: s =>
            {
                s.Items<ListeningInteractionOption>().Single(x => x.Id == 1090).ImageDescription = "Bác Gấu cầm ô";
                s.Items<QuizItem>().Single(x => x.Id == 1500).Question = "Ai giúp Thỏ về nhà?";
            });

        Assert.Single(images.Specifications);
        Assert.NotEqual(OptionImageUrl(store, 90), OptionImageUrl(store, 1090));
        Assert.Equal(OptionImageUrl(store, 91), OptionImageUrl(store, 1091));
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.QuizItemId == 1500);
    }

    [Fact]
    public async Task RevisionWithAFlaggedInteraction_RedrawsItsPicturesWithTheNote()
    {
        var (store, images, _) = await RunRevisionAsync("A\n\nB\n\nC", seed: SeedLearningContent, locator: new FakeLocator(Found),
            flag: s =>
            {
                s.Seed(new ModerationItem
                {
                    Id = 88, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
                    StoryId = 1, StoryVersionId = 10, DecidedAt = DateTime.UtcNow
                });
                s.Seed(new ModerationReviewFinding
                {
                    Id = 93, ModerationItemId = 88, StoryId = 1, StoryVersionId = 10, PartId = 71,
                    PartType = PublicReviewRequirements.ListeningPart, Note = "Tranh dap an gay so"
                });
            });

        Assert.Equal(2, images.Specifications.Count);
        Assert.All(images.Specifications, x => Assert.Contains("Tranh dap an gay so", x.PromptFeedback));
        Assert.NotEqual(OptionImageUrl(store, 91), OptionImageUrl(store, 1091));
    }

    private static void SeedLearningContent(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        SeedPicturePrediction(store);
        store.Items<ListeningInteraction>().Single().RevealOffset = store.Items<StoryVersion>().Single().Content!.Length;
        store.Seed(new ListeningInteraction { Id = 834, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.PictureSearch,
            AnchorOffset = FirstBlockEnd, SourceStart = 0, SourceEnd = 1, TargetLabel = "A", Prompt = "Tìm A" });
        store.Seed(new StoryVocabulary { Id = 400, StoryVersionId = 10, Term = "A", Definition = "chữ A" });
        store.Seed(new QuizItem { Id = 500, StoryVersionId = 10, Question = "Ai giúp Thỏ?", CorrectAnswer = "Bác Gấu" });
        store.Seed(new MediaAsset
        {
            Id = 700, StoryVersionId = 10, QuizItemId = 500, AudioPartKey = QuizAudioParts.Question, Type = MediaType.QuizAudio,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true, Url = "quiz-question.mp3"
        });
    }

    // Như CreateRevisionAsync: tương tác, từ vựng, câu đố sang bản mới với Id mới, chưa gắn media nào.
    private static void CopyLearningContent(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        foreach (var x in store.Items<ListeningInteraction>().Where(x => x.StoryVersionId == 10).ToList())
        {
            foreach (var o in store.Items<ListeningInteractionOption>().Where(o => o.ListeningInteractionId == x.Id).ToList())
                store.Seed(new ListeningInteractionOption { Id = o.Id + 1000, ListeningInteractionId = x.Id + 1000, SortOrder = o.SortOrder,
                    Text = o.Text, Feedback = o.Feedback, IsMatch = o.IsMatch, ImageDescription = o.ImageDescription });
            store.Seed(new ListeningInteraction { Id = x.Id + 1000, StoryVersionId = 11, Type = x.Type, TargetAge = x.TargetAge,
                AnchorOffset = x.AnchorOffset, RevealOffset = x.RevealOffset, Prompt = x.Prompt, WaitFeedback = x.WaitFeedback,
                SourceStart = x.SourceStart, SourceEnd = x.SourceEnd, TargetLabel = x.TargetLabel });
        }
        foreach (var x in store.Items<StoryVocabulary>().Where(x => x.StoryVersionId == 10).ToList())
            store.Seed(new StoryVocabulary { Id = x.Id + 1000, StoryVersionId = 11, Term = x.Term, Definition = x.Definition });
        foreach (var x in store.Items<QuizItem>().Where(x => x.StoryVersionId == 10).ToList())
            store.Seed(new QuizItem { Id = x.Id + 1000, StoryVersionId = 11, Question = x.Question, Choices = x.Choices, CorrectAnswer = x.CorrectAnswer });
    }

    private static string OptionImageUrl(StoryReviewServiceTests.FakeUnitOfWork store, int optionId) =>
        store.Items<MediaAsset>().Single(x => x.ListeningInteractionOptionId == optionId && x.Type == MediaType.ListeningImage && x.IsCurrent).Url!;

    private static async Task<(StoryReviewServiceTests.FakeUnitOfWork Store, CapturingImageProvider Images, RecordingTtsProvider Tts)> RunRevisionAsync(
        string content, Action<StoryReviewServiceTests.FakeUnitOfWork>? flag = null,
        StoryModerationOutcome outcome = StoryModerationOutcome.RequestEditAndResubmit, bool manual = false, string? jobMetadata = null,
        Action<StoryReviewServiceTests.FakeUnitOfWork>? seed = null, FakeLocator? locator = null, ISceneSegmentationProvider? segmenter = null)
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Source = manual ? StorySource.Manual : StorySource.Ai;
        story.ChildProfileId = null;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var first = store.Items<StoryVersion>().Single();
        first.Content = "A\n\nB\n\nC";
        seed?.Invoke(store);
        IMediaStorage storage = locator is null ? new RecordingMediaStorage() : new ReadableStorage();
        var original = await Create(store, storage: storage, locator: locator, segmenter: segmenter).RunPackageAsync();
        Assert.True(original.Success, original.ErrorCode);
        CopyLearningContent(store);

        first.IsCurrent = false;
        store.Seed(new StoryVersion { Id = 11, StoryId = 1, VersionNo = 2, IsCurrent = true, BaseVersionId = 10, Title = "Story", Content = content });
        store.Seed(new StoryGenerationJob
        {
            Id = 200, StoryId = 1, RequestedByUserId = 1, StoryVersionId = 11, BaseStoryVersionId = 11, Operation = GenerationJobOperation.GenerateMediaPackage,
            Stage = JobStage.MediaPending, Status = GenerationJobStatus.Pending, MaxAttempts = 3, ConcurrencyToken = "revision",
            GenerationMetadataJson = jobMetadata
        });
        story.Status = StoryStatus.Approved;
        story.ModerationOutcome = outcome;
        flag?.Invoke(store);

        var images = new CapturingImageProvider();
        var tts = new RecordingTtsProvider();
        var result = await Create(store, image: images, tts: tts, storage: storage, locator: locator, segmenter: segmenter).RunPackageAsync();
        Assert.True(result.Success, result.ErrorCode);
        return (store, images, tts);
    }

    private static MediaAsset SceneAsset(StoryReviewServiceTests.FakeUnitOfWork store, int versionId, int sceneIndex, MediaType type)
    {
        var scene = store.Items<StoryScene>().Single(x => x.StoryVersionId == versionId && x.SceneIndex == sceneIndex);
        return store.Items<MediaAsset>().First(x => x.StoryVersionId == versionId && x.StorySceneId == scene.Id && x.Type == type && x.IsCurrent);
    }

    private static string SceneUrl(StoryReviewServiceTests.FakeUnitOfWork store, int versionId, int sceneIndex, MediaType type) =>
        SceneAsset(store, versionId, sceneIndex, type).Url!;

    private static void FlagMedia(StoryReviewServiceTests.FakeUnitOfWork store, int sceneIndex, MediaType type, int findingId, string note)
    {
        var asset = SceneAsset(store, 10, sceneIndex, type);
        if (!store.Items<ModerationItem>().Any(x => x.Id == 88))
            store.Seed(new ModerationItem
            {
                Id = 88, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
                StoryId = 1, StoryVersionId = 10, DecidedAt = DateTime.UtcNow
            });
        store.Seed(new ModerationReviewFinding
        {
            Id = findingId, ModerationItemId = 88, StoryId = 1, StoryVersionId = 10, PartId = asset.StorySceneId, SceneIndex = sceneIndex,
            PartType = type == MediaType.Illustration ? PublicReviewRequirements.SceneImagePart : PublicReviewRequirements.SceneAudioPart,
            Note = note, TargetSnapshotJson = $"{{\"mediaAssetId\":{asset.Id},\"url\":\"{asset.Url}\"}}"
        });
    }

    private static (ModerationReviewFinding Finding, StoryScene DraftScene) SeedImageFinding(
        StoryReviewServiceTests.FakeUnitOfWork store, string note = "Bỏ cảnh nguy hiểm", int? oldSceneCount = null)
    {
        var draft = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        var scenes = store.Items<StoryScene>().Where(x => x.StoryVersionId == draft.Id).OrderBy(x => x.SceneIndex).ToList();
        return (SeedReviewedImage(store, draft, note, oldSceneCount ?? scenes.Count), scenes.First());
    }

    private static ModerationReviewFinding SeedReviewedImage(StoryReviewServiceTests.FakeUnitOfWork store,
        StoryVersion draft, string note = "Đổi ảnh", int count = 1)
    {
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Ai;
        story.ChildProfileId = null;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        store.Seed(new StoryVersion { Id = 77, StoryId = draft.StoryId, VersionNo = 1, IsCurrent = false, Title = "old" });
        var scenes = store.Items<StoryScene>().Where(x => x.StoryVersionId == draft.Id).OrderBy(x => x.SceneIndex).ToList();
        for (var i = 0; i < count; i++)
            store.Seed(new StoryScene { Id = 100 + i, StoryVersionId = 77, SceneIndex = scenes.ElementAtOrDefault(i)?.SceneIndex ?? i + 1, SceneText = "x" });
        store.Seed(new ModerationItem
        {
            Id = 88, ItemType = ModerationItemType.ContentReport, Status = ModerationItemStatus.ChangesRequested,
            StoryId = draft.StoryId, StoryVersionId = 77, TargetVersionId = 77, DecidedAt = DateTime.UtcNow
        });
        var finding = new ModerationReviewFinding
        {
            Id = 99, ModerationItemId = 88, StoryId = draft.StoryId, StoryVersionId = 77,
            PartType = PublicReviewRequirements.SceneImagePart, PartId = 100, Note = note
        };
        store.Seed(finding);
        return finding;
    }

    private static void SeedFindingAssets(StoryReviewServiceTests.FakeUnitOfWork store, int versionId,
        MediaAsset current, int? findingId, params MediaStatus[] statuses)
    {
        foreach (var status in statuses)
            store.Seed(new MediaAsset
            {
                StoryVersionId = versionId, Type = MediaType.Illustration, Status = status, IsCurrent = false,
                ReplacesMediaAssetId = current.Id, ReplacementResolvedAt = DateTime.UtcNow, ModerationFindingId = findingId
            });
    }

    [Fact]
    public async Task FindingImageOptions_ListsTheDraftScenesBeats_WithAttempts()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);

        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);

        Assert.True(options.Eligible);
        Assert.Null(options.BlockedReason);
        Assert.Equal((0, 2), (options.AttemptsUsed, options.AttemptsMax));
        var beats = store.Items<IllustrationBeat>().Where(x => x.StorySceneId == draftScene.Id).Select(x => x.Id).ToHashSet();
        Assert.NotEmpty(options.Items);
        Assert.All(options.Items, i => Assert.Contains(i.BeatId, beats));
    }

    [Fact]
    public async Task FindingImageOptions_UsesConfiguredLimit()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, _) = SeedImageFinding(store);
        store.Seed(new SystemSetting { Id = 1, Key = SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, Value = 4 });

        Assert.Equal(4, (await service.GetFindingImageOptionsAsync(1, 1, finding.Id)).AttemptsMax);
    }

    [Fact]
    public async Task FindingImageOptions_WhenSceneCountsDiffer_IsBlockedAsTargetChanged()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, _) = SeedImageFinding(store, oldSceneCount: store.Items<StoryScene>().Count() + 1);

        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);

        Assert.False(options.Eligible);
        Assert.Equal("AI_FIX_TARGET_CHANGED", options.BlockedReason);
    }

    [Fact]
    public async Task FindingImageOptions_WhenNoMediaPackage_IsBlockedAsMediaNotReady()
    {
        var store = Seed(); var service = Create(store);
        var draft = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        var finding = SeedReviewedImage(store, draft);   // mục lỗi scene_image, bản nháp chưa có StoryScene

        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);

        Assert.False(options.Eligible);
        Assert.Equal("AI_FIX_MEDIA_NOT_READY", options.BlockedReason);
    }

    [Fact]
    public async Task RegenerateForFinding_CopiesTheFindingNoteToTheCandidate_AndDoesNotUseThePlanLimit()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store, note: "Bỏ cảnh nguy hiểm");
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == draftScene.Id);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        // Hạn mức gói đã hết: sinh lại theo mục lỗi vẫn phải chạy được.
        SeedFindingAssets(store, version.Id, store.Items<MediaAsset>().First(x => x.IllustrationBeatId == beat.Id), null, MediaStatus.Ready, MediaStatus.Ready, MediaStatus.Ready);

        await service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
            new(beat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-1"));

        var candidate = store.Items<MediaAsset>().Single(x => x.ModerationFindingId == finding.Id);
        Assert.Equal("Bỏ cảnh nguy hiểm", candidate.RegenerationFeedback);
        Assert.Equal(beat.Id, candidate.IllustrationBeatId);
        Assert.Equal(MediaType.Illustration, candidate.Type);
    }

    [Fact]
    public async Task RegenerateForFinding_AfterMaxAttempts_IsRejected_AndFailedAttemptsDoNotCount()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == draftScene.Id);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        var current = store.Items<MediaAsset>().First(x => x.IllustrationBeatId == beat.Id && x.IsCurrent);
        SeedFindingAssets(store, version.Id, current, finding.Id, MediaStatus.Ready, MediaStatus.Ready, MediaStatus.Failed);   // 2 tính, 1 lỗi không tính

        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
                new(beat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-2")));

        Assert.Contains("AI_FIX_ATTEMPTS_EXHAUSTED", error.Message);
    }

    [Fact]
    public async Task RegenerateForFinding_WithABeatOutsideTheMappedScene_IsRejected()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);
        var foreignBeat = new IllustrationBeat { Id = 900, StorySceneId = draftScene.Id + 999, BeatOrder = 1, VisualFocus = "x" };
        store.Seed(foreignBeat);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);

        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.NotFoundException>(() => service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
            new(foreignBeat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-3")));
        Assert.DoesNotContain(store.Items<MediaAsset>(), a => a.ModerationFindingId == finding.Id);
    }

    [Fact]
    public async Task RegenerateForFinding_ForANonImageFinding_IsRejected()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);
        finding.PartType = PublicReviewRequirements.SceneTextPart;
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == draftScene.Id);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);

        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.BadRequestException>(() =>
            service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
                new(beat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-4")));
        Assert.Contains("AI_FIX_PART_NOT_SUPPORTED", error.Message);
    }

    [Fact]
    public async Task FindingImageOptions_SubmittedDraft_BlocksReadAndWrite()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, _) = SeedImageFinding(store);
        var draft = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        draft.Moderation.ReviewSubmittedAt = DateTime.UtcNow;
        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);
        Assert.Equal("AI_FIX_REVISION_REQUIRED", options.BlockedReason);
        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id, new(1, draft.Id, 1, false, "submitted")));
        Assert.Contains("AI_FIX_REVISION_REQUIRED", error.Message);
    }

    [Fact]
    public async Task FindingImageOptions_ParentCannotUseCreatorAllowance()
    {
        var service = Create(Seed());
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ForbiddenException>(() =>
            service.GetFindingImageOptionsAsync(1, 1, 99));
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ForbiddenException>(() =>
            service.RegenerateIllustrationForFindingAsync(1, 1, 99, new(1, 1, 1, false, "parent")));
    }

    [Fact]
    public async Task RegenerateForFinding_ReplayCountsOnce_AndFailedImageDoesNotConsumeAnAttempt()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, _) = SeedImageFinding(store);
        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);
        var image = options.Items.First();
        var asset = store.Items<MediaAsset>().Single(x => x.Id == image.AssetId);
        SeedFindingAssets(store, asset.StoryVersionId, asset, finding.Id, MediaStatus.Failed);
        var request = new FindingImageRegenerationRequest(image.BeatId, asset.StoryVersionId,
            options.PackageRevision!.Value, options.Confirmed, "same-request");
        await service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id, request);
        await service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id, request);
        Assert.Equal(1, (await service.GetFindingImageOptionsAsync(1, 1, finding.Id)).AttemptsUsed);
    }

    [Fact]
    public async Task FindingImageOptions_PreviousRoundCannotRegenerate()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, scene) = SeedImageFinding(store);
        store.Seed(new ModerationItem
        {
            Id = 89, StoryId = 1, ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.ChangesRequested, DecidedAt = DateTime.UtcNow.AddMinutes(1)
        });
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == scene.Id);
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.GetFindingImageOptionsAsync(1, 1, finding.Id));
        Assert.Contains("FINDING_NOT_EDITABLE", error.Message);
        await Assert.ThrowsAsync<ConflictException>(() => service.RegenerateIllustrationForFindingAsync(
            1, 1, finding.Id, new(beat.Id, scene.StoryVersionId, 1, false, "old-round")));
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.ModerationFindingId == finding.Id);
    }
}
