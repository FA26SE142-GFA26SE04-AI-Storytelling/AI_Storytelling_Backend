using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class SplitMediaPersistenceTests
{
    private sealed class LocalFiles(string folder) : IMediaStorage
    {
        public async Task<string> UploadAsync(string path, Stream content, string mime, CancellationToken cancellationToken = default)
        {
            var name = Path.GetFileName(path);
            await using var file = File.Create(Path.Combine(folder, name));
            await content.CopyToAsync(file, cancellationToken);
            return name;
        }
        public Task<string> GetSignedUrlAsync(string path, TimeSpan expiry, CancellationToken cancellationToken = default) => Task.FromResult(path);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class OptInFactAttribute : FactAttribute
    {
        public OptInFactAttribute(string variable)
        {
            if (Environment.GetEnvironmentVariable(variable) != "1") Skip = $"Set {variable}=1 to run this benchmark.";
        }
    }

    [OptInFact("TALE_LIVE_MEDIA")]
    public async Task LiveAudioAndIllustrations()
    {
        var root = Environment.GetEnvironmentVariable("TALE_BACKEND_ROOT")!;
        var settings = new ConfigurationBuilder().SetBasePath(Path.Combine(root, "src/Core/StoryPlatform.Api"))
            .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
            .AddEnvironmentVariables().Build();
        Assert.True(settings.GetValue<bool>("AI:Vertex:UseVertex"));
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddFilter((category, level) =>
            category == "MediaProviderTiming" || category == "StoryPlatform.Infrastructure.AI.GeminiImageGenerationProvider"
            && level == LogLevel.Warning).AddConsole());
        services.AddSingleton<IConfiguration>(settings);
        services.AddInfrastructure(settings);
        await using var provider = services.BuildServiceProvider();
        var images = provider.GetRequiredService<IImageGenerationProvider>();
        var speech = provider.GetRequiredService<ITtsProvider>();
        var folder = Directory.CreateDirectory(Path.Combine(root, ".artifacts", "live-audio-" + Guid.NewGuid().ToString("N"))).FullName;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new CreatorManualMediaPersistenceTests.Db(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        await SeedAsync(db);
        (await db.StoryVersions.SingleAsync()).Content =
            "Một buổi sáng, Thỏ Nâu mang chiếc giỏ nhỏ ra vườn. Trên lá xanh, những giọt sương tròn long lanh như ngọc. Thỏ thấy bạn Sóc đang loay hoay nhặt hạt dẻ bên gốc cây.\n\n" +
            "Thỏ Nâu đặt giỏ xuống và cùng Sóc nhặt từng hạt dẻ.\n\n" +
            "Hai bạn mang giỏ hạt về nhà và vui vẻ chia nhau bữa sáng dưới giàn hoa tím.";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await using var real = new UnitOfWork(db);
        var service = MediaGenerationServiceTests.Create(Proxy(real), image: images, tts: speech, storage: new LocalFiles(folder));
        var timer = Stopwatch.StartNew();
        Assert.True((await service.ProcessNextAsync()).Success);
        var start = timer.ElapsedMilliseconds;
        var audio = await service.ProcessBranchNextAsync(MediaType.TtsAudio);
        var audioMs = timer.ElapsedMilliseconds - start;
        Console.WriteLine($"LIVE_AUDIO ms={audioMs} ok={audio.Success} code={audio.ErrorCode}");
        Assert.True(audio.Success, audio.ErrorCode);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            MediaTestPump.ClockOf(service).OnRead = _ => DateTimeOffset.UtcNow;
            var result = await service.ProcessBranchNextAsync(MediaType.Illustration);
            Console.WriteLine($"LIVE_IMAGE ms={timer.ElapsedMilliseconds} found={result.JobFound} ok={result.Success} code={result.ErrorCode}");
            Assert.False(result.IsPermanentFailure, result.ErrorCode);
            await service.ProcessNextAsync();
            if (await db.StoryGenerationJobs.AsNoTracking().AnyAsync(x => x.Id == 1 && x.Status == GenerationJobStatus.Completed)) break;
            if (!result.JobFound || !result.Success)
            {
                var retry = await db.Set<StoryPlatform.Domain.Entities.MediaAssetGenerationTask>().AsNoTracking()
                    .Where(x => x.Status == GenerationJobStatus.Pending).MinAsync(x => x.NextAttemptAt);
                await Task.Delay(Math.Clamp((int)((retry ?? DateTime.UtcNow) - DateTime.UtcNow).TotalMilliseconds + 500, 500, 125000));
            }
        }
        Assert.True(await db.StoryGenerationJobs.AsNoTracking().AnyAsync(x => x.Id == 1 && x.Status == GenerationJobStatus.Completed));
        Console.WriteLine($"LIVE_PACKAGE ms={timer.ElapsedMilliseconds}");
        Assert.Equal(6, await db.MediaAssets.AsNoTracking().CountAsync(x => x.Status == MediaStatus.Ready));
    }

    private sealed class TimedSpeech(bool failFirst) : ITtsProvider
    {
        private int _calls;
        public int Calls => _calls;
        public async Task<GeneratedMedia> GenerateAsync(string text, CancellationToken cancellationToken = default)
        {
            var first = Interlocked.Increment(ref _calls) == 1;
            await Task.Delay(first ? 600 : 150, cancellationToken);
            if (first && failFirst) throw new TimeoutException();
            return new GeneratedMedia([82,73,70,70,0,0,0,0,87,65,86,69], "audio/wav");
        }
    }

    // Opt in to wall-clock measurements. The pump advances only the retry deadline.
    [OptInFact("TALE_AUDIO_BENCH")]
    public async Task AudioPackageTimings()
    {
        for (var run = 0; run <= 3; run++)
        foreach (var fail in new[] { false, true })
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await using var db = new CreatorManualMediaPersistenceTests.Db(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            await SeedAsync(db);
            (await db.StoryVersions.SingleAsync()).Content = string.Join("\n\n",
                Enumerable.Range(1, 8).Select(i => $"Đom Đóm bay qua bông hoa thứ {i}."));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await using var real = new UnitOfWork(db);
            var speech = new TimedSpeech(fail);
            var service = MediaGenerationServiceTests.Create(Proxy(real), tts: speech);
            var timer = Stopwatch.StartNew();
            var result = await service.RunPackageAsync();
            timer.Stop();
            Assert.True(result.Success, result.ErrorCode);
            Assert.Equal(8, await db.MediaAssets.AsNoTracking().CountAsync(x =>
                x.Type == MediaType.TtsAudio && x.Status == MediaStatus.Ready));
            Console.WriteLine($"MEDIA_BENCH run={run} retry={fail} ms={timer.ElapsedMilliseconds} calls={speech.Calls}");
        }
    }
}
