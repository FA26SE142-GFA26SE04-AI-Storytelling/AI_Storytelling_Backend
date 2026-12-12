using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Infrastructure.AI;
using Moq;
using Xunit;

namespace StoryPlatform.UnitTests;

// Guard and branch cases of the parent-facing media APIs (Report 5 unit-test sheets MEDIA-*).
public sealed partial class MediaGenerationServiceTests
{
    public enum MediaOp { Confirm, Package, Progress, KeepCurrent, RegenerateImage, RegenerateAudio, Retry }

    private const int CandidateId = 5000;

    /// <summary>Builds a finished package: story MediaReview, version 10 at package revision 1, job 20 Completed.</summary>
    private static async Task<StoryReviewServiceTests.FakeUnitOfWork> ReadyPackageAsync()
    {
        var store = Seed();
        Assert.True((await Create(store).RunPackageAsync()).Success);
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
        return store;
    }

    private static MediaGenerationService CreateUnguarded(StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        var evaluator = new PassingEvaluator();
        var recorder = new RecordingFinalizer { Uow = uow };
        return new MediaGenerationService(uow, new MediaContextBuilder(), new StoryBlockParser(),
            new ParagraphSceneSegmentationProvider(), new SceneCoverageValidator(), new SceneSpecificationBuilder(),
            new SingleBeatPlanner(), new PassingImageProvider(), new RecordingTtsProvider(), new RecordingMediaStorage(),
            evaluator, evaluator, new PassingAudioQualityGate(), new StorySegmentService(), recorder,
            new MediaReadinessService(uow), new MediaGenerationOptions { AssetMaxAttempts = 3, JobLeaseMinutes = 5 },
            NullLogger<MediaGenerationService>.Instance, supervision: null, clock: new MediaTestPump.Clock(),
            uploadValidator: new CreatorMediaUploadValidator());
    }

    private static void MakeEditorStory(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Parent;
        story.Source = StorySource.Manual;
        story.CreateOperationId = "parent-draft-op";
    }

    private static void MakeRetryable(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        store.Items<Story>().Single().Status = StoryStatus.MediaProcessing;
        store.Items<StoryGenerationJob>().Single(x => x.Id == 20).Status = GenerationJobStatus.Failed;
    }

    /// <summary>A failed replacement of the first ready image, waiting for the parent to keep the current one.</summary>
    private static (MediaAsset Previous, MediaAsset Candidate) SeedFailedReplacement(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        var previous = store.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration && x.IsCurrent);
        var candidate = new MediaAsset
        {
            Id = CandidateId, StoryVersionId = 10, StorySceneId = previous.StorySceneId, IllustrationBeatId = previous.IllustrationBeatId,
            SceneIndex = previous.SceneIndex, Type = MediaType.Illustration, IsCurrent = false, ReplacesMediaAssetId = previous.Id,
            RequestedPackageRevision = 1, Status = MediaStatus.Failed
        };
        store.Seed(candidate);
        return (previous, candidate);
    }

    private static Task CallMedia(MediaGenerationService service, StoryReviewServiceTests.FakeUnitOfWork store, MediaOp op,
        int userId = 1, int storyId = 1, int versionId = 10, int revision = 1, string operationId = "gap-op", int? target = null)
    {
        var beat = store.Items<IllustrationBeat>().FirstOrDefault()?.Id ?? 0;
        var segment = store.Items<StorySegment>().FirstOrDefault()?.Id ?? 0;
        return op switch
        {
            MediaOp.Confirm => service.ConfirmAsync(userId, storyId, new(versionId, revision)),
            MediaOp.Package => service.GetPackageAsync(userId, storyId),
            MediaOp.Progress => service.GetProgressAsync(userId, storyId),
            MediaOp.KeepCurrent => service.KeepCurrentAsync(userId, storyId, target ?? CandidateId, new(operationId, versionId, revision)),
            MediaOp.RegenerateImage => service.RegenerateIllustrationBeatAsync(userId, storyId, target ?? beat, new(versionId, revision, false, operationId)),
            MediaOp.RegenerateAudio => service.RegenerateSegmentAudioAsync(userId, storyId, target ?? segment, new(versionId, revision, false, operationId)),
            MediaOp.Retry => service.RetryAsync(userId, storyId),
            _ => throw new ArgumentOutOfRangeException(nameof(op))
        };
    }

    private static async Task<T> Throws<T>(Func<Task> call, string? message = null) where T : Exception
    {
        var error = await Assert.ThrowsAsync<T>(call);
        if (message is not null) Assert.Equal(message, error.Message);
        return error;
    }

    // ---------- Guards shared by every media API ----------

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.Package)]
    [InlineData(MediaOp.Progress)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_UnknownStory_ThrowsNotFound(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        await Throws<NotFoundException>(() => CallMedia(Create(store), store, op, storyId: 999));
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.Package)]
    [InlineData(MediaOp.Progress)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_ParentEditorStoryWithoutSupervisionGuard_ThrowsForbidden(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        MakeEditorStory(store);
        await Throws<ForbiddenException>(() => CallMedia(CreateUnguarded(store), store, op));
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.Package)]
    [InlineData(MediaOp.Progress)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_CallerDoesNotOwnTheChild_ThrowsForbidden(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        await Throws<ForbiddenException>(() => CallMedia(Create(store), store, op, userId: 2));
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_MutationWithoutSupervisionGuard_ThrowsForbidden(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        if (op == MediaOp.Retry) MakeRetryable(store);
        await Throws<ForbiddenException>(() => CallMedia(CreateUnguarded(store), store, op));
        Assert.NotEqual(StoryStatus.Ready, store.Items<Story>().Single().Status);
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_CallerAccountSuspended_ThrowsForbidden(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        if (op == MediaOp.Retry) MakeRetryable(store);
        store.Items<UserAccount>().Single(x => x.Id == 1).Status = AccountStatus.Suspended;
        await Throws<ForbiddenException>(() => CallMedia(Create(store), store, op));
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_ChildProfileNotActive_ThrowsChildNotActive(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        if (op == MediaOp.Retry) MakeRetryable(store);
        store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Suspended;
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "CHILD_NOT_ACTIVE");
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_FamilyConfirmedParentStory_ThrowsParentStoryFinalized(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        if (op == MediaOp.Retry) MakeRetryable(store);
        MakeEditorStory(store);
        store.Seed(new ParentStoryOperation { Id = 900, StoryId = 1, Kind = "FamilyConfirmation" });
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "PARENT_STORY_FINALIZED");
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_AnotherMediaJobStillActive_ThrowsMediaJobActive(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        store.Seed(new StoryGenerationJob { Id = 99, StoryId = 1, StoryVersionId = 10, Operation = GenerationJobOperation.GenerateTts,
            Status = GenerationJobStatus.Pending });
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "MEDIA_JOB_ACTIVE");
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_ParentConsentMissing_ThrowsConsentRequired(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        if (op == MediaOp.Retry) MakeRetryable(store);
        store.Items<Story>().Single().Scope = StoryScope.Parent;
        var policy = store.Items<SafetyPolicy>().Single();
        policy.ConsentRecorded = false;
        policy.ConsentRecordedAt = null;
        await Throws<ForbiddenException>(() => CallMedia(Create(store), store, op), "CONSENT_REQUIRED");
    }

    [Theory]
    [InlineData(MediaOp.Confirm)]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    [InlineData(MediaOp.Retry)]
    public async Task Gap_ParentEditorStoryWithoutMediaContext_ThrowsMediaContextRequired(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        if (op == MediaOp.Retry) MakeRetryable(store);
        MakeEditorStory(store);
        store.Items<SafetyPolicy>().Single().ConsentPolicyVersion = ConsentPolicy.CurrentVersion;
        store.Repository<MediaContext>().DeleteRange(store.Items<MediaContext>());
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "MEDIA_CONTEXT_REQUIRED");
    }

    // ---------- MEDIA-CONFIRM ----------

    [Fact]
    public async Task Gap_Confirm_CurrentVersionSoftDeleted_ThrowsCurrentVersionRequired()
    {
        var store = await ReadyPackageAsync();
        store.Items<StoryVersion>().Single().IsDeleted = true;
        await Throws<ConflictException>(() => Create(store).ConfirmAsync(1, 1, new(10, 1)), "CURRENT_STORY_VERSION_REQUIRED");
    }

    [Fact]
    public async Task Gap_Confirm_StoryNotInMediaReview_ThrowsNotAwaitingConfirmation()
    {
        var store = await ReadyPackageAsync();
        store.Items<Story>().Single().Status = StoryStatus.Approved;
        await Throws<ConflictException>(() => Create(store).ConfirmAsync(1, 1, new(10, 1)), "MEDIA_PACKAGE_NOT_AWAITING_CONFIRMATION");
    }

    [Fact]
    public async Task Gap_Confirm_NoCompletedMediaJob_ThrowsPackageIncomplete()
    {
        var store = await ReadyPackageAsync();
        store.Items<StoryGenerationJob>().Single(x => x.Id == 20).Status = GenerationJobStatus.Failed;
        await Throws<ConflictException>(() => Create(store).ConfirmAsync(1, 1, new(10, 1)), "MEDIA_PACKAGE_INCOMPLETE");
        Assert.Null(store.Items<StoryVersion>().Single().MediaState.MediaConfirmedAt);
    }

    // ---------- MEDIA-GET-PACKAGE ----------

    [Fact]
    public async Task Gap_GetPackage_NoCurrentVersion_ThrowsNotFound()
    {
        var store = await ReadyPackageAsync();
        store.Items<StoryVersion>().Single().IsCurrent = false;
        await Throws<NotFoundException>(() => Create(store).GetPackageAsync(1, 1));
    }

    [Fact]
    public async Task Gap_GetPackage_ExternalHttpsUrlOnNonLegacyAsset_ThrowsStoragePathRequired()
    {
        var store = await ReadyPackageAsync();
        var asset = store.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration && x.IsCurrent);
        asset.Url = "https://external.example/picture.png";
        asset.RequestedPackageRevision = 1;
        await Throws<ConflictException>(() => Create(store).GetPackageAsync(1, 1), "MEDIA_STORAGE_PATH_REQUIRED");
    }

    // ---------- MEDIA-GET-PROGRESS ----------

    [Fact]
    public async Task Gap_GetProgress_VersionRemovedWhileReading_ThrowsNotFound()
    {
        var store = await ReadyPackageAsync();
        var readiness = new Mock<IMediaReadinessService>();
        readiness.Setup(x => x.CheckAsync(10, null, It.IsAny<CancellationToken>()))
            .Returns(async (int id, int? scenes, CancellationToken ct) =>
            {
                var result = await new MediaReadinessService(store).CheckAsync(id, scenes, ct);
                store.Items<StoryVersion>().Single().IsDeleted = true;
                return result;
            });
        await Throws<NotFoundException>(() => Create(store, readiness: readiness.Object).GetProgressAsync(1, 1));
    }

    // ---------- MEDIA-KEEP-CURRENT ----------

    [Fact]
    public async Task Gap_KeepCurrent_NoCurrentVersion_ThrowsInvalidMediaHandoff()
    {
        var store = await ReadyPackageAsync();
        store.Items<StoryVersion>().Single().IsCurrent = false;
        await Throws<ConflictException>(() => CallMedia(Create(store), store, MediaOp.KeepCurrent), "INVALID_MEDIA_HANDOFF");
    }

    [Fact]
    public async Task Gap_KeepCurrent_StaleVersionId_ThrowsStalePackage()
    {
        var store = await ReadyPackageAsync();
        SeedFailedReplacement(store);
        await Throws<ConflictException>(() => CallMedia(Create(store), store, MediaOp.KeepCurrent, versionId: 2), "STALE_MEDIA_PACKAGE");
    }

    [Fact]
    public async Task Gap_KeepCurrent_UnknownCandidate_ThrowsReplacementNotFailed()
    {
        var store = await ReadyPackageAsync();
        await Throws<ConflictException>(() => CallMedia(Create(store), store, MediaOp.KeepCurrent, target: 999), "MEDIA_REPLACEMENT_NOT_FAILED");
    }

    [Fact]
    public async Task Gap_KeepCurrent_PreviousAssetNoLongerCurrent_ThrowsPreviousAssetUnavailable()
    {
        var store = await ReadyPackageAsync();
        var (previous, _) = SeedFailedReplacement(store);
        previous.IsCurrent = false;
        await Throws<ConflictException>(() => CallMedia(Create(store), store, MediaOp.KeepCurrent), "MEDIA_PREVIOUS_ASSET_UNAVAILABLE");
    }

    [Fact]
    public async Task Gap_KeepCurrent_PackageStillIncomplete_ThrowsPackageIncomplete()
    {
        var store = await ReadyPackageAsync();
        var (previous, _) = SeedFailedReplacement(store);
        store.Items<MediaAsset>().First(x => x.IsCurrent && x.Id != previous.Id).Status = MediaStatus.Failed;
        await Throws<ConflictException>(() => CallMedia(Create(store), store, MediaOp.KeepCurrent), "MEDIA_PACKAGE_INCOMPLETE");
    }

    [Fact]
    public async Task Gap_KeepCurrent_MediaPackageJobMissing_ThrowsInvalidMediaHandoff()
    {
        var store = await ReadyPackageAsync();
        SeedFailedReplacement(store);
        store.Repository<StoryGenerationJob>().DeleteRange(store.Items<StoryGenerationJob>());
        await Throws<ConflictException>(() => CallMedia(Create(store), store, MediaOp.KeepCurrent), "INVALID_MEDIA_HANDOFF");
    }

    [Theory]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_BlankOperationId_ThrowsOperationIdRequired(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        await Throws<BadRequestException>(() => CallMedia(Create(store), store, op, operationId: " "), "MEDIA_OPERATION_ID_REQUIRED");
    }

    [Theory]
    [InlineData(MediaOp.KeepCurrent)]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_OperationIdUsedByAnotherActor_ThrowsOperationIdConflict(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        store.Seed(new StoryAuthoringOperation { Id = 800, StoryId = 1, StoryVersionId = 10, ActorUserId = 2,
            OperationId = "gap-op", Kind = "media-keep-current", RequestHash = "other" });
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "MEDIA_OPERATION_ID_CONFLICT");
    }

    // ---------- MEDIA-REGENERATE-ILLUSTRATION-B / MEDIA-REGENERATE-SEGMENT-AUDIO ----------

    [Theory]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_Regenerate_StoryNotInMediaReviewOrReady_ThrowsRegenerationNotAllowed(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        store.Items<Story>().Single().Status = StoryStatus.Approved;
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "MEDIA_REGENERATION_NOT_ALLOWED");
    }

    [Theory]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_Regenerate_MediaPackageJobMissing_ThrowsNotFound(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        store.Repository<StoryGenerationJob>().DeleteRange(store.Items<StoryGenerationJob>());
        await Throws<NotFoundException>(() => CallMedia(Create(store), store, op));
    }

    [Theory]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_Regenerate_UnknownTarget_ThrowsNotFound(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        await Throws<NotFoundException>(() => CallMedia(Create(store), store, op, target: 999));
    }

    [Theory]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_Regenerate_TargetAssetNotReady_ThrowsNotInCurrentVersion(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        var type = op == MediaOp.RegenerateImage ? MediaType.Illustration : MediaType.TtsAudio;
        var asset = store.Items<MediaAsset>().First(x => x.Type == type && x.IsCurrent);
        asset.Status = MediaStatus.Failed;
        var target = type == MediaType.Illustration ? asset.IllustrationBeatId!.Value : asset.StorySegmentId!.Value;
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op, target: target), "MEDIA_NOT_IN_CURRENT_VERSION");
    }

    [Theory]
    [InlineData(MediaOp.RegenerateImage)]
    [InlineData(MediaOp.RegenerateAudio)]
    public async Task Gap_Regenerate_UnresolvedReplacementExists_ThrowsReplacementUnresolved(MediaOp op)
    {
        var store = await ReadyPackageAsync();
        SeedFailedReplacement(store);
        await Throws<ConflictException>(() => CallMedia(Create(store), store, op), "MEDIA_REPLACEMENT_UNRESOLVED");
    }

    // ---------- MEDIA-RETRY ----------

    [Fact]
    public async Task Gap_Retry_StoryNotMediaProcessing_ThrowsRetryNotAllowed()
    {
        var store = await ReadyPackageAsync();
        await Throws<ConflictException>(() => Create(store).RetryAsync(1, 1), "MEDIA_JOB_RETRY_NOT_ALLOWED");
    }

    [Fact]
    public async Task Gap_Retry_NoMediaPackageJob_ThrowsNotFound()
    {
        var store = await ReadyPackageAsync();
        MakeRetryable(store);
        store.Repository<StoryGenerationJob>().DeleteRange(store.Items<StoryGenerationJob>());
        await Throws<NotFoundException>(() => Create(store).RetryAsync(1, 1));
    }

    [Fact]
    public async Task Gap_Retry_JobNotFailed_ThrowsJobNotFailed()
    {
        var store = await ReadyPackageAsync();
        store.Items<Story>().Single().Status = StoryStatus.MediaProcessing;
        await Throws<ConflictException>(() => Create(store).RetryAsync(1, 1), "MEDIA_JOB_NOT_FAILED");
    }
}
