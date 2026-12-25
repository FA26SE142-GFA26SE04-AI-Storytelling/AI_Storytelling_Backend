using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.BackgroundServices;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Storage;
using Xunit;

namespace StoryPlatform.UnitTests.BackgroundServices;

// Spec: docs/superpowers/specs/2026-12-25-cover-webp-preview-design.md (mục 5.2),
// docs/superpowers/specs/2026-12-25-reader-webp-pictures-design.md (mục 5.1).
public sealed class CoverPreviewWorkerTests
{
    private static readonly byte[] Png = WebpPreviewEncoderTests.NoisePng();

    [Fact]
    public async Task Creates_previews_for_covers_and_pictures_in_use()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/cover.png");
        await h.AddAsync(2, "1/inside.png", cover: null);
        await h.AddAsync(3, "1/question.png", cover: null, ListeningImage);

        Assert.Equal(3, await h.RunAsync());

        Assert.Equal("1/cover.png.preview.webp", await h.PreviewOfAsync(1));
        Assert.Equal("1/inside.png.preview.webp", await h.PreviewOfAsync(2));
        Assert.Equal("1/question.png.preview.webp", await h.PreviewOfAsync(3));
        Assert.Equal(["1/cover.png", "1/question.png", "1/inside.png"], h.Storage.Reads);
        Assert.Contains(("1/cover.png.preview.webp", "image/webp"), h.Storage.Uploads);
    }

    [Fact]
    public async Task Cover_that_is_no_longer_current_still_gets_a_preview()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/old-cover.png", asset => asset.IsCurrent = false);

        Assert.Equal(1, await h.RunAsync());
    }

    [Fact]
    public async Task Covers_come_before_other_pictures()
    {
        await using var h = await Harness.CreateAsync(batchSize: 1);
        await h.AddAsync(1, "1/cover.png");
        await h.AddAsync(2, "1/inside.png", cover: null);

        await h.RunAsync();

        Assert.Equal(["1/cover.png"], h.Storage.Reads);
    }

    [Fact]
    public async Task Outdated_preview_is_made_again()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/new.png", cover: null, asset => asset.PreviewUrl = "1/old.png.preview.webp");

        Assert.Equal(1, await h.RunAsync());
        Assert.Equal("1/new.png.preview.webp", await h.PreviewOfAsync(1));
    }

    [Fact]
    public async Task Skips_unready_deleted_and_external()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/a.png", asset => asset.Status = MediaStatus.Processing);
        await h.AddAsync(2, "1/b.png", asset => asset.IsDeleted = true);
        await h.AddAsync(3, "https://example.com/c.png");
        await h.AddAsync(4, "/api/v1/media/d.png");
        await h.AddAsync(5, "1/e.png", cover: null, asset => asset.IsCurrent = false);
        await h.AddAsync(6, "1/word.wav", cover: null, asset => (asset.Type, asset.StoryVocabularyId) = (MediaType.VocabularyAudio, 1));

        Assert.Equal(0, await h.RunAsync());
        Assert.Empty(h.Storage.Reads);
    }

    [Fact]
    public async Task Second_run_does_nothing()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/a.png");

        Assert.Equal(1, await h.RunAsync());
        Assert.Equal(0, await h.RunAsync());

        Assert.Single(h.Storage.Reads);
        Assert.Single(h.Storage.Uploads);
    }

    [Fact]
    public async Task Shared_original_uses_one_key()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/shared.png");
        await h.AddAsync(2, "1/shared.png");

        await h.RunAsync();

        Assert.Equal("1/shared.png.preview.webp", await h.PreviewOfAsync(1));
        Assert.Equal("1/shared.png.preview.webp", await h.PreviewOfAsync(2));
        Assert.Single(h.Storage.Uploads);
    }

    [Fact]
    public async Task Bad_image_does_not_block_others_or_retry()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/good.png");
        await h.AddAsync(2, "1/bad.png");
        h.Storage.OnRead = path => path == "1/bad.png" ? [1, 2, 3] : Png;

        Assert.Equal(1, await h.RunAsync());
        Assert.Equal(0, await h.RunAsync());

        Assert.Equal(["1/bad.png", "1/good.png"], h.Storage.Reads);
        Assert.Null(await h.PreviewOfAsync(2));
    }

    [Fact]
    public async Task Storage_error_is_retried()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/a.png");
        h.Storage.OnRead = _ => throw new IOException("offline");
        Assert.Equal(0, await h.RunAsync());

        h.Storage.OnRead = _ => Png;
        Assert.Equal(1, await h.RunAsync());
    }

    [Fact]
    public async Task Missing_files_do_not_starve_other_covers()
    {
        await using var h = await Harness.CreateAsync(batchSize: 2);
        await h.AddAsync(1, "1/good.png");
        await h.AddAsync(2, "1/missing-a.png");
        await h.AddAsync(3, "1/missing-b.png");
        h.Storage.OnRead = path => path.Contains("missing") ? throw new IOException("404") : Png;

        Assert.Equal(0, await h.RunAsync());
        Assert.Equal(1, await h.RunAsync());
    }

    [Fact]
    public async Task Changed_url_is_not_overwritten()
    {
        await using var h = await Harness.CreateAsync();
        await h.AddAsync(1, "1/old.png");
        h.Storage.OnRead = _ =>
        {
            using var db = h.CreateDb();
            db.MediaAssets.ExecuteUpdate(set => set.SetProperty(asset => asset.Url, "1/new.png"));
            return Png;
        };

        Assert.Equal(0, await h.RunAsync());
        Assert.Null(await h.PreviewOfAsync(1));
    }

    [Fact]
    public async Task Batch_is_limited()
    {
        await using var h = await Harness.CreateAsync();
        for (var id = 1; id <= 25; id++) await h.AddAsync(id, $"1/{id}.png");

        Assert.Equal(20, await h.RunAsync());
        Assert.Equal(5, await h.RunAsync());
    }

    [Fact]
    public async Task Disabled_does_nothing()
    {
        await using var h = await Harness.CreateAsync(enabled: false);
        await h.AddAsync(1, "1/a.png");

        await h.Worker.StartAsync(CancellationToken.None);
        await h.Worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(h.Storage.Reads);
    }

    [Fact]
    public async Task Creates_mp3_previews_for_audio_in_use()
    {
        await using var h = await Harness.CreateAsync(audio: new FakeEncoder());
        await h.AddAsync(1, "1/read.wav", cover: null, Audio(MediaType.TtsAudio));
        await h.AddAsync(2, "1/lesson.wav", cover: null, Audio(MediaType.LessonAudio));
        await h.AddAsync(3, "1/ask.wav", cover: null, Audio(MediaType.ListeningAudio));
        await h.AddAsync(4, "1/quiz.wav", cover: null, Audio(MediaType.QuizAudio));

        Assert.Equal(4, await h.RunAsync());

        Assert.Equal("1/read.wav.preview.mp3", await h.PreviewOfAsync(1));
        Assert.Equal("1/quiz.wav.preview.mp3", await h.PreviewOfAsync(4));
        Assert.All(h.Storage.Uploads, upload => Assert.Equal("audio/mpeg", upload.Mime));
        Assert.Equal(0, await h.RunAsync());
    }

    [Fact]
    public async Task Pictures_then_narration_then_the_rest()
    {
        await using var h = await Harness.CreateAsync(audio: new FakeEncoder());
        await h.AddAsync(1, "1/cover.png");
        await h.AddAsync(2, "1/inside.png", cover: null);
        await h.AddAsync(3, "1/read.wav", cover: null, Audio(MediaType.TtsAudio));
        await h.AddAsync(4, "1/lesson.wav", cover: null, Audio(MediaType.LessonAudio));
        await h.AddAsync(5, "1/ask.wav", cover: null, Audio(MediaType.ListeningAudio));
        await h.AddAsync(6, "1/quiz.wav", cover: null, Audio(MediaType.QuizAudio));

        await h.RunAsync();

        Assert.Equal(["1/cover.png", "1/inside.png", "1/lesson.wav", "1/read.wav", "1/ask.wav", "1/quiz.wav"], h.Storage.Reads);
    }

    [Fact]
    public async Task Skips_audio_that_should_stay()
    {
        await using var h = await Harness.CreateAsync(audio: new FakeEncoder());
        await h.AddAsync(1, "1/read.mp3", cover: null, Audio(MediaType.TtsAudio));
        await h.AddAsync(2, "1/word.wav", cover: null, Audio(MediaType.VocabularyAudio));
        await h.AddAsync(3, "1/old.wav", cover: null, asset => { Audio(MediaType.TtsAudio)(asset); asset.IsCurrent = false; });

        Assert.Equal(0, await h.RunAsync());
        Assert.Empty(h.Storage.Reads);
    }

    [Fact]
    public async Task Without_the_tool_pictures_still_work()
    {
        await using var h = await Harness.CreateAsync(audio: new FakeEncoder { IsAvailable = false });
        await h.AddAsync(1, "1/cover.png");
        await h.AddAsync(2, "1/read.wav", cover: null, Audio(MediaType.TtsAudio));

        Assert.Equal(1, await h.RunAsync());
        Assert.Equal(["1/cover.png"], h.Storage.Reads);
    }

    [Fact]
    public async Task Tool_lost_midway_does_not_mark_audio_as_kept()
    {
        var encoder = new FakeEncoder();
        encoder.OnEncode = () => { encoder.IsAvailable = false; return null; };
        await using var h = await Harness.CreateAsync(audio: encoder);
        await h.AddAsync(1, "1/a.wav", cover: null, Audio(MediaType.TtsAudio));
        await h.AddAsync(2, "1/b.wav", cover: null, Audio(MediaType.TtsAudio));

        Assert.Equal(0, await h.RunAsync());
        Assert.Equal(["1/b.wav"], h.Storage.Reads);

        (encoder.IsAvailable, encoder.OnEncode) = (true, () => [1]);
        Assert.Equal(2, await h.RunAsync());
    }

    [Fact]
    public async Task Failed_audio_goes_last_and_is_retried()
    {
        var encoder = new FakeEncoder { OnEncode = () => throw new InvalidDataException() };
        await using var h = await Harness.CreateAsync(batchSize: 1, audio: encoder);
        await h.AddAsync(1, "1/a.wav", cover: null, Audio(MediaType.TtsAudio));
        await h.AddAsync(2, "1/b.wav", cover: null, Audio(MediaType.TtsAudio));

        Assert.Equal(0, await h.RunAsync());
        encoder.OnEncode = () => [1];
        Assert.Equal(1, await h.RunAsync());
        Assert.Equal(1, await h.RunAsync());

        Assert.Equal(["1/b.wav", "1/a.wav", "1/b.wav"], h.Storage.Reads);
    }

    private static Action<MediaAsset> Audio(MediaType type) => asset =>
    {
        asset.Type = type;
        if (type == MediaType.TtsAudio) asset.StorySegmentId = asset.Id;
        if (type == MediaType.VocabularyAudio) asset.StoryVocabularyId = 1;
        if (type == MediaType.ListeningAudio) asset.ListeningInteractionId = 1;
        if (type == MediaType.QuizAudio) asset.QuizItemId = 1;
        if (type is MediaType.ListeningAudio or MediaType.QuizAudio or MediaType.LessonAudio) asset.AudioPartKey = "text";
    };

    private sealed class FakeEncoder : IAudioPreviewEncoder
    {
        public bool IsAvailable { get; set; } = true;
        public Func<byte[]?> OnEncode { get; set; } = () => [1];
        public Task<byte[]?> TryEncodeAsync(byte[] wav, CancellationToken ct) => Task.FromResult(OnEncode());
    }

    private static void ListeningImage(MediaAsset asset) =>
        (asset.Type, asset.ListeningInteractionOptionId) = (MediaType.ListeningImage, 1);

    private sealed class Harness : IAsyncDisposable
    {
        private readonly SqliteConnection _connection = new("Data Source=:memory:;Foreign Keys=False");
        private readonly ServiceProvider _provider;

        public RecordingStorage Storage { get; } = new();
        public CoverPreviewWorker Worker { get; }

        private Harness(bool enabled, int batchSize, IAudioPreviewEncoder? audio)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => CreateDb());
            services.AddSingleton<IMediaStorage>(Storage);
            _provider = services.BuildServiceProvider();
            Worker = new CoverPreviewWorker(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<CoverPreviewWorker>.Instance,
                Options.Create(new CoverPreviewWorkerOptions { Enabled = enabled, BatchSize = batchSize, PauseSeconds = 0 }), audio);
        }

        public static async Task<Harness> CreateAsync(bool enabled = true, int batchSize = 20, IAudioPreviewEncoder? audio = null)
        {
            var h = new Harness(enabled, batchSize, audio);
            await h._connection.OpenAsync();
            await using var db = h.CreateDb();
            await db.Database.EnsureCreatedAsync();
            db.Users.Add(new() { Id = 1, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
            await db.SaveChangesAsync();
            return h;
        }

        public ApplicationDbContext CreateDb() =>
            new CreatorManualMediaPersistenceTests.Db(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);

        public Task<int> RunAsync() => Worker.RunOnceAsync(CancellationToken.None);

        /// <summary>Một truyện có một tranh; mặc định tranh đó là ảnh bìa.</summary>
        public Task AddAsync(int id, string url, Action<MediaAsset>? change = null) => AddAsync(id, url, $"scene:{id}#crop=0,0,1,0.5", change);

        public async Task AddAsync(int id, string url, string? cover, Action<MediaAsset>? change = null)
        {
            await using var db = CreateDb();
            db.Stories.Add(new() { Id = id, AuthorUserId = 1, Scope = StoryScope.Creator, CoverImageUrl = cover, AuthoringRevisionToken = "r" });
            db.StoryVersions.Add(new() { Id = id, StoryId = id, VersionNo = 1, IsCurrent = true, Title = "T", Content = "C" });
            var asset = new MediaAsset { Id = id, StoryVersionId = id, Type = MediaType.Illustration, Status = MediaStatus.Ready, Url = url };
            change?.Invoke(asset);
            db.MediaAssets.Add(asset);
            await db.SaveChangesAsync();
        }

        public async Task<string?> PreviewOfAsync(int id)
        {
            await using var db = CreateDb();
            return (await db.MediaAssets.IgnoreQueryFilters().SingleAsync(asset => asset.Id == id)).PreviewUrl;
        }

        public async ValueTask DisposeAsync()
        {
            Worker.Dispose();
            await _provider.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class RecordingStorage : IMediaStorage
    {
        public List<string> Reads { get; } = [];
        public List<(string Path, string Mime)> Uploads { get; } = [];
        public Func<string, byte[]> OnRead { get; set; } = _ => Png;

        public Task<GeneratedMedia> ReadAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            Reads.Add(storagePath);
            return Task.FromResult(new GeneratedMedia(OnRead(storagePath), "image/png"));
        }

        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default)
        {
            Uploads.Add((storagePath, mimeType));
            return Task.FromResult(storagePath);
        }

        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
