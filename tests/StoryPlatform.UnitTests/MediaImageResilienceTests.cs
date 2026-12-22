using System.Diagnostics;
using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    private sealed class DeferredImage(string code) : IImageGenerationProvider
    {
        public bool Block { get; set; } = true;
        public int Calls { get; private set; }
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Block) throw new TransientMediaGenerationException(code, retryAfter: TimeSpan.FromSeconds(45));
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    [Theory]
    [InlineData("MEDIA_CIRCUIT_OPEN")]
    [InlineData("MEDIA_PROVIDER_COOLDOWN")]
    [InlineData("GEMINI_IMAGE_HTTP_429")]
    public async Task Deferred_tasks_keep_attempt_budget_and_existing_ready_images(string code)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A\n\nB";
        var provider = new DeferredImage(code) { Block = false };
        var service = Create(store, image: provider);
        await service.ProcessNextAsync();
        Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        var ready = store.Items<MediaAsset>().Single(x => x.Status == MediaStatus.Ready);
        var readyUrl = ready.Url;
        provider.Block = true;
        for (var i = 0; i < 5; i++)
        {
            Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
            var task = store.Items<MediaAssetGenerationTask>().Single(x => x.Status == GenerationJobStatus.Pending);
            Assert.Equal(0, task.AttemptNo);
            Assert.Equal(0, store.Items<MediaAsset>().Single(x => x.Id == task.MediaAssetId).AttemptCount);
            Assert.True(task.NextAttemptAt >= task.QueuedAt.AddSeconds(45));
            MediaTestPump.ClockOf(service).AdvanceTo(task.NextAttemptAt!.Value.AddSeconds(-4));
            var idle = await service.ProcessBranchNextAsync(MediaType.Illustration);
            Assert.False(idle.JobFound);
            Assert.Equal(task.NextAttemptAt, idle.NextPollAtUtc);
            task.NextAttemptAt = null;
        }
        provider.Block = false;
        Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        Assert.Equal(readyUrl, ready.Url);
        Assert.Equal(1, ready.AttemptCount);
        Assert.All(store.Items<MediaAssetGenerationTask>(), task => Assert.Equal(GenerationJobStatus.Completed, task.Status));
    }

    private sealed class FaultingEvaluators(string failure) : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public bool SafetyStarted { get; private set; }
        public bool SafetyFinished { get; private set; }
        public Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
            => failure == "alignment" ? Task.FromException<MediaEvaluationResult>(new TransientMediaGenerationException("ALIGNMENT_EVALUATOR_HTTP_503"))
                : failure == "circuit" ? Task.FromException<MediaEvaluationResult>(new TransientMediaGenerationException("MEDIA_CIRCUIT_OPEN"))
                : Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
        async Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
        {
            SafetyStarted = true;
            try
            {
                if (failure == "timeout") await Task.Delay(Timeout.Infinite, ct);
                else await Task.Yield();
                if (failure == "safety") throw new TransientMediaGenerationException("SAFETY_EVALUATOR_HTTP_503");
                return new(MediaEvaluationDecision.Pass);
            }
            finally { SafetyFinished = true; }
        }
    }

    [Theory]
    [InlineData("alignment", "ALIGNMENT_EVALUATOR_HTTP_503")]
    [InlineData("safety", "SAFETY_EVALUATOR_HTTP_503")]
    [InlineData("timeout", "MEDIA_PROVIDER_TIMEOUT")]
    [InlineData("circuit", "MEDIA_CIRCUIT_OPEN")]
    public async Task Parallel_evaluator_failures_are_observed_and_never_uploaded(string failure, string code)
    {
        var store = Seed();
        var evaluator = new FaultingEvaluators(failure);
        store.Items<StoryVersion>().Single().Content = "A";
        var storage = new RecordingMediaStorage();
        var service = Create(store, evaluator: evaluator, storage: storage, options: new()
        {
            ParallelImageEvaluation = true,
            Images = new() { ProviderTimeoutSeconds = 1 }
        });
        await service.ProcessNextAsync();
        var result = await service.ProcessBranchNextAsync(MediaType.Illustration);
        Assert.False(result.Success);
        Assert.Equal(code, store.Items<MediaAssetGenerationTask>().Single().ErrorCode);
        Assert.Equal(1, store.Items<MediaAsset>().Single().AttemptCount);
        Assert.True(evaluator.SafetyStarted);
        Assert.True(evaluator.SafetyFinished);
        Assert.Empty(storage.UploadedPaths);
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.Status == MediaStatus.Ready);
    }

    private sealed class FlakyEvaluators : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public int AlignmentCalls { get; private set; }
        public int SafetyCalls { get; private set; }
        public Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
            => ++AlignmentCalls == 1
                ? Task.FromException<MediaEvaluationResult>(new TaskCanceledException("timed out", new TimeoutException()))
                : Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
        Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
            => ++SafetyCalls == 1
                ? Task.FromException<MediaEvaluationResult>(new TransientMediaGenerationException("SAFETY_EVALUATOR_HTTP_503"))
                : Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
    }

    [Fact]
    public async Task Hung_or_transient_check_is_repeated_on_the_same_image_instead_of_regenerating()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A";
        var image = new SwitchableImage();
        var evaluator = new FlakyEvaluators();
        var storage = new RecordingMediaStorage();
        var service = Create(store, image: image, evaluator: evaluator, storage: storage);
        await service.ProcessNextAsync();

        Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);

        Assert.Equal(1, image.Calls);
        Assert.Equal((2, 2), (evaluator.AlignmentCalls, evaluator.SafetyCalls));
        var asset = Assert.Single(store.Items<MediaAsset>());
        Assert.Equal((MediaStatus.Ready, ValidationStatus.Passed, 1), (asset.Status, asset.ValidationStatus, asset.AttemptCount));
        Assert.Single(storage.UploadedPaths);
    }

    private sealed class TimedEvaluators : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public async Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification spec, GeneratedMedia media, CancellationToken ct)
        { await Task.Delay(200, ct); return new(MediaEvaluationDecision.Pass); }
        async Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification spec, GeneratedMedia media, CancellationToken ct)
        { await Task.Delay(100, ct); return new(MediaEvaluationDecision.Pass); }
    }

    [Fact]
    [Trait("Category", "MediaBenchmark")]
    public async Task Controlled_evaluation_benchmark_records_both_modes_with_identical_inputs()
    {
        var measurements = new List<object>();
        foreach (var parallel in new[] { false, true })
        {
            var durations = new List<double>();
            for (var i = 0; i < 5; i++)
            {
                var store = Seed();
                store.Items<StoryVersion>().Single().Content = "A";
                var service = Create(store, evaluator: new TimedEvaluators(), options: new() { ParallelImageEvaluation = parallel });
                await service.ProcessNextAsync();
                var timer = Stopwatch.StartNew();
                Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
                durations.Add(timer.Elapsed.TotalMilliseconds);
                Assert.Single(store.Items<MediaAsset>(), x => x.Status == MediaStatus.Ready);
            }
            measurements.Add(new { parallel, samples = durations.Count, averageMs = durations.Average(), p95Ms = durations.Order().Last() });
        }
        Console.WriteLine("MEDIA_CONTROLLED_BENCHMARK " + JsonSerializer.Serialize(measurements));
    }

    private sealed class AlwaysFailingImage : IImageGenerationProvider
    {
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default) =>
            throw new PermanentMediaGenerationException("IMAGE_PROVIDER_TEST_FAILURE");
    }

    private static async Task DrainImageBranchAsync(MediaGenerationService service)
    {
        while ((await service.ProcessBranchNextAsync(MediaType.Illustration)).JobFound) { }
    }

    [Fact]
    public async Task Retry_requeues_failed_images_while_parent_job_is_still_processing()
    {
        var store = Seed();
        var service = Create(store, image: new AlwaysFailingImage());
        await service.ProcessNextAsync();
        await DrainImageBranchAsync(service);
        var parent = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        var branch = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration);
        Assert.Equal(GenerationJobStatus.Processing, parent.Status);
        Assert.Equal(GenerationJobStatus.Failed, branch.Status);
        var parentToken = parent.ConcurrencyToken;

        var progress = await service.RetryAsync(1, 1);

        Assert.Equal(GenerationJobStatus.Processing, parent.Status);
        Assert.NotEqual(parentToken, parent.ConcurrencyToken);
        Assert.Equal(GenerationJobStatus.Processing, branch.Status);
        Assert.Null(branch.ErrorCode);
        Assert.All(store.Items<MediaAssetGenerationTask>(), t =>
        {
            Assert.Equal(GenerationJobStatus.Pending, t.Status);
            Assert.Equal(0, t.AttemptNo);
            Assert.Null(t.ErrorCode);
        });
        Assert.All(store.Items<MediaAsset>().Where(x => x.Type == MediaType.Illustration), a =>
        {
            Assert.Equal(MediaStatus.Queued, a.Status);
            Assert.Equal(0, a.AttemptCount);
        });
        Assert.Equal(StoryStatus.MediaProcessing, store.Items<Story>().Single().Status);
        Assert.Equal(2, progress.Images.QueuedCount);
    }

    [Fact]
    public async Task Retry_leaves_ready_images_and_audio_branch_untouched()
    {
        var store = Seed();
        var service = Create(store, image: new FailSecondImageProvider());
        await service.ProcessNextAsync();
        await DrainImageBranchAsync(service);
        var ready = store.Items<MediaAsset>().Single(x => x.Type == MediaType.Illustration && x.Status == MediaStatus.Ready);
        var readyUrl = ready.Url;
        var audioBranch = store.Items<StoryGenerationJob>().Single(x => x.Operation != GenerationJobOperation.GenerateMediaPackage
            && x.Operation != GenerationJobOperation.GenerateIllustration && x.ParentJobId != null);
        var audioStatus = audioBranch.Status;

        await service.RetryAsync(1, 1);

        Assert.Equal(MediaStatus.Ready, ready.Status);
        Assert.Equal(readyUrl, ready.Url);
        Assert.Equal(audioStatus, audioBranch.Status);
        Assert.Single(store.Items<MediaAssetGenerationTask>(), t => t.Status == GenerationJobStatus.Pending);
    }

    [Fact]
    public async Task Retry_requeues_failed_audio_at_once_while_images_are_still_being_drawn()
    {
        var store = Seed();
        var broken = true;
        var spoken = new List<string>();
        var service = Create(store, tts: new BudgetTts((text, _) =>
        {
            if (broken && spoken.Count == 1) throw new PermanentMediaGenerationException("TTS_PROVIDER_REJECTED");
            spoken.Add(text);
            return Task.FromResult(new GeneratedMedia([82, 73, 70, 70, 0, 0, 0, 0, 87, 65, 86, 69], "audio/wav"));
        }));
        await service.ProcessNextAsync();
        Assert.False((await service.ProcessBranchNextAsync(MediaType.TtsAudio)).Success);
        var parent = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        var audio = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateTts);
        var images = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration);
        Assert.Equal(GenerationJobStatus.Failed, audio.Status);
        Assert.Equal(GenerationJobStatus.Processing, images.Status);
        var ready = store.Items<MediaAsset>().Single(x => x.Type == MediaType.TtsAudio && x.Status == MediaStatus.Ready);
        var (readyUrl, parentToken, imageToken) = (ready.Url, parent.ConcurrencyToken, images.ConcurrencyToken);
        var imageTasks = store.Items<MediaAssetGenerationTask>().Select(x => (x.Id, x.Status, x.ConcurrencyToken)).ToArray();

        broken = false;
        var progress = await service.RetryAsync(1, 1);

        Assert.Equal("Pending", progress.Audio.Status);
        Assert.Null(progress.Audio.ErrorCode);
        Assert.Equal(GenerationJobStatus.Processing, parent.Status);
        // Token đổi để lượt quét đã đọc trạng thái lỗi cũ không đánh hỏng cả gói.
        Assert.NotEqual(parentToken, parent.ConcurrencyToken);
        // Tranh đang vẽ không bị động tới.
        Assert.Equal((GenerationJobStatus.Processing, imageToken), (images.Status, images.ConcurrencyToken));
        Assert.Equal(imageTasks, store.Items<MediaAssetGenerationTask>().Select(x => (x.Id, x.Status, x.ConcurrencyToken)).ToArray());

        Assert.True((await service.ProcessBranchNextAsync(MediaType.TtsAudio)).Success);
        Assert.Equal((MediaStatus.Ready, readyUrl), (ready.Status, ready.Url));
        Assert.Equal(spoken.Count, spoken.Distinct().Count()); // đoạn đã đọc xong không đọc lại
        await DrainImageBranchAsync(service);
        await service.ProcessNextAsync();
        Assert.True((await service.GetProgressAsync(1, 1)).IsAwaitingConfirmation);
    }

    [Fact]
    public async Task Retry_requeues_both_branches_when_images_and_audio_failed_before_the_package_was_closed()
    {
        var store = Seed();
        var service = Create(store, image: new AlwaysFailingImage(),
            tts: new BudgetTts((_, _) => throw new PermanentMediaGenerationException("TTS_PROVIDER_REJECTED")));
        await service.ProcessNextAsync();
        await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        await DrainImageBranchAsync(service);

        var progress = await service.RetryAsync(1, 1);

        Assert.Equal("Pending", progress.Audio.Status);
        Assert.Equal(2, progress.Images.QueuedCount);
        Assert.All(store.Items<MediaAsset>(), x => Assert.Equal((MediaStatus.Queued, 0), (x.Status, x.AttemptCount)));
    }

    [Fact]
    public async Task Retry_is_rejected_while_audio_is_already_waiting_for_its_own_retry()
    {
        var store = Seed();
        var service = Create(store, tts: new BudgetTts((_, _) => throw new TimeoutException()), options: new() { AssetMaxAttempts = 3 });
        await service.ProcessNextAsync();
        await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.Equal(GenerationJobStatus.Pending, store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateTts).Status);
        await Assert.ThrowsAsync<ConflictException>(() => service.RetryAsync(1, 1));
    }

    [Fact]
    public async Task Retry_is_rejected_while_image_branch_is_still_running()
    {
        var store = Seed();
        var service = Create(store);
        await service.ProcessNextAsync();
        await Assert.ThrowsAsync<ConflictException>(() => service.RetryAsync(1, 1));
    }

    [Fact]
    public async Task Retry_uses_the_full_path_when_parent_job_already_failed()
    {
        var store = Seed();
        var service = Create(store, image: new AlwaysFailingImage());
        await service.ProcessNextAsync();
        await DrainImageBranchAsync(service);
        var parent = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        parent.Status = GenerationJobStatus.Failed;

        await service.RetryAsync(1, 1);

        Assert.Equal(GenerationJobStatus.Pending, parent.Status);
        Assert.Equal(JobStage.MediaPending, parent.Stage);
    }
}
