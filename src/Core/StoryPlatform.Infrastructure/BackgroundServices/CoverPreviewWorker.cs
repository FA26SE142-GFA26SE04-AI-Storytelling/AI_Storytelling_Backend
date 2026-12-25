using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Storage;

namespace StoryPlatform.Infrastructure.BackgroundServices;

public sealed class CoverPreviewWorkerOptions
{
    public const string SectionName = "MediaPreview";
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 120;
    public int BatchSize { get; set; } = 20;
    /// <summary>Nghỉ giữa hai ảnh để việc nén không chiếm CPU của API.</summary>
    public int PauseSeconds { get; set; } = 2;
}

/// <summary>Tạo bản WebP nhẹ cho ảnh bìa và mọi tranh đang dùng trong truyện, và bản MP3 nhẹ cho giọng đọc, từng file một, tranh trước. File gốc không bị sửa.</summary>
public sealed class CoverPreviewWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CoverPreviewWorker> _logger;
    private readonly CoverPreviewWorkerOptions _options;
    private readonly IAudioPreviewEncoder? _audio;

    // Chỉ dùng trong một luồng của worker. Khóa là đường dẫn ảnh gốc, mất khi khởi động lại.
    private readonly HashSet<string> _keepOriginal = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);

    public CoverPreviewWorker(
        IServiceScopeFactory scopeFactory, ILogger<CoverPreviewWorker> logger, IOptions<CoverPreviewWorkerOptions> options,
        IAudioPreviewEncoder? audio = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
        _audio = audio;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("CoverPreviewWorker is disabled via configuration.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(_options.IntervalSeconds, 10, 86_400));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var created = await RunOnceAsync(stoppingToken);
                if (created > 0) _logger.LogInformation("Created {Count} media previews.", created);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Media preview iteration failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>Xử lý một lượt, trả số bản nhẹ vừa tạo.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IMediaStorage>();

        var pending = await FindPendingAsync(db, ct);
        var created = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            if (MediaPreview.IsAudioSource(pending[i].Url) && _audio is not { IsAvailable: true }) continue;
            if (i > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_options.PauseSeconds, 0, 60)), ct);
            var (url, assetIds) = pending[i];
            try
            {
                if (await CreatePreviewAsync(db, storage, url, assetIds, ct)) created++;
                _failures.Remove(url);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                var failures = _failures[url] = _failures.GetValueOrDefault(url) + 1;
                // Thử lại ở các lượt sau, nhưng chỉ ghi log lần đầu để ảnh mất file không làm đầy log.
                if (failures == 1)
                    _logger.LogWarning("Media preview failed for asset {AssetId} ({ExceptionType}); will retry.",
                        assetIds[0], exception.GetType().Name);
            }
        }
        return created;
    }

    private async Task<List<(string Url, List<int> AssetIds)>> FindPendingAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var covers = await db.Stories.AsNoTracking()
            .Where(story => story.CoverImageUrl != null && story.CoverImageUrl.StartsWith(StoryCover.ScenePrefix))
            .Select(story => story.CoverImageUrl)
            .Distinct()
            .ToListAsync(ct);
        var coverIds = covers.Select(cover => StoryCover.TryParse(cover, out var id, out _) ? id : 0)
            .Where(id => id > 0).Distinct().ToList();

        var withAudio = _audio is { IsAvailable: true };
        // List thay vì mảng: trên .NET 10 mảng.Contains trong truy vấn bị hiểu là phiên bản ReadOnlySpan mà EF Core không dịch được.
        var audioTypes = new List<MediaType> { MediaType.TtsAudio, MediaType.LessonAudio, MediaType.ListeningAudio, MediaType.QuizAudio };
        var assets = await db.MediaAssets.AsNoTracking()
            .Where(asset => asset.Status == MediaStatus.Ready && asset.Url != null
                            && (((asset.PreviewUrl == null || asset.PreviewUrl != asset.Url + MediaPreview.Suffix)
                                 && ((asset.Type == MediaType.Illustration && (asset.IsCurrent || coverIds.Contains(asset.Id)))
                                     || (asset.Type == MediaType.ListeningImage && asset.IsCurrent)))
                                || (withAudio && asset.IsCurrent && audioTypes.Contains(asset.Type)
                                    && asset.Url.EndsWith(MediaPreview.AudioSourceExtension)
                                    && (asset.PreviewUrl == null || asset.PreviewUrl != asset.Url + MediaPreview.AudioSuffix))))
            .Select(asset => new { asset.Id, asset.Url, asset.Type })
            .ToListAsync(ct);
        return assets
            .Where(asset => IsStorageKey(asset.Url!) && !_keepOriginal.Contains(asset.Url!))
            .GroupBy(asset => asset.Url!, StringComparer.Ordinal)
            // File từng lỗi xuống cuối để không chiếm chỗ của file khác; còn lại theo loại, trong mỗi loại làm file mới trước.
            .OrderBy(group => _failures.GetValueOrDefault(group.Key))
            .ThenBy(group => group.Min(asset => coverIds.Contains(asset.Id) ? 0 : Priority(asset.Type)))
            .ThenByDescending(group => group.Max(asset => asset.Id))
            .Take(Math.Clamp(_options.BatchSize, 1, 500))
            .Select(group => (group.Key, group.Select(asset => asset.Id).ToList()))
            .ToList();
    }

    private async Task<bool> CreatePreviewAsync(
        ApplicationDbContext db, IMediaStorage storage, string url, List<int> assetIds, CancellationToken ct)
    {
        var original = await storage.ReadAsync(url, ct);
        var isAudio = MediaPreview.IsAudioSource(url);
        var light = isAudio ? await _audio!.TryEncodeAsync(original.Content, ct) : WebpPreviewEncoder.TryEncode(original.Content);
        if (light is null)
        {
            if (isAudio && !_audio!.IsAvailable) return false; // chưa nén được, không phải nên giữ bản gốc
            _keepOriginal.Add(url);
            _logger.LogInformation("Asset {AssetId} keeps its original file.", assetIds[0]);
            return false;
        }

        var key = MediaPreview.KeyFor(url);
        using var content = new MemoryStream(light, writable: false);
        await storage.UploadAsync(key, content, isAudio ? "audio/mpeg" : "image/webp", ct);
        // Chỉ ghi một cột, và chỉ khi ảnh gốc vẫn là ảnh vừa đọc.
        return await db.MediaAssets.Where(asset => assetIds.Contains(asset.Id) && asset.Url == url)
            .ExecuteUpdateAsync(set => set.SetProperty(asset => asset.PreviewUrl, key), ct) > 0;
    }

    private static int Priority(MediaType type) => type switch
    {
        MediaType.Illustration or MediaType.ListeningImage => 1,
        MediaType.TtsAudio or MediaType.LessonAudio => 2,
        MediaType.ListeningAudio => 3,
        _ => 4
    };

    // Link ngoài và URL proxy nội bộ (/api/...) không phải file trong kho.
    private static bool IsStorageKey(string url) =>
        !url.StartsWith('/') && !url.Contains("://", StringComparison.Ordinal);
}
