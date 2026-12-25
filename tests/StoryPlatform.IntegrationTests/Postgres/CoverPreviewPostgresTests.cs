using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiaSharp;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.BackgroundServices;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Storage;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG): cột PreviewUrl và truy vấn của CoverPreviewWorker trên PostgreSQL thật.
// Spec: docs/superpowers/specs/2026-12-25-cover-webp-preview-design.md
public sealed class CoverPreviewPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task Worker_fills_only_the_preview_column()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        MediaAsset asset;
        await using (var db = new ApplicationDbContext(database.Options))
        {
            var story = new Story { Title = "Thỏ", Scope = StoryScope.Creator, AuthorUserId = database.ParentUserId };
            db.Add(story);
            await db.SaveChangesAsync();
            asset = new MediaAsset
            {
                StoryVersion = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = "Thỏ", Content = "Chú thỏ." },
                Type = MediaType.Illustration, Status = MediaStatus.Ready, Url = "1/cover.png", MimeType = "image/png"
            };
            db.Add(asset);
            await db.SaveChangesAsync();
            db.Add(new MediaAsset
            {
                StoryVersionId = asset.StoryVersionId, Type = MediaType.Illustration, Status = MediaStatus.Ready, Url = "1/inside.png"
            });
            db.Add(new MediaAsset
            {
                StoryVersionId = asset.StoryVersionId, Type = MediaType.LessonAudio, AudioPartKey = "message", Status = MediaStatus.Ready, Url = "1/lesson.wav"
            });
            story.CoverImageUrl = $"scene:{asset.Id}#crop=0,0,1,0.5";
            await db.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddScoped(_ => new ApplicationDbContext(database.Options));
        services.AddSingleton<IMediaStorage, NoiseStorage>();
        await using var provider = services.BuildServiceProvider();
        using var worker = new CoverPreviewWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CoverPreviewWorker>.Instance, Options.Create(new CoverPreviewWorkerOptions { PauseSeconds = 0 }), new FakeEncoder());

        await using var check = new ApplicationDbContext(database.Options);
        var before = await check.MediaAssets.AsNoTracking().SingleAsync(x => x.Id == asset.Id);
        Assert.Equal(3, await worker.RunOnceAsync(CancellationToken.None));
        var after = await check.MediaAssets.AsNoTracking().SingleAsync(x => x.Id == asset.Id);

        Assert.Equal("1/cover.png.preview.webp", after.PreviewUrl);
        before.PreviewUrl = after.PreviewUrl;
        Assert.Equivalent(before, after);
        Assert.Equal("1/inside.png.preview.webp", (await check.MediaAssets.AsNoTracking().SingleAsync(x => x.Url == "1/inside.png")).PreviewUrl);
        Assert.Equal("1/lesson.wav.preview.mp3", (await check.MediaAssets.AsNoTracking().SingleAsync(x => x.Url == "1/lesson.wav")).PreviewUrl);
        Assert.Equal(0, await worker.RunOnceAsync(CancellationToken.None));
    }

    private sealed class FakeEncoder : IAudioPreviewEncoder
    {
        public bool IsAvailable => true;
        public Task<byte[]?> TryEncodeAsync(byte[] wav, CancellationToken ct) => Task.FromResult<byte[]?>([1]);
    }

    private sealed class NoiseStorage : IMediaStorage
    {
        public Task<GeneratedMedia> ReadAsync(string storagePath, CancellationToken cancellationToken = default)
        {
            var random = new Random(7);
            using var bitmap = new SKBitmap(new SKImageInfo(160, 90, SKColorType.Rgba8888, SKAlphaType.Opaque));
            for (var y = 0; y < 90; y++)
                for (var x = 0; x < 160; x++)
                    bitmap.SetPixel(x, y, new SKColor((byte)(x + random.Next(40)), (byte)(y + random.Next(40)), (byte)random.Next(90, 130)));
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return Task.FromResult(new GeneratedMedia(png.ToArray(), "image/png"));
        }

        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default) =>
            Task.FromResult(storagePath);

        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
