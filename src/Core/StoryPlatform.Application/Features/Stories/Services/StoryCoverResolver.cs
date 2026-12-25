using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Stories.Services;

public sealed class StoryCoverResolver : IStoryCoverResolver
{
    private const int LinkWindowSeconds = 2 * 60 * 60;
    // Kho làm tròn hạn lên mốc 10 phút. Trừ đi một chút để kết quả rơi đúng vào mốc của khung, không nhảy sang mốc sau.
    private const int RoundingMarginSeconds = 30;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildMediaUrlSigner _signer;
    private readonly TimeProvider _clock;

    public StoryCoverResolver(IUnitOfWork unitOfWork, IChildMediaUrlSigner signer, TimeProvider? clock = null)
    {
        _unitOfWork = unitOfWork;
        _signer = signer;
        _clock = clock ?? TimeProvider.System;
    }

    public Task<Func<string?, string?>> ResolveAsync(IEnumerable<string?> covers, CancellationToken cancellationToken = default) =>
        ResolveAsync(covers, asset => MediaPreview.ValidKey(asset.Url, asset.PreviewUrl) ?? asset.Url!,
            paths => _signer.SignForAsync(paths, StableExpiry(), cancellationToken), cancellationToken);

    public Task<Func<string?, string?>> ResolveOriginalAsync(IEnumerable<string?> covers, CancellationToken cancellationToken = default) =>
        ResolveAsync(covers, asset => asset.Url!, paths => _signer.SignAsync(paths, cancellationToken), cancellationToken);

    /// <summary>Hết hạn ở mốc 2 giờ kế tiếp cộng thêm 2 giờ: link sống 2–4 giờ và như nhau trong cả khung.</summary>
    private TimeSpan StableExpiry()
    {
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var expires = (now / LinkWindowSeconds + 2) * LinkWindowSeconds;
        return TimeSpan.FromSeconds(expires - now - RoundingMarginSeconds);
    }

    private async Task<Func<string?, string?>> ResolveAsync(IEnumerable<string?> covers, Func<MediaAsset, string> pathOf,
        Func<IEnumerable<string?>, Task<Func<string?, string?>>> sign, CancellationToken cancellationToken)
    {
        var refs = covers.Where(StoryCover.IsSceneRef).Select(value => value!).Distinct(StringComparer.Ordinal).ToList();
        if (refs.Count == 0) return value => value;

        var parsed = new Dictionary<string, (int AssetId, string Crop)>(StringComparer.Ordinal);
        foreach (var reference in refs)
            if (StoryCover.TryParse(reference, out var id, out var crop)) parsed[reference] = (id, crop);

        var ids = parsed.Values.Select(item => item.AssetId).Distinct().ToList();
        var assets = ids.Count == 0
            ? []
            : await _unitOfWork.Repository<MediaAsset>().FindAsync(
                asset => ids.Contains(asset.Id) && asset.Type == MediaType.Illustration
                         && asset.Status == MediaStatus.Ready && asset.Url != null,
                cancellationToken: cancellationToken);
        var pathById = assets.ToDictionary(asset => asset.Id, pathOf);

        var url = await sign(pathById.Values);
        var resolved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (reference, item) in parsed)
        {
            var signed = pathById.TryGetValue(item.AssetId, out var path) ? url(path) : null;
            resolved[reference] = signed is null ? null : signed + item.Crop;
        }
        return value => StoryCover.IsSceneRef(value) ? resolved.GetValueOrDefault(value!) : value;
    }
}
