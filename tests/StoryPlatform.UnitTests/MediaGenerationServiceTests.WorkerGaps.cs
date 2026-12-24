using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace StoryPlatform.UnitTests;

// Worker guard cases of ProcessNextAsync / ProcessBranchNextAsync (Report 5 sheets MEDIA-PROCESS-NEXT, MEDIA-PROCESS-BRANCH-NEXT).
public sealed partial class MediaGenerationServiceTests
{
    private static StoryGenerationJob PackageJob(StoryReviewServiceTests.FakeUnitOfWork store) =>
        store.Items<StoryGenerationJob>().Single(x => x.Id == 20);

    private static StoryGenerationJob Branch(StoryReviewServiceTests.FakeUnitOfWork store, GenerationJobOperation operation) =>
        store.Items<StoryGenerationJob>().Single(x => x.ParentJobId == 20 && x.Operation == operation);

    /// <summary>Runs preparation only: the package job is Processing with a context and both branches queued.</summary>
    private static async Task<(StoryReviewServiceTests.FakeUnitOfWork Store, MediaGenerationService Service)> PreparedAsync(
        ITtsProvider? tts = null, IAudioQualityGate? gate = null, IMediaAlignmentEvaluator? evaluator = null)
    {
        var store = Seed();
        var service = Create(store, tts: tts, audioGate: gate, evaluator: evaluator);
        Assert.True((await service.ProcessNextAsync()).Success);
        Assert.Equal(GenerationJobStatus.Processing, PackageJob(store).Status);
        return (store, service);
    }

    // ---------- MEDIA-PROCESS-NEXT ----------

    [Fact]
    public async Task Gap_ProcessNext_JobRemovedBeforeClaim_ReturnsNoJob()
    {
        var store = Seed();
        PackageJob(store).IsDeleted = true;
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.JobFound);
        Assert.Equal(GenerationJobStatus.Pending, PackageJob(store).Status);
    }

    [Fact]
    public async Task Gap_ProcessNext_AttemptsExhausted_FailsPermanently()
    {
        var store = Seed();
        PackageJob(store).AttemptNo = 3;
        var finalizer = new RecordingFinalizer();
        var result = await Create(store, finalizer: finalizer).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("MEDIA_PREPARATION_RETRY_EXHAUSTED", result.ErrorCode);
        Assert.Equal("MEDIA_PREPARATION_RETRY_EXHAUSTED", finalizer.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_StoryMissing_FailsPermanentlyWithMaskedCode()
    {
        var store = Seed();
        PackageJob(store).StoryId = 999;
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("MEDIA_GENERATION_FAILED", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_AnotherActivePackageJob_FailsAsStale()
    {
        var store = Seed();
        store.Seed(new StoryGenerationJob { Id = 21, StoryId = 1, StoryVersionId = 10, Operation = GenerationJobOperation.GenerateMediaPackage,
            Status = GenerationJobStatus.Processing, LeaseExpiresAt = DateTime.UtcNow.AddHours(1), MediaContextId = 1, ConcurrencyToken = "other" });
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Equal(StoryStatus.Approved, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Gap_ProcessNext_HandoffVersionMissing_FailsWithInvalidHandoff()
    {
        var store = Seed();
        PackageJob(store).StoryVersionId = 999;
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_JobWithoutVersion_FailsWithInvalidHandoff()
    {
        var store = Seed();
        PackageJob(store).StoryVersionId = null;
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_VersionNoLongerCurrent_FailsWithInvalidHandoff()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().IsCurrent = false;
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_ManualStoryCarryingAiRequest_FailsWithInvalidHandoff()
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.ChildProfileId = null;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        PackageJob(store).GenerationRequestId = 5;
        var result = await Create(store).ProcessNextAsync();
        Assert.False(result.Success);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_ReconcileBranchWithStalePackageRevision_FailsParentAsStale()
    {
        var (store, _) = await PreparedAsync();
        var branch = Branch(store, GenerationJobOperation.GenerateIllustration);
        store.Repository<MediaAssetGenerationTask>().DeleteRange(store.Items<MediaAssetGenerationTask>());
        branch.LeaseExpiresAt = DateTime.UtcNow.AddHours(-1);
        store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision = 2;
        var finalizer = new RecordingFinalizer();
        await Create(store, finalizer: finalizer).ProcessNextAsync();
        Assert.Equal("STALE_MEDIA_RESULT", finalizer.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessNext_ReconcileBranchWhoseParentMovedVersion_FailsParentAsStale()
    {
        var (store, _) = await PreparedAsync();
        var branch = Branch(store, GenerationJobOperation.GenerateIllustration);
        store.Repository<MediaAssetGenerationTask>().DeleteRange(store.Items<MediaAssetGenerationTask>());
        branch.LeaseExpiresAt = DateTime.UtcNow.AddHours(-1);
        PackageJob(store).StoryVersionId = 11;
        var finalizer = new RecordingFinalizer();
        await Create(store, finalizer: finalizer).ProcessNextAsync();
        Assert.Equal("STALE_MEDIA_RESULT", finalizer.ErrorCode);
    }

    // ---------- MEDIA-PROCESS-BRANCH-NEXT ----------

    [Fact]
    public async Task Gap_ProcessBranch_UnsupportedMediaType_ThrowsArgumentOutOfRange()
    {
        var store = Seed();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Create(store).ProcessBranchNextAsync(MediaType.VocabularyAudio));
    }

    [Fact]
    public async Task Gap_ProcessBranch_AudioBranchWithoutVersion_FailsWithInvalidHandoff()
    {
        var (store, service) = await PreparedAsync();
        Branch(store, GenerationJobOperation.GenerateTts).StoryVersionId = null;
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessBranch_AudioBranchWithoutContext_FailsWithInvalidHandoff()
    {
        var (store, service) = await PreparedAsync();
        Branch(store, GenerationJobOperation.GenerateTts).MediaContextId = null;
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("INVALID_MEDIA_HANDOFF", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessBranch_AudioBranchContextMissing_FailsAsStale()
    {
        var (store, service) = await PreparedAsync();
        Branch(store, GenerationJobOperation.GenerateTts).MediaContextId = 999;
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
    }

    private static async Task<MediaJobProcessResult> ImageTaskAsync(Action<StoryReviewServiceTests.FakeUnitOfWork, MediaAssetGenerationTask> tamper,
        IMediaAlignmentEvaluator? evaluator = null)
    {
        var (store, service) = await PreparedAsync(evaluator: evaluator);
        var task = store.Items<MediaAssetGenerationTask>().OrderBy(x => x.Id).First();
        foreach (var other in store.Items<MediaAssetGenerationTask>().Where(x => x.Id != task.Id)) other.Status = GenerationJobStatus.Cancelled;
        tamper(store, task);
        try { return await service.ProcessBranchNextAsync(MediaType.Illustration); }
        catch (InvalidOperationException ex) { return MediaJobProcessResult.Failed(false, ex.Message); }
    }

    [Fact]
    public async Task Gap_ProcessBranch_ImageTaskAssetMissing_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) => t.MediaAssetId = 999)).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_ImageTaskBeatMissing_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) => t.IllustrationBeatId = 999)).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_ImageTaskSceneMissing_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) =>
            s.Items<IllustrationBeat>().Single(x => x.Id == t.IllustrationBeatId).StorySceneId = 999)).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_ImageTaskContextMissing_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) =>
            s.Repository<MediaContext>().DeleteRange(s.Items<MediaContext>()))).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_ImageAssetFromAnotherVersion_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) =>
            s.Items<MediaAsset>().Single(x => x.Id == t.MediaAssetId).StoryVersionId = 11)).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_StoryLeftMediaProcessing_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) =>
            s.Items<Story>().Single().Status = StoryStatus.Draft)).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_PackageRevisionChanged_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) =>
            s.Items<StoryVersion>().Single().MediaState.MediaPackageRevision = 2)).ErrorCode);

    [Fact]
    public async Task Gap_ProcessBranch_ParentJobMovedVersion_FailsAsStale() =>
        Assert.Equal("STALE_MEDIA_RESULT", (await ImageTaskAsync((s, t) => PackageJob(s).StoryVersionId = 11)).ErrorCode);

    /// <summary>True when the current clock read comes from <paramref name="inner"/> called directly by <paramref name="outer"/>.</summary>
    private static bool ClockReadFrom(string inner, string outer)
    {
        var methods = ServiceFrames();
        var i = methods.IndexOf(inner);
        return i >= 0 && i + 1 < methods.Count && methods[i + 1] == outer;
    }

    /// <summary>MediaGenerationService method names on the current call stack, innermost first.</summary>
    private static List<string> ServiceFrames()
    {
        const string marker = "MediaGenerationService.";
        var methods = new List<string>();
        foreach (var line in Environment.StackTrace.Split('\n'))
        {
            var at = line.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) continue;
            var name = line[(at + marker.Length)..].Split('(')[0];
            if (methods.Count == 0 || methods[^1] != name) methods.Add(name);
        }
        return methods;
    }

    /// <summary>Another worker removes the claimed image-task row right after this worker's freshness check (interleaving at the check's lease read).</summary>
    [Fact]
    public async Task Gap_ProcessBranch_ImageTaskRemovedAfterFreshnessCheck_StaysClaimableAsStaleJob()
    {
        var (store, service) = await PreparedAsync();
        var task = store.Items<MediaAssetGenerationTask>().OrderBy(x => x.Id).First();
        foreach (var other in store.Items<MediaAssetGenerationTask>().Where(x => x.Id != task.Id)) other.Status = GenerationJobStatus.Cancelled;
        var removed = false;
        MediaTestPump.ClockOf(service).OnRead = now =>
        {
            if (!removed && ClockReadFrom("AssertImageTaskClaimAsync", "AssertFreshAsync") && ServiceFrames().Contains("StartAssetAttemptAsync"))
            {
                removed = true;
                store.Repository<MediaAssetGenerationTask>().Delete(task);
            }
            return now;
        };

        MediaJobProcessResult result;
        try { result = await service.ProcessBranchNextAsync(MediaType.Illustration); }
        catch (InvalidOperationException ex) { result = MediaJobProcessResult.Failed(false, ex.Message); }

        Assert.True(removed);
        Assert.False(result.Success);
        // STALE_JOB_RESULT is reported publicly as STALE_MEDIA_RESULT; only that internal code leaves the branch claimed for another worker.
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Equal(GenerationJobStatus.Processing, Branch(store, GenerationJobOperation.GenerateIllustration).Status);
    }

    /// <summary>The branch lease runs out between the freshness check and the final claim check of CompleteBranchAsync (slow worker).</summary>
    [Fact]
    public async Task Gap_ProcessBranch_LeaseExpiresBeforeBranchCompletes_StaysClaimableAsStaleJob()
    {
        var (store, service) = await PreparedAsync();
        var expired = false;
        MediaTestPump.ClockOf(service).OnRead = now =>
        {
            if (ClockReadFrom("RequireClaimedJobAsync", "CompleteBranchAsync")) { expired = true; return now.AddHours(1); }
            return now;
        };

        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);

        Assert.True(expired);
        Assert.False(result.Success);
        // STALE_JOB_RESULT is reported publicly as STALE_MEDIA_RESULT; an expired lease is not a failure, the branch stays claimable.
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Equal(GenerationJobStatus.Processing, Branch(store, GenerationJobOperation.GenerateTts).Status);
    }

    [Fact]
    public async Task Gap_ProcessBranch_ImageAttemptsExhausted_FailsIllustration()
    {
        var result = await ImageTaskAsync((s, t) => s.Items<MediaAsset>().Single(x => x.Id == t.MediaAssetId).AttemptCount = 3);
        Assert.False(result.Success);
        Assert.Equal("ILLUSTRATION_RETRY_EXHAUSTED", result.ErrorCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gap_ProcessBranch_OnlyMissingSafetyEvaluatorBlocksIllustration(bool alignment)
    {
        var evaluator = new SplitEvaluator(
            alignment ? new(MediaEvaluationDecision.Fail, "MEDIA_EVALUATOR_NOT_CONFIGURED") : new(MediaEvaluationDecision.Pass),
            alignment ? new(MediaEvaluationDecision.Pass) : new(MediaEvaluationDecision.Fail, "MEDIA_EVALUATOR_NOT_CONFIGURED"));
        var result = await ImageTaskAsync((_, _) => { }, evaluator);
        if (alignment)
        {
            Assert.True(result.Success);
            return;
        }
        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("MEDIA_EVALUATOR_NOT_CONFIGURED", result.ErrorCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gap_ProcessBranch_OnlySafetyRejectionBlocksIllustration(bool alignment)
    {
        var evaluator = new SplitEvaluator(
            alignment ? new(MediaEvaluationDecision.Fail, "wrong scene") : new(MediaEvaluationDecision.Pass),
            alignment ? new(MediaEvaluationDecision.Pass) : new(MediaEvaluationDecision.Fail, "unsafe detail"));
        var store = Seed();
        var result = await Create(store, evaluator: evaluator).RunPackageAsync();
        if (alignment)
        {
            Assert.True(result.Success);
            return;
        }
        Assert.False(result.Success);
        Assert.Equal("ILLUSTRATION_RETRY_EXHAUSTED", result.ErrorCode);
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.Type == MediaType.Illustration && x.Status == MediaStatus.Ready);
    }

    [Fact]
    public async Task Gap_ProcessBranch_AudioAttemptsExhausted_FailsTts()
    {
        var (store, service) = await PreparedAsync(gate: new FailingAudioGate("AUDIO_DURATION_TOO_SHORT"));
        Assert.Equal("AUDIO_QUALITY_GATE_FAILED", (await service.ProcessBranchNextAsync(MediaType.TtsAudio)).ErrorCode);
        var asset = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);
        asset.AttemptCount = 3;
        var branch = Branch(store, GenerationJobOperation.GenerateTts);
        branch.NextAttemptAt = null;
        branch.Status = GenerationJobStatus.Pending;
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("TTS_RETRY_EXHAUSTED", result.ErrorCode);
    }

    [Fact]
    public async Task Gap_ProcessBranch_DeterministicAudioFailure_MovesAssetToManualReview()
    {
        var (store, service) = await PreparedAsync(gate: new DeterministicFailingAudioGate());
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("AUDIO_QUALITY_GATE_FAILED", result.ErrorCode);
        Assert.Contains(store.Items<MediaAsset>(), x => x.Type == MediaType.TtsAudio && x.Status == MediaStatus.ManualReview);
    }

    [Fact]
    public async Task Gap_ProcessBranch_RetryableAudioFailure_MarksAssetFailed()
    {
        var (store, service) = await PreparedAsync(gate: new FailingAudioGate("AUDIO_DURATION_TOO_SHORT"));
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("AUDIO_QUALITY_GATE_FAILED", result.ErrorCode);
        Assert.Contains(store.Items<MediaAsset>(), x => x.Type == MediaType.TtsAudio && x.Status == MediaStatus.Failed);
    }

    [Fact]
    public async Task Gap_ProcessBranch_ReplacedAudioWhosePreviousWasRemoved_FailsAsStale()
    {
        var store = await ReadyPackageAsync();
        var service = Create(store);
        var target = store.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio && x.IsCurrent);
        await service.RegenerateSegmentAudioAsync(1, 1, target.StorySegmentId!.Value, new(10, 1, false, "regen-audio"));
        var tts = new SideEffectTts(() => target.IsCurrent = false);
        var worker = Create(store, tts: tts);
        Assert.True((await worker.ProcessNextAsync()).Success);
        var result = await worker.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
        Assert.Null(store.Items<MediaAsset>().Single(x => x.ReplacesMediaAssetId == target.Id).ReplacementResolvedAt);
    }

    [Fact]
    public async Task Gap_ProcessBranch_AudioAssetRemovedWhileRecordingFailure_FailsAsStale()
    {
        StoryReviewServiceTests.FakeUnitOfWork? holder = null;
        var tts = new SideEffectTts(() =>
        {
            foreach (var asset in holder!.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio)) asset.IsDeleted = true;
            throw new PermanentMediaGenerationException("TTS_PROVIDER_TEST_FAILURE");
        });
        var (store, service) = await PreparedAsync(tts: tts);
        holder = store;
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.False(result.Success);
        Assert.Equal("STALE_MEDIA_RESULT", result.ErrorCode);
    }

    private sealed class SplitEvaluator(MediaEvaluationResult alignment, MediaEvaluationResult safety)
        : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        Task<MediaEvaluationResult> IMediaAlignmentEvaluator.EvaluateAsync(SceneSpecification s, GeneratedMedia i, CancellationToken ct) =>
            Task.FromResult(alignment);
        Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification s, GeneratedMedia i, CancellationToken ct) =>
            Task.FromResult(safety);
    }

    private sealed class FailingAudioGate(string reason) : IAudioQualityGate
    {
        public AudioQualityGateResult Validate(GeneratedMedia audio, IReadOnlyList<TimingMark> expectedMarks) =>
            AudioQualityGateResult.Fail(reason);
    }

    private sealed class SideEffectTts(Action effect) : ITtsProvider
    {
        public string ConfigurationFingerprint => "test-voice-v1";
        public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
        {
            effect();
            return Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg"));
        }
    }
}
