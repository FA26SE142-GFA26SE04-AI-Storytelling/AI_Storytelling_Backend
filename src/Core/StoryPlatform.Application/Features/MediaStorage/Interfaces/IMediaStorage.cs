using Microsoft.Extensions.Logging;
namespace StoryPlatform.Application.Features.MediaStorage.Interfaces;

public interface IMediaStorage
{
    Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> ReadAsync(string storagePath,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("MEDIA_READ_NOT_SUPPORTED");
    Task<string> UploadAsync(
        string storagePath,
        Stream content,
        string mimeType,
        CancellationToken cancellationToken = default);

    Task<string> GetSignedUrlAsync(
        string storagePath,
        TimeSpan expiry,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ký nhiều link trong một lượt gọi. Kết quả chỉ có các đường dẫn ký được; trả null nếu kho không hỗ trợ ký theo lô.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>?> GetSignedUrlsAsync(IReadOnlyCollection<string> storagePaths, TimeSpan expiry,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

    Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default);
}

public static class MediaStorageExtensions
{
    /// <summary>Số link ký cùng lúc khi phải ký từng link.</summary>
    private const int MaxConcurrentSignatures = 8;

    /// <summary>
    /// Ký nhiều link cho màn hình xem: ưu tiên ký một lượt cả lô, kho không hỗ trợ hoặc lô bị lỗi thì ký từng link song song.
    /// Link không ký được có giá trị null, không làm hỏng các link khác.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string?>> TryGetSignedUrlsAsync(this IMediaStorage storage,
        IEnumerable<string> storagePaths, TimeSpan expiry, Microsoft.Extensions.Logging.ILogger? logger,
        CancellationToken cancellationToken = default)
    {
        var paths = storagePaths.Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length > 1)
        {
            try
            {
                if (await storage.GetSignedUrlsAsync(paths, expiry, cancellationToken) is { } batch)
                {
                    foreach (var path in paths.Where(path => !batch.ContainsKey(path)))
                        logger?.LogWarning("Could not sign media path {StoragePath}", path);
                    return paths.ToDictionary(path => path, path => batch.GetValueOrDefault(path), StringComparer.Ordinal);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Could not sign {Count} media paths in one request; signing them one by one", paths.Length);
            }
        }

        using var gate = new SemaphoreSlim(MaxConcurrentSignatures);
        var signed = await Task.WhenAll(paths.Select(async path =>
        {
            await gate.WaitAsync(cancellationToken);
            try { return (Path: path, Url: await storage.TryGetSignedUrlAsync(path, expiry, logger, cancellationToken)); }
            finally { gate.Release(); }
        }));
        return signed.ToDictionary(x => x.Path, x => x.Url, StringComparer.Ordinal);
    }

    /// <summary>
    /// Ký link media cho màn hình xem: một ảnh/ghi âm ký lỗi (kho media lỗi, hết hạn gói...) chỉ làm link đó null,
    /// không làm cả API trả 500. Lỗi được ghi log.
    /// </summary>
    public static async Task<string?> TryGetSignedUrlAsync(this IMediaStorage storage, string? storagePath, TimeSpan expiry,
        Microsoft.Extensions.Logging.ILogger? logger, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(storagePath)) return null;
        try
        {
            return await storage.GetSignedUrlAsync(storagePath, expiry, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Could not sign media path {StoragePath}", storagePath);
            return null;
        }
    }
}
