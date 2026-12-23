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

    [Fact]
    public async Task A_provider_that_stays_busy_is_reported_then_given_up_and_can_be_retried()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A";
        var provider = new DeferredImage("GEMINI_IMAGE_HTTP_429");
        var service = Create(store, image: provider);
        await service.ProcessNextAsync();
        var clock = MediaTestPump.ClockOf(service);
        Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        var task = store.Items<MediaAssetGenerationTask>().Single();
        var started = task.QueuedAt;

        clock.AdvanceTo(started.AddMinutes(29));
        Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        Assert.Equal(GenerationJobStatus.Pending, task.Status);
        var images = (await service.GetProgressAsync(1, 1)).Images;
        Assert.Equal((1, started, started.AddMinutes(30)), (images.WaitingCount, images.WaitingSince!.Value, images.StopsWaitingAt!.Value));

        clock.AdvanceTo(started.AddMinutes(31));
        Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        Assert.Equal((GenerationJobStatus.Failed, "MEDIA_PROVIDER_WAIT_EXCEEDED", 0), (task.Status, task.ErrorCode, task.AttemptNo));
        images = (await service.GetProgressAsync(1, 1)).Images;
        Assert.Equal(("Failed", 0), (images.Status, images.WaitingCount));

        provider.Block = false;
        await service.RetryAsync(1, 1);
        Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        Assert.Equal(GenerationJobStatus.Completed, task.Status);
    }

    [Fact]
    public async Task A_real_failure_between_busy_replies_starts_a_new_wait()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A";
        var service = Create(store, image: new DeferredImage("GEMINI_IMAGE_HTTP_429"));
        await service.ProcessNextAsync();
        Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        var task = store.Items<MediaAssetGenerationTask>().Single();
        task.ErrorCode = "MEDIA_PROVIDER_TIMEOUT";
        MediaTestPump.ClockOf(service).AdvanceTo(task.QueuedAt.AddMinutes(40));
        Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        Assert.Equal(GenerationJobStatus.Pending, task.Status);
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

    private static void DeferSceneIllustrations(StoryReviewServiceTests.FakeUnitOfWork store)
    {
        var sceneIds = store.Items<MediaAsset>().Where(x => x.Type == MediaType.Illustration).Select(x => x.Id).ToHashSet();
        foreach (var task in store.Items<MediaAssetGenerationTask>().Where(x => sceneIds.Contains(x.MediaAssetId)))
            task.NextAttemptAt = DateTime.UtcNow.AddMinutes(10);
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
        SeedPicturePrediction(store);
        var storage = new RecordingMediaStorage();
        var service = Create(store, evaluator: evaluator, storage: storage, options: new()
        {
            ParallelImageEvaluation = true,
            Images = new() { ProviderTimeoutSeconds = 1 }
        });
        await service.ProcessNextAsync();
        DeferSceneIllustrations(store);
        var result = await service.ProcessBranchNextAsync(MediaType.Illustration);
        Assert.False(result.Success);
        Assert.Equal(code, store.Items<MediaAssetGenerationTask>().Single(x => x.ErrorCode != null).ErrorCode);
        Assert.Equal(1, store.Items<MediaAsset>().Single(x => x.AttemptCount > 0).AttemptCount);
        Assert.True(evaluator.SafetyStarted);
        Assert.True(evaluator.SafetyFinished);
        Assert.Empty(storage.UploadedPaths);
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.Status == MediaStatus.Ready);
    }

    // The first safety call hangs; what the second one answers is up to the test.
    private sealed class SlowSafety(Func<Task<MediaEvaluationResult>> second, bool firstAnswersLater = false)
        : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public int SafetyCalls;
        public bool FirstCancelled { get; private set; }
        public Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
            => Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
        async Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
        {
            if (Interlocked.Increment(ref SafetyCalls) > 1) return await second();
            if (firstAnswersLater)
            {
                await Task.Delay(200, ct);
                return new(MediaEvaluationDecision.Pass);
            }
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { FirstCancelled = true; throw; }
            throw new InvalidOperationException();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Slow_check_gets_a_second_call_and_the_first_answer_counts(bool passes)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A";
        var evaluator = new SlowSafety(() => Task.FromResult(new MediaEvaluationResult(
            passes ? MediaEvaluationDecision.Pass : MediaEvaluationDecision.Fail, "blood")));
        var service = Create(store, evaluator: evaluator, options: new() { ImageEvaluationSecondCallMilliseconds = 30 });
        await service.ProcessNextAsync();

        await service.ProcessBranchNextAsync(MediaType.Illustration).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal((2, true), (evaluator.SafetyCalls, evaluator.FirstCancelled));
        Assert.Equal(passes, Assert.Single(store.Items<MediaAsset>()).Status == MediaStatus.Ready);
    }

    [Fact]
    public async Task Failed_second_call_does_not_discard_the_first_check()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A";
        var evaluator = new SlowSafety(() => Task.FromException<MediaEvaluationResult>(
            new TransientMediaGenerationException("SAFETY_EVALUATOR_HTTP_503")), firstAnswersLater: true);
        var service = Create(store, evaluator: evaluator, options: new() { ImageEvaluationSecondCallMilliseconds = 30 });
        await service.ProcessNextAsync();

        Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);

        Assert.Equal(2, evaluator.SafetyCalls);
        Assert.Equal(MediaStatus.Ready, Assert.Single(store.Items<MediaAsset>()).Status);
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
        Assert.Equal((0, 2), (evaluator.AlignmentCalls, evaluator.SafetyCalls));
        var asset = Assert.Single(store.Items<MediaAsset>());
        Assert.Equal((MediaStatus.Ready, ValidationStatus.Passed, 1), (asset.Status, asset.ValidationStatus, asset.AttemptCount));
        Assert.Single(storage.UploadedPaths);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_listening_images_need_alignment_and_every_image_needs_safety(bool parallel)
    {
        var store = Seed();
        SeedPicturePrediction(store);
        var evaluator = new FlakyEvaluators();
        var service = Create(store, evaluator: evaluator, options: new() { ParallelImageEvaluation = parallel });

        Assert.True((await service.RunPackageAsync()).Success);

        var images = store.Items<MediaAsset>().Where(x => x.Type is MediaType.Illustration or MediaType.ListeningImage).ToList();
        Assert.Contains(images, x => x.Type == MediaType.Illustration);
        Assert.Equal(2, images.Count(x => x.Type == MediaType.ListeningImage));
        // Each evaluator times out or fails transiently once, then succeeds on retry.
        Assert.Equal(3, evaluator.AlignmentCalls);
        Assert.Equal(images.Count + 1, evaluator.SafetyCalls);
        foreach (var image in images)
        {
            using var result = System.Text.Json.JsonDocument.Parse(image.ValidationResultJson!);
            Assert.Equal(image.Type == MediaType.ListeningImage, result.RootElement.GetProperty("alignmentScore").GetString() != null);
            Assert.Equal("Pass", result.RootElement.GetProperty("safetyScore").GetString());
        }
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
                SeedPicturePrediction(store);
                var service = Create(store, evaluator: new TimedEvaluators(), options: new() { ParallelImageEvaluation = parallel });
                await service.ProcessNextAsync();
                DeferSceneIllustrations(store);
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

    private sealed class CountingEvaluators : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public int AlignmentCalls { get; private set; }
        public int SafetyCalls { get; private set; }
        public Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
        {
            AlignmentCalls++;
            return Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
        }
        Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
        {
            SafetyCalls++;
            return Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
        }
    }

    private sealed class PanelImages(bool sheet) : IImageGenerationProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<SceneSpecification> Calls { get; } = [];
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls.Enqueue(specification);
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png",
                sheet ? new Dictionary<string, string> { [GeneratedImageMetadata.MatchCheck] = "true" } : null));
        }
    }

    private sealed class NeverMatches : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public int SafetyCalls { get; private set; }
        public Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct) =>
            Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Fail, "Khác cảnh"));
        Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification specification, GeneratedMedia media, CancellationToken ct)
        {
            SafetyCalls++;
            return Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
        }
    }

    [Fact]
    public async Task Story_picture_that_keeps_missing_its_scene_goes_to_the_reviewer_on_the_last_try()
    {
        var store = Seed();
        var evaluators = new NeverMatches();
        var images = new PanelImages(true);
        var service = Create(store, image: images, evaluator: evaluators);
        await service.ProcessNextAsync();
        for (var i = 0; i < 12; i++)
        {
            foreach (var task in store.Items<MediaAssetGenerationTask>().Where(x => x.Status == GenerationJobStatus.Pending)) task.NextAttemptAt = null;
            await DrainImageBranchAsync(service);
        }
        // Before sheets existed these pictures were only checked for safety, so the last try keeps that rule.
        Assert.All(store.Items<MediaAsset>().Where(x => x.Type == MediaType.Illustration), x =>
            Assert.Equal((MediaStatus.Ready, 3), (x.Status, x.AttemptCount)));
        Assert.True(evaluators.SafetyCalls >= 3);
        // That last try has no match check, so it must not come from a shared sheet.
        Assert.All(images.Calls.GroupBy(x => x.StorySceneId), x => Assert.Equal([false, false, true], x.Select(call => call.DrawAlone)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Story_picture_cut_from_a_sheet_must_also_match_its_scene(bool sheet)
    {
        var store = Seed();
        var evaluators = new CountingEvaluators();
        var service = Create(store, image: new PanelImages(sheet), evaluator: evaluators);
        await service.ProcessNextAsync();
        await DrainImageBranchAsync(service);
        Assert.True(evaluators.SafetyCalls > 0);
        Assert.Equal(sheet ? evaluators.SafetyCalls : 0, evaluators.AlignmentCalls);
    }

    [Fact]
    public async Task CharacterPortrait_ReusesSingleAssetAndSkipsAlignment_WhilePicturePredictionRunsAlignment()
    {
        var store = Seed();
        store.Seed(new ListeningInteraction
        {
            Id = 71, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.WhoSaidIt,
            AnchorOffset = 3, SourceQuote = "Ai đó?", MatchFeedback = "Giỏi quá!"
        });
        store.Seed(new ListeningInteractionOption { Id = 90, ListeningInteractionId = 71, SortOrder = 0, Text = "Thỏ Trắng", IsMatch = true, ImageDescription = "Thỏ trắng nhỏ" });
        store.Seed(new ListeningInteraction
        {
            Id = 72, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.CharacterLetter,
            AnchorOffset = 3, CharacterName = "  thỏ   trắng ", BlankIndex = 0, MatchFeedback = "Hay quá!"
        });
        store.Seed(new ListeningInteractionOption { Id = 91, ListeningInteractionId = 72, SortOrder = 0, Text = "th", IsMatch = true, ImageDescription = "Thỏ trắng đang cười" });
        store.Seed(new ListeningInteraction
        {
            Id = 73, StoryVersionId = 10, TargetAge = 9, Type = ListeningInteractionType.RelationshipMap,
            AnchorOffset = 3, Prompt = "Nối nhân vật", MatchFeedback = "Đúng rồi!"
        });
        store.Seed(new ListeningInteractionOption { Id = 92, ListeningInteractionId = 73, SortOrder = 0, Role = ListeningOptionRole.Node, Text = "Thỏ Trắng", ImageDescription = "Thỏ trắng hiền lành" });
        store.Seed(new ListeningInteraction
        {
            Id = 74, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.PicturePrediction,
            AnchorOffset = 3, RevealOffset = 4, Prompt = "Chuyện gì xảy ra?", WaitFeedback = "Nghe tiếp nhé!"
        });
        store.Seed(new ListeningInteractionOption { Id = 93, ListeningInteractionId = 74, SortOrder = 0, Text = "Cầu vồng", IsMatch = true, ImageDescription = "Cầu vồng trên rừng" });

        var images = new CountingImages();
        var evaluators = new CountingEvaluators();
        var storage = new RecordingMediaStorage();
        var service = Create(store, image: images, evaluator: evaluators, storage: storage);
        await service.ProcessNextAsync();
        DeferSceneIllustrations(store);
        await DrainImageBranchAsync(service);

        var listeningAssets = store.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningImage).ToArray();
        Assert.Equal(4, listeningAssets.Length);
        Assert.All(listeningAssets, x =>
        {
            Assert.Equal(MediaStatus.Ready, x.Status);
            Assert.Equal(ValidationStatus.Passed, x.ValidationStatus);
            Assert.False(string.IsNullOrWhiteSpace(x.Url));
        });
        var portraitAssets = listeningAssets.Where(x => x.ListeningInteractionId is 71 or 72 or 73).ToArray();
        Assert.Single(portraitAssets.Select(x => x.Url).Distinct());
        // 1 portrait draw + 1 PicturePrediction draw = 2 AI calls; 3 portrait assets share 1 URL.
        Assert.Equal(2, images.Calls);
        // Alignment runs ONLY for PicturePrediction (not for the character portrait).
        Assert.Equal(1, evaluators.AlignmentCalls);
        // Safety runs for every generated image (1 portrait + 1 PicturePrediction).
        Assert.Equal(2, evaluators.SafetyCalls);
    }

    [Fact]
    public async Task ReadingOnlyStory_UsesDefaultOneIllustrationPerScene()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "Cảnh một.\n\nCảnh hai.";
        var service = Create(store);
        await service.ProcessNextAsync();
        var beats = store.Items<IllustrationBeat>().ToArray();
        Assert.Equal(2, beats.Length);
        Assert.All(beats, b => Assert.Equal(1, b.BeatOrder));
    }

    [Fact]
    public async Task CharacterPortrait_ConcurrentWorkers_DrawOnlyOnceAndShareUrl()
    {
        var store = Seed();
        store.Seed(new ListeningInteraction
        {
            Id = 71, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.WhoSaidIt,
            AnchorOffset = 3, SourceQuote = "Ai đó?", MatchFeedback = "Giỏi quá!"
        });
        store.Seed(new ListeningInteractionOption { Id = 90, ListeningInteractionId = 71, SortOrder = 0, Text = "Cáo Đỏ", IsMatch = true, ImageDescription = "Cáo đỏ nhỏ" });
        store.Seed(new ListeningInteraction
        {
            Id = 72, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.CharacterLetter,
            AnchorOffset = 3, CharacterName = "cáo đỏ", BlankIndex = 0, MatchFeedback = "Hay quá!"
        });
        store.Seed(new ListeningInteractionOption { Id = 91, ListeningInteractionId = 72, SortOrder = 0, Text = "c", IsMatch = true, ImageDescription = "Cáo đỏ tươi cười" });

        var images = new BlockingImages();
        var storage = new RecordingMediaStorage();
        var first = Create(store, image: images, storage: storage);
        var second = Create(store, image: images, storage: storage);
        await first.ProcessNextAsync();
        DeferSceneIllustrations(store);

        var t1 = first.ProcessBranchNextAsync(MediaType.Illustration);
        await images.Started(0);
        var t2 = second.ProcessBranchNextAsync(MediaType.Illustration);
        // Wait briefly to confirm the second worker blocks on the portrait lock instead of drawing a second portrait.
        await Task.Delay(100);
        Assert.Equal(1, images.Calls);
        images.Release(0);
        Assert.True((await t1).Success);
        Assert.True((await t2).Success);

        Assert.Equal(1, images.Calls);
        var portraits = store.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningImage).ToArray();
        Assert.Equal(2, portraits.Length);
        Assert.All(portraits, p =>
        {
            Assert.Equal(MediaStatus.Ready, p.Status);
            Assert.Equal(ValidationStatus.Passed, p.ValidationStatus);
        });
        Assert.Single(portraits.Select(p => p.Url).Distinct());
    }

    [Fact]
    public async Task CharacterPortrait_WithRegenerationFeedbackOrReplacement_DrawsFreshInsteadOfReusing()
    {
        var store = Seed();
        store.Seed(new ListeningInteraction
        {
            Id = 71, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.WhoSaidIt,
            AnchorOffset = 3, SourceQuote = "Ai đó?", MatchFeedback = "Giỏi quá!"
        });
        store.Seed(new ListeningInteractionOption { Id = 90, ListeningInteractionId = 71, SortOrder = 0, Text = "Gấu Nâu", IsMatch = true, ImageDescription = "Gấu nâu hiền" });
        store.Seed(new ListeningInteraction
        {
            Id = 72, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.CharacterLetter,
            AnchorOffset = 3, CharacterName = "Gấu Nâu", BlankIndex = 0, MatchFeedback = "Hay quá!"
        });
        store.Seed(new ListeningInteractionOption { Id = 91, ListeningInteractionId = 72, SortOrder = 0, Text = "g", IsMatch = true, ImageDescription = "Gấu nâu cười" });

        var images = new CountingImages();
        var service = Create(store, image: images, storage: new RecordingMediaStorage());
        await service.ProcessNextAsync();
        DeferSceneIllustrations(store);

        // Set RegenerationFeedback on one portrait asset before generating so it must not reuse the other one.
        var secondAsset = store.Items<MediaAsset>().Single(x => x.ListeningInteractionId == 72 && x.Type == MediaType.ListeningImage);
        secondAsset.RegenerationFeedback = "Draw a brighter smile";

        await DrainImageBranchAsync(service);

        Assert.Equal(2, images.Calls);
        var portraits = store.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningImage).ToArray();
        Assert.Equal(2, portraits.Select(p => p.Url).Distinct().Count());
    }
}
