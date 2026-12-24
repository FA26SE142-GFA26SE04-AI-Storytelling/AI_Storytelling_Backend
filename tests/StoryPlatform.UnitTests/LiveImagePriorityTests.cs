using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Infrastructure;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class SplitMediaPersistenceTests
{
    private static readonly string[] BenchScenes =
    [
        "Thỏ trắng mang giỏ mây đi dạo dưới nắng ban mai trong khu rừng xanh.",
        "Thỏ trắng nhặt một quả thông nhỏ bên gốc cây cổ thụ.",
        "Thỏ trắng cầm quả thông bước qua cây cầu gỗ nhỏ.",
        "Thỏ trắng gặp bạn sóc nâu bên dòng suối.",
        "Thỏ trắng tặng sóc nâu quả thông vừa nhặt.",
        "Thỏ trắng và sóc nâu ngồi cạnh nhau dưới tán cây xanh.",
        "Thỏ trắng vẫy tay chào sóc nâu dưới nắng chiều."
    ];

    private sealed record ImageSeries(string Mode, long TotalMs, int Drawn, int Busy, int Served, double DrawMs, double CheckMs, bool Finished)
    {
        public override string ToString() =>
            $"PRIORITY_BENCH mode={Mode} totalMs={TotalMs} drawn={Drawn} busy={Busy} servedPriority={Served} avgDrawMs={DrawMs:F0} avgCheckMs={CheckMs:F0} finished={Finished}";
    }

    /// <summary>
    /// So Standard với Priority PayGo như trong ứng dụng thật: mỗi luồng vẽ rồi kiểm duyệt an toàn xong mới lấy tranh tiếp theo.
    /// TỐN PHÍ, chỉ chạy khi đặt TALE_LIVE_IMAGE_PRIORITY=1 và TALE_BACKEND_ROOT. TALE_IMAGE_ROUNDS (mặc định 3) x 2 chế độ x 7 tranh.
    /// Thứ tự hai chế độ đảo lại sau mỗi vòng để không chế độ nào luôn chạy sau.
    /// </summary>
    [OptInFact("TALE_LIVE_IMAGE_PRIORITY")]
    public async Task LiveImagePriority()
    {
        var root = Environment.GetEnvironmentVariable("TALE_BACKEND_ROOT")!;
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("TALE_IMAGE_ROUNDS"), out var value) ? Math.Clamp(value, 1, 5) : 3;
        for (var round = 0; round < rounds; round++)
            foreach (var priority in round % 2 == 0 ? new[] { false, true } : [true, false])
            {
                var settings = new ConfigurationBuilder().SetBasePath(Path.Combine(root, "src/Core/StoryPlatform.Api"))
                    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true).AddEnvironmentVariables().Build();
                settings["AI:ImageGeneration:UsePriorityPayGo"] = priority.ToString();
                settings["AI:ImageGeneration:PriorityMode"] = priority ? "Always" : "Off";
                var services = new ServiceCollection();
                // Hiện từng lần 429: khi khu vực khác vẽ thay được thì số busy bên dưới không đếm.
                services.AddLogging(logging => logging.AddFilter((category, level) => category == "MediaProviderTiming" ||
                    category?.StartsWith("StoryPlatform.Infrastructure.AI", StringComparison.Ordinal) == true && level >= LogLevel.Information).AddConsole());
                services.AddSingleton<IConfiguration>(settings);
                services.AddInfrastructure(settings);
                await using var provider = services.BuildServiceProvider();
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} {await DrawSeriesAsync(priority ? "priority" : "standard",
                    provider.GetRequiredService<IImageGenerationProvider>(), provider.GetRequiredService<IMediaSafetyEvaluator>(), 2, deadline.Token)}");
                await Task.Delay(TimeSpan.FromSeconds(30));
            }
    }

    private static async Task<ImageSeries> DrawSeriesAsync(string mode, IImageGenerationProvider images, IMediaSafetyEvaluator safety, int workers, CancellationToken ct)
    {
        var context = new ProviderMediaContext(2, new ProviderStoryFacts("Món quà của Thỏ Trắng", null, null, string.Join(" ", BenchScenes)),
            ProviderVisualDesign.CreateDefault());
        var draws = new ConcurrentBag<double>();
        var checks = new ConcurrentBag<double>();
        int busy = 0, served = 0;
        var total = Stopwatch.StartNew();
        var finished = true;
        // Hết giờ vẫn trả số liệu đã có: lượt đo đã tốn phí.
        try { await Parallel.ForEachAsync(Enumerable.Range(0, BenchScenes.Length), new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct }, async (i, token) =>
        {
            var spec = new SceneSpecification(1, i + 1, i, BenchScenes[i], BenchScenes[i], context, ["Thỏ trắng"], []);
            while (true)
            {
                var timer = Stopwatch.StartNew();
                try
                {
                    var image = await images.GenerateAsync(spec, token);
                    draws.Add(timer.Elapsed.TotalMilliseconds);
                    if (image.GetMetadata("trafficType") == "ON_DEMAND_PRIORITY") Interlocked.Increment(ref served);
                    timer.Restart();
                    // Một lần kiểm duyệt quá hạn không phải là hết giờ của cả lượt đo; vẫn tính thời gian và vẽ tiếp.
                    try { await safety.EvaluateAsync(spec, image, token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    checks.Add(timer.Elapsed.TotalMilliseconds);
                    return;
                }
                catch (TransientMediaGenerationException ex) when (ex.ErrorCode is "GEMINI_IMAGE_HTTP_429" or "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_CIRCUIT_OPEN")
                {
                    if (ex.ErrorCode == "GEMINI_IMAGE_HTTP_429") Interlocked.Increment(ref busy);
                    await Task.Delay((ex.RetryAfter ?? TimeSpan.FromSeconds(30)) + TimeSpan.FromMilliseconds(250), token);
                }
            }
        }); }
        catch (OperationCanceledException) { finished = false; }
        return new(mode, total.ElapsedMilliseconds, draws.Count, busy, served, draws.DefaultIfEmpty().Average(), checks.DefaultIfEmpty().Average(), finished);
    }

    private sealed class BenchFakes : IImageGenerationProvider, IMediaSafetyEvaluator
    {
        private int _calls;
        private int _checks;
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _calls) == 1
                ? throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.Zero)
                : Task.FromResult(new GeneratedMedia([1], "image/png", new Dictionary<string, string> { ["trafficType"] = "ON_DEMAND_PRIORITY" }));
        public Task<MediaEvaluationResult> EvaluateAsync(SceneSpecification specification, GeneratedMedia illustration, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _checks) == 1
                ? throw new TaskCanceledException("HttpClient.Timeout")
                : Task.FromResult(new MediaEvaluationResult(MediaEvaluationDecision.Pass));
    }

    /// <summary>
    /// Kiểm chứng nhanh schema thật trên Vertex AI với 2 ảnh (1 tranh chính 1K + 1 chân dung thẻ tương tác).
    /// TỐN RẤT ÍT PHÍ, chỉ chạy khi đặt TALE_LIVE_IMAGE_SMOKE=1 và TALE_BACKEND_ROOT.
    /// </summary>
    [OptInFact("TALE_LIVE_IMAGE_SMOKE")]
    public async Task LiveImageSchemaSmoke()
    {
        var root = Environment.GetEnvironmentVariable("TALE_BACKEND_ROOT")!;
        var settings = new ConfigurationBuilder().SetBasePath(Path.Combine(root, "src/Core/StoryPlatform.Api"))
            .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true).AddEnvironmentVariables().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(settings);
        services.AddInfrastructure(settings);
        await using var provider = services.BuildServiceProvider();
        var images = provider.GetRequiredService<IImageGenerationProvider>();
        var context = new ProviderMediaContext(2, new ProviderStoryFacts("Món quà của Thỏ Trắng", null, null, BenchScenes[0]),
            ProviderVisualDesign.CreateDefault());
        var sceneSpec = new SceneSpecification(1, 1, 0, BenchScenes[0], BenchScenes[0], context, ["Thỏ trắng"], []);
        var portraitSpec = sceneSpec.ForCharacterPortrait("Chú thỏ trắng nhỏ dễ thương cầm giỏ mây");

        foreach (var (label, spec) in new[] { ("illustration", sceneSpec), ("portrait", portraitSpec) })
        {
            var timer = Stopwatch.StartNew();
            var media = await images.GenerateAsync(spec);
            timer.Stop();
            var (w, h) = TryReadImageDimensions(media.Content, media.MimeType);
            Console.WriteLine($"SMOKE_RESULT kind={label} elapsedMs={timer.ElapsedMilliseconds} mime={media.MimeType} bytes={media.Content.Length} size={w}x{h} trafficType={media.GetMetadata("trafficType") ?? "unknown"} model={media.GetMetadata("model") ?? "unknown"}");
            Assert.True(media.Content.Length > 0);
        }
    }

    private static (int Width, int Height) TryReadImageDimensions(byte[] bytes, string mime)
    {
        try
        {
            if (mime == "image/png" && bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50)
            {
                var w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
                var h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
                return (w, h);
            }
            if (mime == "image/jpeg" && bytes.Length >= 4)
            {
                var i = 2;
                while (i + 9 < bytes.Length && bytes[i] == 0xFF)
                {
                    var marker = bytes[i + 1];
                    if (marker is >= 0xC0 and <= 0xC3 or >= 0xC5 and <= 0xC7 or >= 0xC9 and <= 0xCB or >= 0xCD and <= 0xCF)
                        return ((bytes[i + 7] << 8) | bytes[i + 8], (bytes[i + 5] << 8) | bytes[i + 6]);
                    var len = (bytes[i + 2] << 8) | bytes[i + 3];
                    if (len < 2) break;
                    i += 2 + len;
                }
            }
        }
        catch { }
        return (0, 0);
    }

    [Fact]
    public async Task ImagePriorityBench_CountsBusyRepliesAndPictures_AndSurvivesASlowCheck_WithoutCallingAi()
    {
        var fakes = new BenchFakes();
        var series = await DrawSeriesAsync("priority", fakes, fakes, 3, CancellationToken.None);
        Assert.Equal((7, 1, 7, true), (series.Drawn, series.Busy, series.Served, series.Finished));
    }
}
