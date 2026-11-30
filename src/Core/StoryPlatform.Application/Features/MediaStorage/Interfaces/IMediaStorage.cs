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

    Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default);
}

public static class MediaStorageExtensions
{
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
