using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Infrastructure;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class SplitMediaPersistenceTests
{
    // Explicit opt-in. One run creates at most seven successful images. Never upload to user storage.
    [OptInFact("TALE_LIVE_IMAGE_SERIES")]
    public async Task LiveImageConcurrency()
    {
        var root = Environment.GetEnvironmentVariable("TALE_BACKEND_ROOT")!;
        var count = int.Parse(Environment.GetEnvironmentVariable("TALE_IMAGE_WORKERS")!);
        Assert.InRange(count, 1, 3);
        var settings = new ConfigurationBuilder().SetBasePath(Path.Combine(root, "src/Core/StoryPlatform.Api"))
            .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true)
            .AddEnvironmentVariables().Build();
        Assert.True(settings.GetValue<bool>("AI:Vertex:UseVertex"));
        settings["AI:MediaGeneration:Images:Concurrency"] = count.ToString();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddFilter((category, level) =>
            category == "MediaProviderTiming" || category == "StoryPlatform.Infrastructure.AI.GeminiImageGenerationProvider"
            && level == LogLevel.Warning).AddConsole());
        services.AddSingleton<IConfiguration>(settings);
        services.AddInfrastructure(settings);
        await using var provider = services.BuildServiceProvider();
        var images = provider.GetRequiredService<IImageGenerationProvider>();
        var folder = Directory.CreateDirectory(Path.Combine(root, ".artifacts", $"vertex-{count}-{Guid.NewGuid():N}"));
        string[] scenes = [
            "Thỏ trắng mang giỏ mây đi dạo dưới nắng ban mai trong khu rừng xanh.",
            "Thỏ trắng nhặt một quả thông nhỏ bên gốc cây cổ thụ.",
            "Thỏ trắng cầm quả thông bước qua cây cầu gỗ nhỏ.",
            "Thỏ trắng gặp bạn sóc nâu bên dòng suối.",
            "Thỏ trắng tặng sóc nâu quả thông vừa nhặt.",
            "Thỏ trắng và sóc nâu ngồi cạnh nhau dưới tán cây xanh.",
            "Thỏ trắng vẫy tay chào sóc nâu dưới nắng chiều."
        ];
        var context = new ProviderMediaContext(2, new ProviderStoryFacts("Món quà của Thỏ Trắng", null, null,
            string.Join(" ", scenes)), ProviderVisualDesign.CreateDefault());
        var timer = Stopwatch.StartNew();
        var deferred = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        await Parallel.ForEachAsync(Enumerable.Range(0, scenes.Length),
            new ParallelOptions { MaxDegreeOfParallelism = count, CancellationToken = deadline.Token }, async (i, ct) =>
            {
                var spec = new SceneSpecification(1, i + 1, i, scenes[i], scenes[i], context, ["Thỏ trắng"], []);
                while (true)
                {
                    try
                    {
                        var image = await images.GenerateAsync(spec, ct);
                        Assert.True(image.Content.Length > 1024 && image.MimeType.StartsWith("image/", StringComparison.Ordinal));
                        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, $"{i+1}{image.SuggestedExtension}"), image.Content, ct);
                        Console.WriteLine($"IMAGE_DONE workers={count} scene={i+1} elapsed={timer.ElapsedMilliseconds}");
                        return;
                    }
                    catch (TransientMediaGenerationException ex) when (ex.ErrorCode is "GEMINI_IMAGE_HTTP_429" or "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_CIRCUIT_OPEN")
                    {
                        if (Interlocked.Increment(ref deferred) > 40) throw;
                        var delay = ex.RetryAfter ?? TimeSpan.FromSeconds(30);
                        await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1000, delay.TotalMilliseconds) + 250), ct);
                    }
                }
            });
        Assert.Equal(scenes.Length, folder.GetFiles().Length);
        Console.WriteLine($"IMAGE_SERIES workers={count} totalMs={timer.ElapsedMilliseconds} deferred={deferred} folder={folder.Name}");
    }
}
