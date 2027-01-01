using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    private sealed class BlockingImages : IImageGenerationProvider
    {
        private readonly TaskCompletionSource[] _started = Enumerable.Range(0, 8).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly TaskCompletionSource[] _release = Enumerable.Range(0, 8).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private int _calls;
        public int Calls => _calls;
        public Task Started(int index) => _started[index].Task.WaitAsync(TimeSpan.FromSeconds(5));
        public void Release(int index) => _release[index].TrySetResult();
        public void ReleaseAll() { foreach (var gate in _release) gate.TrySetResult(); }
        public async Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            _started[index].TrySetResult();
            await _release[index].Task.WaitAsync(cancellationToken);
            return new GeneratedMedia([1, 2, 3], "image/png");
        }
    }

    [Fact]
    public async Task IndependentProcessorsRunTwoImagesAndLeaveThirdWaitingUntilOneCompletes()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        var provider = new BlockingImages();
        var imageOptions = new MediaGenerationOptions { MaxConcurrentImagesPerStory = 2 };
        var first = Create(store, image: provider, options: imageOptions);
        var second = Create(store, image: provider, options: imageOptions);
        var third = Create(store, image: provider, options: imageOptions);
        await first.ProcessNextAsync();
        var task1 = first.ProcessBranchNextAsync(MediaType.Illustration);
        await provider.Started(0);
        var task2 = second.ProcessBranchNextAsync(MediaType.Illustration);
        await provider.Started(1);
        try
        {
            Assert.False((await third.ProcessBranchNextAsync(MediaType.Illustration).WaitAsync(TimeSpan.FromSeconds(5))).JobFound);
            Assert.Equal(2, provider.Calls);
            var progress = await third.GetProgressAsync(1, 1);
            Assert.Equal(2, progress.Images.RunningCount);
            Assert.Equal(1, progress.Images.QueuedCount);
            Assert.Equal(StoryStatus.MediaProcessing, store.Items<Story>().Single().Status);
            provider.Release(0);
            Assert.True((await task1).Success);
            var task3 = third.ProcessBranchNextAsync(MediaType.Illustration);
            await provider.Started(2);
            Assert.Equal(2, store.Items<MediaAssetGenerationTask>().Count(x => x.Status == GenerationJobStatus.Processing));
            provider.Release(2);
            Assert.True((await task3).Success);
            provider.Release(1);
            Assert.True((await task2).Success);
            Assert.True((await first.RunPackageAsync()).Success);
            Assert.Equal(3, provider.Calls);
            Assert.All(store.Items<MediaAssetGenerationTask>(), x => Assert.Equal(GenerationJobStatus.Completed, x.Status));
            Assert.Equal(3, store.Items<MediaAssetGenerationTask>().Select(x => x.MediaAssetId).Distinct().Count());
        }
        finally { provider.ReleaseAll(); await Task.WhenAll(task1, task2); }
    }

    private sealed class RejectingStorage(string code) : IMediaStorage
    {
        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default) =>
            throw new PermanentMediaGenerationException(code);
        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CountingImages : IImageGenerationProvider
    {
        public int Calls { get; private set; }
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    [Theory]
    [InlineData("MEDIA_STORAGE_UPLOAD_REJECTED", 1)]
    [InlineData("MEDIA_STORAGE_UPLOAD_QUOTA_EXCEEDED", 1)]
    [InlineData("MEDIA_STORAGE_UPLOAD_INVALID", 3)]
    public async Task UnusableStorageStopsTheWaitingImagesButOneBadFileDoesNot(string code, int expectedImageCalls)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        var images = new CountingImages();
        var service = Create(store, image: images, storage: new RejectingStorage(code));
        await service.ProcessNextAsync();

        for (var i = 0; i < 4; i++) await service.ProcessBranchNextAsync(MediaType.Illustration);

        Assert.Equal(expectedImageCalls, images.Calls);
        Assert.Equal(3, store.Items<MediaAssetGenerationTask>().Count);
        Assert.All(store.Items<MediaAssetGenerationTask>(), x =>
        {
            Assert.Equal(GenerationJobStatus.Failed, x.Status);
            Assert.Equal(code, x.ErrorCode);
        });
        var branch = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration);
        Assert.Equal(GenerationJobStatus.Failed, branch.Status);
        Assert.Equal(code, branch.ErrorCode);
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(1, 1)]
    public async Task AudioBranchReadsSeveralClipsAtOnceUpToTheLimit(int limit, int expectedInFlight)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = string.Join("\n\n", Enumerable.Range(1, 8).Select(x => $"Đoạn {x}."));
        var tts = new ConcurrencyTrackingTtsProvider();
        var storage = new RecordingMediaStorage();
        var service = Create(store, tts: tts, storage: storage, options: new MediaGenerationOptions { AudioClipConcurrencyPerStory = limit });

        Assert.True((await service.RunPackageAsync()).Success);

        var audio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToArray();
        Assert.Equal(expectedInFlight, tts.MaxInFlight);
        Assert.Equal(audio.Length, tts.Calls);
        Assert.Equal(8, audio.Length);
        Assert.All(audio, x => Assert.Equal((MediaStatus.Ready, 1), (x.Status, x.AttemptCount)));
        Assert.Equal(audio.Length, audio.Select(x => x.Url).Distinct().Count());
    }

    /// <summary>Audio mang đúng chữ đã đọc, câu sau xong trước câu trước; một câu lỗi lần đầu.</summary>
    private sealed class EchoTts(string? failOnce) : ITtsProvider
    {
        private int _failed;
        private int _calls;
        public int Calls => _calls;
        public System.Collections.Concurrent.ConcurrentQueue<string> Texts { get; } = [];
        public async Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
        {
            Texts.Enqueue(exactSceneText);
            var order = Interlocked.Increment(ref _calls);
            await Task.Delay(Math.Max(1, 40 - order * 5), cancellationToken);
            if (exactSceneText == failOnce && Interlocked.Exchange(ref _failed, 1) == 0)
                throw new TransientMediaGenerationException("GEMINI_TTS_HTTP_503");
            return new GeneratedMedia(System.Text.Encoding.UTF8.GetBytes(exactSceneText), "audio/mpeg");
        }
    }

    private sealed class ContentStorage : IMediaStorage
    {
        public Dictionary<string, string> Files { get; } = [];
        public async Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(content);
            Files[storagePath] = await reader.ReadToEndAsync(cancellationToken);
            return storagePath;
        }
        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) => Task.FromResult(storagePath);
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task SlowFirstClipDoesNotBlockPersistenceOrRefillingTheWindow()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "Một.\n\nHai.\n\nBa.";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tts = new BudgetTts(async (text, ct) =>
        {
            if (text == "Một.") await release.Task.WaitAsync(ct);
            if (text == "Ba.")
            {
                third.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            return new GeneratedMedia(System.Text.Encoding.UTF8.GetBytes(text), "audio/mpeg");
        });
        var storage = new ContentStorage();
        var service = Create(store, storage: storage, tts: tts, options: new() { AudioClipConcurrencyPerStory = 2 });
        Assert.True((await service.ProcessNextAsync()).Success);
        var run = service.ProcessBranchNextAsync(MediaType.TtsAudio);
        try
        {
            await third.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(run.IsCompleted);
            Assert.Contains("Hai.", storage.Files.Values);
        }
        finally { release.TrySetResult(); }
        Assert.True((await run).Success);
    }

    [Fact]
    public async Task CooldownPreservesFinishedClipsAndDoesNotChargeBlockedAttempts()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "Một.\n\nHai.\n\nBa.\n\nBốn.";
        var read = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var tts = new BudgetTts((text, _) =>
        {
            read.Enqueue(text);
            return text == "Hai."
                ? Task.FromResult(new GeneratedMedia([1], "audio/mpeg"))
                : throw new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: TimeSpan.FromSeconds(60));
        });
        var service = Create(store, tts: tts, options: new() { AudioClipConcurrencyPerStory = 3 });
        Assert.True((await service.ProcessNextAsync()).Success);
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", result.ErrorCode);
        Assert.DoesNotContain("Bốn.", read);
        var clips = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToArray();
        Assert.Single(clips, x => x.Status == MediaStatus.Ready);
        Assert.Equal(3, clips.Count(x => x.Status == MediaStatus.Queued && x.AttemptCount == 0));
        var job = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateTts);
        Assert.True(job.NextAttemptAt >= MediaTestPump.ClockOf(service).GetUtcNow().UtcDateTime.AddSeconds(60));
    }

    [Fact]
    public async Task ParallelAudioKeepsEachClipWithItsOwnTextAndRetriesOnlyTheUnfinishedClips()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = string.Join("\n\n", Enumerable.Range(1, 6).Select(x => $"Đoạn {x}."));
        var tts = new EchoTts("Đoạn 3.");
        var storage = new ContentStorage();

        Assert.True((await Create(store, tts: tts, storage: storage).RunPackageAsync()).Success);

        var segments = store.Items<StorySegment>().ToDictionary(x => x.Id, x => x.TextContent);
        var audio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToArray();
        Assert.Equal(6, audio.Length);
        Assert.All(audio, x => Assert.Equal(segments[x.StorySegmentId!.Value], storage.Files[x.Url!]));
        Assert.Equal(2, audio.Single(x => segments[x.StorySegmentId!.Value] == "Đoạn 3.").AttemptCount);
        Assert.Equal(7, tts.Calls);
    }

    [Theory]
    [InlineData(null, 4, 1)]
    [InlineData(null, 1, 1)]
    [InlineData("Ý của con cũng hay.", 4, 2)]
    public async Task RepeatedLineIsReadOnceAndStoredForEachPlace(string? failOnce, int limit, int expectedReads)
    {
        const string line = "Ý của con cũng hay.";
        var store = Seed();
        SeedCheckpoint(store);
        store.Seed(new ListeningInteraction { Id = 74, StoryVersionId = 10, Type = ListeningInteractionType.Checkpoint,
            Kind = CheckpointKind.Emotion, AnchorOffset = StoryEnd, Prompt = "Gấu thấy thế nào?", NoMatchFeedback = line });
        var tts = new EchoTts(failOnce);
        var storage = new ContentStorage();

        Assert.True((await Create(store, tts: tts, storage: storage,
            options: new MediaGenerationOptions { AudioClipConcurrencyPerStory = limit }).RunPackageAsync()).Success);

        Assert.Equal(expectedReads, tts.Texts.Count(x => x == line));
        var audio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningAudio && x.AudioPartKey == "noMatch").ToArray();
        Assert.Equal([70, 74], audio.Select(x => x.ListeningInteractionId!.Value).Order());
        Assert.Equal(2, audio.Select(x => x.Url).Distinct().Count());
        Assert.All(audio, x => Assert.Equal((MediaStatus.Ready, line), (x.Status, storage.Files[x.Url!])));
    }

    /// <summary>Kho chỉ nhận xong tệp khi đã có đủ số tệp tải cùng lúc; tải lần lượt thì hết giờ chờ và chỉ thấy một tệp.</summary>
    private sealed class MeetingStorage(int expected, Func<string, int, Task>? onUpload = null) : IMediaStorage
    {
        private readonly TaskCompletionSource _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _sync = new();
        private readonly Dictionary<string, int> _tries = [];
        private int _inFlight;
        public int MaxInFlight { get; private set; }
        public int Uploads { get; private set; }
        public Task Full => _full.Task;
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> Files { get; } = [];

        public async Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(content);
            var text = await reader.ReadToEndAsync(cancellationToken);
            int attempt;
            lock (_sync)
            {
                Uploads++;
                MaxInFlight = Math.Max(MaxInFlight, ++_inFlight);
                attempt = _tries[text] = _tries.GetValueOrDefault(text) + 1;
                if (_inFlight >= expected) _full.TrySetResult();
            }
            try
            {
                await Task.WhenAny(_full.Task, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken));
                if (onUpload is not null) await onUpload(text, attempt);
                await Task.Delay(20, cancellationToken);
                Files[storagePath] = text;
                return storagePath;
            }
            finally { lock (_sync) _inFlight--; }
        }
        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) => Task.FromResult(storagePath);
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Như DbContext thật: mỗi lúc chỉ một thao tác, và hai câu không được lẫn vào giao dịch của nhau.</summary>
    private sealed class OneAtATimeDatabase(StoryReviewServiceTests.FakeUnitOfWork store) : StoryPlatform.Application.Abstractions.Persistence.IUnitOfWork
    {
        private int _busy;
        private int _overlaps;
        public int Overlaps => _overlaps;
        private async Task UseAsync(Func<Task> action)
        {
            if (Interlocked.Increment(ref _busy) != 1) Interlocked.Increment(ref _overlaps);
            try { await Task.Delay(1); await action(); }
            finally { Interlocked.Decrement(ref _busy); }
        }
        public StoryPlatform.Application.Abstractions.Persistence.IGenericRepository<T> Repository<T>() where T : class
        {
            if (Volatile.Read(ref _busy) != 0) Interlocked.Increment(ref _overlaps);
            return store.Repository<T>();
        }
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            await UseAsync(() => store.SaveChangesAsync(cancellationToken));
            return 0;
        }
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default)
        {
            if (store.InTransaction) Interlocked.Increment(ref _overlaps);
            return UseAsync(() => store.BeginTransactionAsync(cancellationToken));
        }
        public Task AcquireTransactionLockAsync(int resourceId, CancellationToken cancellationToken = default) =>
            UseAsync(() => store.AcquireTransactionLockAsync(resourceId, cancellationToken));
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default) =>
            UseAsync(() => store.CommitTransactionAsync(cancellationToken));
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) =>
            UseAsync(() => store.RollbackTransactionAsync(cancellationToken));
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(1, 1)]
    public async Task AudioBranchUploadsSeveralClipsAtOnceUpToTheLimit(int limit, int expectedInFlight)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = string.Join("\n\n", Enumerable.Range(1, 8).Select(x => $"Đoạn {x}."));
        var storage = new MeetingStorage(expectedInFlight);
        var service = Create(store, tts: new EchoTts(null), storage: storage, options: new() { AudioClipConcurrencyPerStory = limit });
        Assert.True((await service.ProcessNextAsync()).Success);

        Assert.True((await service.ProcessBranchNextAsync(MediaType.TtsAudio)).Success);

        Assert.Equal(expectedInFlight, storage.MaxInFlight);
        var segments = store.Items<StorySegment>().ToDictionary(x => x.Id, x => x.TextContent);
        var audio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToArray();
        Assert.Equal(8, audio.Length);
        Assert.All(audio, x => Assert.Equal((MediaStatus.Ready, 1, segments[x.StorySegmentId!.Value]),
            (x.Status, x.AttemptCount, storage.Files[x.Url!])));
    }

    [Fact]
    public async Task ParallelUploadsNeverShareTheDatabaseConnection()
    {
        var store = Seed();
        SeedCheckpoint(store);
        store.Seed(new StoryVocabulary { Id = 300, StoryVersionId = 10, Term = "dũng cảm", Definition = "Không sợ" });
        var database = new OneAtATimeDatabase(store);
        // Câu này hết giờ ở lần tải đầu, nên phải kiểm tra lại dữ liệu giữa hai lần tải.
        var storage = new MeetingStorage(4, (text, attempt) => text == "Thỏ vui lắm." && attempt == 1
            ? throw new TransientMediaGenerationException("MEDIA_STORAGE_UPLOAD_TIMEOUT") : Task.CompletedTask);
        var service = Create(database, tts: new EchoTts(null), storage: storage);
        Assert.True((await service.ProcessNextAsync()).Success);

        Assert.True((await service.ProcessBranchNextAsync(MediaType.TtsAudio)).Success);

        Assert.Equal(4, storage.MaxInFlight);
        Assert.Equal(0, database.Overlaps);
        var audio = store.Items<MediaAsset>().Where(x => x.Type is MediaType.TtsAudio or MediaType.VocabularyAudio or MediaType.ListeningAudio).ToArray();
        Assert.Equal(3, audio.Select(x => x.Type).Distinct().Count());
        Assert.All(audio, x => Assert.Equal((MediaStatus.Ready, 1), (x.Status, x.AttemptCount)));
    }

    [Fact]
    public async Task OneFailedUploadIsRetriedWithoutLosingTheOthers()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = string.Join("\n\n", Enumerable.Range(1, 6).Select(x => $"Đoạn {x}."));
        var storage = new MeetingStorage(4, (text, attempt) => text == "Đoạn 2." && attempt == 1
            ? throw new TransientMediaGenerationException("MEDIA_STORAGE_UPLOAD_RATE_LIMITED") : Task.CompletedTask);

        Assert.True((await Create(store, tts: new EchoTts(null), storage: storage).RunPackageAsync()).Success);

        Assert.Equal(4, storage.MaxInFlight);
        var segments = store.Items<StorySegment>().ToDictionary(x => x.Id, x => x.TextContent);
        var audio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToArray();
        Assert.All(audio, x => Assert.Equal((MediaStatus.Ready, segments[x.StorySegmentId!.Value] == "Đoạn 2." ? 2 : 1), (x.Status, x.AttemptCount)));
    }

    [Fact]
    public async Task RejectedUploadWaitsForRunningUploadsAndStartsNoNewOnes()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = string.Join("\n\n", Enumerable.Range(1, 8).Select(x => $"Đoạn {x}."));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejected = 0;
        var storage = new MeetingStorage(4, async (_, _) =>
        {
            if (Interlocked.Exchange(ref rejected, 1) == 0) throw new PermanentMediaGenerationException("MEDIA_STORAGE_UPLOAD_REJECTED");
            await release.Task;
        });
        var service = Create(store, tts: new EchoTts(null), storage: storage);
        Assert.True((await service.ProcessNextAsync()).Success);
        var run = service.ProcessBranchNextAsync(MediaType.TtsAudio);
        try
        {
            await storage.Full.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(200);
            Assert.False(run.IsCompleted);
        }
        finally { release.TrySetResult(); }

        Assert.Equal("MEDIA_STORAGE_UPLOAD_REJECTED", (await run).ErrorCode);
        Assert.Equal(4, storage.Uploads);
        var audio = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToArray();
        Assert.Equal(3, audio.Count(x => x.Status == MediaStatus.Ready));
        Assert.Equal(4, audio.Count(x => x.AttemptCount == 0));
    }

    [Theory]
    [InlineData(1, 60)]
    [InlineData(3, 90)]
    [InlineData(4, 110)]
    [InlineData(8, 110)]
    public void UploadsSharingTheConnectionGetMoreTime(int parallel, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), MediaGenerationService.UploadTimeout(parallel));

    private sealed class RejectFirst(string text) : IAudioQualityGate
    {
        private bool _rejected;
        public AudioQualityGateResult Validate(GeneratedMedia audio, IReadOnlyList<TimingMark> expectedMarks)
        {
            if (_rejected || System.Text.Encoding.UTF8.GetString(audio.Content) != text) return AudioQualityGateResult.Pass();
            _rejected = true;
            return new(false, "AUDIO_TOO_QUIET");
        }
    }

    [Fact]
    public async Task RejectedReadingIsNeverReusedForAnIdenticalLine()
    {
        var store = Seed();
        SeedCheckpoint(store);
        store.Seed(new StoryVocabulary { Id = 300, StoryVersionId = 10, Term = "Vui", Definition = "Thấy thích" });
        var tts = new EchoTts(null);

        Assert.True((await Create(store, tts: tts, storage: new ContentStorage(), audioGate: new RejectFirst("Vui")).RunPackageAsync()).Success);

        // Từ vựng đọc hỏng không chặn gói; đáp án cùng chữ phải được đọc lại chứ không lấy bản hỏng.
        Assert.Equal(2, tts.Texts.Count(x => x == "Vui"));
        Assert.Equal(MediaStatus.Ready, store.Items<MediaAsset>().Single(x => x.ListeningInteractionOptionId == 80 && x.AudioPartKey == "text").Status);
    }

    private sealed class SceneOrderImages : IImageGenerationProvider
    {
        public List<int> Scenes { get; } = [];
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Scenes.Add(specification.SceneIndex);
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    [Fact]
    public async Task OpeningScenePictureIsDrawnFirstEvenAfterItWasPutBackInTheQueue()
    {
        var store = Seed();
        store.Items<StoryVersion>().Single().Content = "A\n\nB\n\nC";
        var images = new SceneOrderImages();
        var service = Create(store, image: images);
        await service.ProcessNextAsync();
        var opening = store.Items<MediaAsset>().Single(x => x.Type == MediaType.Illustration && x.SceneIndex == 0);
        store.Items<MediaAssetGenerationTask>().Single(x => x.MediaAssetId == opening.Id).QueuedAt += TimeSpan.FromHours(1);

        for (var i = 0; i < 3; i++) Assert.True((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);

        Assert.Equal([0, 1, 2], images.Scenes);
    }

    private sealed class BlockingEvaluators(bool safe) : IMediaAlignmentEvaluator, IMediaSafetyEvaluator
    {
        public TaskCompletionSource AlignmentStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SafetyStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<MediaEvaluationResult> IMediaAlignmentEvaluator.EvaluateAsync(SceneSpecification spec, GeneratedMedia media, CancellationToken ct)
        {
            AlignmentStarted.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return new(MediaEvaluationDecision.Pass);
        }
        async Task<MediaEvaluationResult> IMediaSafetyEvaluator.EvaluateAsync(SceneSpecification spec, GeneratedMedia media, CancellationToken ct)
        {
            SafetyStarted.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return new(safe ? MediaEvaluationDecision.Pass : MediaEvaluationDecision.Fail, safe ? null : "unsafe");
        }
    }

    private sealed class MutationImage(Action mutate) : IImageGenerationProvider
    {
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification spec, CancellationToken ct = default)
        {
            mutate();
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImageTaskCannotPublishAResultAfterItsVersionOrPackageRevisionChanges(bool changeRevision)
    {
        var store = Seed();
        var version = store.Items<StoryVersion>().Single();
        var storage = new RecordingMediaStorage();
        var service = Create(store, image: new MutationImage(() =>
        {
            if (changeRevision) version.MediaState.MediaPackageRevision++;
            else version.IsCurrent = false;
        }), storage: storage);
        await service.ProcessNextAsync();
        Assert.False((await service.ProcessBranchNextAsync(MediaType.Illustration)).Success);
        Assert.Empty(storage.UploadedPaths);
        Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.Status == MediaStatus.Ready || x.Url != null);
        Assert.Equal(StoryStatus.MediaProcessing, store.Items<Story>().Single().Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParallelEvaluationWaitsForBothAndNeverUploadsAnUnsafeImage(bool safe)
    {
        var store = Seed();
        SeedPicturePrediction(store);
        var evaluators = new BlockingEvaluators(safe);
        var storage = new RecordingMediaStorage();
        var service = Create(store, evaluator: evaluators, storage: storage,
            options: new MediaGenerationOptions { ParallelImageEvaluation = true });
        await service.ProcessNextAsync();
        DeferSceneIllustrations(store);
        var work = service.ProcessBranchNextAsync(MediaType.Illustration);
        try
        {
            await Task.WhenAll(evaluators.AlignmentStarted.Task, evaluators.SafetyStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(storage.UploadedPaths);
            Assert.DoesNotContain(store.Items<MediaAsset>(), x => x.Status == MediaStatus.Ready);
        }
        finally { evaluators.Release.TrySetResult(); }
        Assert.Equal(safe, (await work).Success);
        Assert.Equal(safe ? 1 : 0, storage.UploadedPaths.Count);
        Assert.Equal(safe ? 1 : 0, store.Items<MediaAsset>().Count(x => x.Status == MediaStatus.Ready));
    }

    [Fact]
    public async Task ReconciliationRecoversOldPreparedImageBranchWithoutDuplicatingReadyAssets()
    {
        var store = Seed();
        var image = new SwitchableImage();
        var service = Create(store, image: image);
        await service.ProcessNextAsync();
        await service.ProcessBranchNextAsync(MediaType.Illustration);
        var ready = store.Items<MediaAsset>().Single(x => x.Status == MediaStatus.Ready);
        foreach (var task in store.Items<MediaAssetGenerationTask>().ToArray())
            store.Repository<MediaAssetGenerationTask>().Delete(task);
        var branch = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration);
        branch.Status = GenerationJobStatus.Pending;
        Assert.True((await service.RunPackageAsync()).Success);
        Assert.Equal(2, image.Calls);
        Assert.Equal(ready.Url, store.Items<MediaAsset>().Single(x => x.Id == ready.Id).Url);
        Assert.Single(store.Items<MediaAssetGenerationTask>());
    }

    [Fact]
    public async Task ReconciliationFailsAnInvalidLegacyHandoffInsteadOfRetryingPreparationForever()
    {
        var store = Seed();
        var image = new SwitchableImage();
        var service = Create(store, image: image);
        await service.ProcessNextAsync();
        foreach (var task in store.Items<MediaAssetGenerationTask>().ToArray())
            store.Repository<MediaAssetGenerationTask>().Delete(task);
        store.Items<StoryVersion>().Single().IsCurrent = false;
        await service.ProcessNextAsync();
        Assert.Equal(GenerationJobStatus.Failed, store.Items<StoryGenerationJob>()
            .Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage).Status);
        Assert.Equal(0, image.Calls);
    }

    [Fact]
    public void PipelineConcurrencyDefaultsMatchRegionalAndListeningCapacity()
    {
        var media = new MediaGenerationOptions();
        var content = new StoryPlatform.Application.Features.ContentGeneration.ContentGenerationOptions();
        // A whole story waits together so its pictures can share sheets.
        Assert.Equal(24, media.Images.Concurrency);
        Assert.Equal(24, media.MaxConcurrentImagesPerStory);
        // They also come back together, each with two checks.
        Assert.InRange(media.RateLimit.BurstSize, 2 * 17, 60);
        Assert.Equal(1, media.IllustrationsPerSceneWithoutInteractions);
        Assert.Equal(5, content.ListeningConcurrencyPerStory);
    }

    private sealed class FingerprintedTts(string fingerprint, string? wordTimingsJson = null) : ITtsProvider
    {
        public string? ConfigurationFingerprint => fingerprint;
        public List<string> Inputs { get; } = [];
        public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
        {
            Inputs.Add(exactSceneText);
            var metadata = wordTimingsJson is null ? null : new Dictionary<string, string> { ["wordTimingsJson"] = wordTimingsJson };
            return Task.FromResult(new GeneratedMedia(System.Text.Encoding.UTF8.GetBytes(exactSceneText), "audio/mpeg", metadata));
        }
    }

    [Fact]
    public async Task CrossStorySpeechReuse_ReusesMatchingFingerprintAndRespectsFingerprintAndTimings()
    {
        var store = Seed();
        var term = "dũng cảm";
        var promptText = "Con đoán xem chuyện gì xảy ra?";
        var termHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(term))).ToLowerInvariant();
        var promptHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(promptText))).ToLowerInvariant();

        store.Seed(new StoryVocabulary { Id = 400, StoryVersionId = 10, Term = term, Definition = "không sợ" });
        store.Seed(new ListeningInteraction { Id = 401, StoryVersionId = 10, Type = ListeningInteractionType.Checkpoint,
            Kind = CheckpointKind.Emotion, AnchorOffset = StoryEnd, Prompt = promptText });

        // Cached word asset with matching fingerprint
        store.Seed(new MediaAsset
        {
            Id = 9001, StoryVersionId = 999, StoryVocabularyId = 999, Type = MediaType.VocabularyAudio,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true,
            Url = "shared/vocab-dung-cam.mp3", MimeType = "audio/mpeg", Provider = "GeminiTTS", Model = "m",
            ValidationResultJson = System.Text.Json.JsonSerializer.Serialize(new { ttsConfigurationFingerprint = "fp-v1", speechTextHash = termHash })
        });
        // Cached prompt asset with matching fingerprint but NO word timings (must NOT be reused for timed prompt)
        store.Seed(new MediaAsset
        {
            Id = 9002, StoryVersionId = 999, ListeningInteractionId = 999, AudioPartKey = "prompt", Type = MediaType.ListeningAudio,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true,
            Url = "shared/prompt-no-timings.mp3", MimeType = "audio/mpeg", Provider = "GeminiTTS", Model = "m",
            ValidationResultJson = System.Text.Json.JsonSerializer.Serialize(new { ttsConfigurationFingerprint = "fp-v1", speechTextHash = promptHash })
        });

        var tts = new FingerprintedTts("fp-v1");
        var storage = new ContentStorage();
        Assert.True((await Create(store, tts: tts, storage: storage).RunPackageAsync()).Success);

        // Vocabulary reused (0 TTS calls, same URL); prompt regenerated because it lacked WordTimings
        Assert.DoesNotContain(term, tts.Inputs);
        Assert.Contains(promptText, tts.Inputs);
        var vocabAsset = store.Items<MediaAsset>().Single(x => x.StoryVocabularyId == 400 && x.Type == MediaType.VocabularyAudio);
        Assert.Equal("shared/vocab-dung-cam.mp3", vocabAsset.Url);
        Assert.DoesNotContain("shared/vocab-dung-cam.mp3", storage.Files.Keys);
        var promptAsset = store.Items<MediaAsset>().Single(x => x.ListeningInteractionId == 401 && x.AudioPartKey == "prompt");
        Assert.NotEqual("shared/prompt-no-timings.mp3", promptAsset.Url);

        // Different fingerprint must NOT reuse cached asset
        var otherStore = Seed();
        otherStore.Seed(new StoryVocabulary { Id = 410, StoryVersionId = 10, Term = term, Definition = "không sợ" });
        otherStore.Seed(new MediaAsset
        {
            Id = 9010, StoryVersionId = 999, StoryVocabularyId = 999, Type = MediaType.VocabularyAudio,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true,
            Url = "shared/vocab-old-fp.mp3", MimeType = "audio/mpeg", Provider = "GeminiTTS", Model = "m",
            ValidationResultJson = System.Text.Json.JsonSerializer.Serialize(new { ttsConfigurationFingerprint = "fp-v1", speechTextHash = termHash })
        });
        var otherTts = new FingerprintedTts("fp-v2");
        Assert.True((await Create(otherStore, tts: otherTts, storage: new ContentStorage()).RunPackageAsync()).Success);
        Assert.Contains(term, otherTts.Inputs);
        var otherVocabAsset = otherStore.Items<MediaAsset>().Single(x => x.StoryVocabularyId == 410 && x.Type == MediaType.VocabularyAudio);
        Assert.NotEqual("shared/vocab-old-fp.mp3", otherVocabAsset.Url);
    }
}
