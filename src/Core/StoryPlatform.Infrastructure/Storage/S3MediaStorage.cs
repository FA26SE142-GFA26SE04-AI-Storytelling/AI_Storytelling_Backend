using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Infrastructure.Storage;

/// <summary>
/// Private S3 bucket for media. The API reads and writes with its ECS task role; browsers get CloudFront
/// signed URLs, which (unlike S3 presigned URLs signed with temporary role credentials) stay valid for
/// their whole requested lifetime.
/// </summary>
public sealed class S3MediaStorage : IMediaStorage
{
    private readonly IAmazonS3 _s3;
    private readonly S3StorageOptions _options;
    private readonly ILogger<S3MediaStorage> _logger;
    private readonly Func<DateTime> _utcNow;
    private readonly CloudFrontUrlSigner _signer;

    /// <summary>Signed URLs expire on a 10-minute mark (rounded up), so one file keeps the same URL for a whole window.</summary>
    internal const long SignedUrlExpiryStepSeconds = 600;

    public S3MediaStorage(IAmazonS3 s3, S3StorageOptions options, ILogger<S3MediaStorage> logger)
        : this(s3, options, logger, () => DateTime.UtcNow)
    {
    }

    public S3MediaStorage(IAmazonS3 s3, S3StorageOptions options, ILogger<S3MediaStorage> logger, CloudFrontUrlSigner signer)
        : this(s3, options, logger, () => DateTime.UtcNow, signer)
    {
    }

    internal S3MediaStorage(IAmazonS3 s3, S3StorageOptions options, ILogger<S3MediaStorage> logger, Func<DateTime> utcNow,
        CloudFrontUrlSigner? signer = null)
    {
        _s3 = s3;
        _options = options;
        _logger = logger;
        _utcNow = utcNow;
        _signer = signer ?? new CloudFrontUrlSigner(options);
    }

    public async Task<string> UploadAsync(
        string storagePath,
        Stream content,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanRead) throw new ArgumentException("Media content must be readable.", nameof(content));
        if (!MediaObjectRules.AllowedMimeTypes.Contains(mimeType)) throw new ArgumentException("Unsupported media MIME type.", nameof(mimeType));

        var key = MediaObjectRules.NormalizePath(storagePath);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        MediaObjectRules.ValidateContentMatchesMime(bytes, mimeType);

        using var body = new MemoryStream(bytes, writable: false);
        try
        {
            await _s3.PutObjectAsync(new PutObjectRequest
            {
                BucketName = RequireBucket(),
                Key = key,
                InputStream = body,
                ContentType = mimeType,
                AutoCloseStream = false
            }, cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex.Message == "S3_STORAGE_NOT_CONFIGURED")
        {
            throw MediaUploadFailure.ForConfiguration();
        }
        catch (Amazon.Runtime.AmazonServiceException ex)
        {
            _logger.LogWarning("S3 Storage upload failed Status={Status}", (int)ex.StatusCode);
            throw MediaUploadFailure.ForStatus((int)ex.StatusCode);
        }
        catch (Amazon.Runtime.AmazonClientException ex)
        {
            _logger.LogWarning("S3 Storage upload failed ({ExceptionType})", ex.GetType().Name);
            throw MediaUploadFailure.ForStatus(null);
        }
        catch (HttpRequestException ex)
        {
            throw MediaUploadFailure.ForStatus((int?)ex.StatusCode);
        }

        _logger.LogInformation("Uploaded media object {StoragePath} to S3 bucket {Bucket}", key, _options.BucketName);
        return key;
    }

    public async Task<GeneratedMedia> ReadAsync(string storagePath, CancellationToken cancellationToken = default)
    {
        var key = MediaObjectRules.NormalizePath(storagePath);
        using var response = await _s3.GetObjectAsync(RequireBucket(), key, cancellationToken);
        if (response.ContentLength > MediaObjectRules.MaxReadBytes) throw new InvalidOperationException("MEDIA_TOO_LARGE");

        var mime = response.Headers.ContentType ?? string.Empty;
        var separator = mime.IndexOf(';');
        if (separator >= 0) mime = mime[..separator].Trim();
        if (!MediaObjectRules.AllowedMimeTypes.Contains(mime)) throw new InvalidOperationException("UNSUPPORTED_MEDIA_TYPE");

        var bytes = await MediaObjectRules.ReadLimitedAsync(response.ResponseStream, cancellationToken);
        MediaObjectRules.ValidateContentMatchesMime(bytes, mime);
        return new(bytes, mime);
    }

    public Task<string> GetSignedUrlAsync(
        string storagePath,
        TimeSpan expiry,
        CancellationToken cancellationToken = default)
    {
        MediaObjectRules.ValidateSignedUrlExpiry(expiry);
        var key = MediaObjectRules.NormalizePath(storagePath);

        var domain = _options.CdnDomain?.Trim().TrimEnd('/') ?? string.Empty;
        if (domain.Length == 0 || domain.Contains("://", StringComparison.Ordinal) || domain.Contains('/') ||
            string.IsNullOrWhiteSpace(_options.CdnKeyPairId) || string.IsNullOrWhiteSpace(_options.CdnPrivateKey))
            throw new InvalidOperationException("S3_STORAGE_NOT_CONFIGURED");

        var url = $"https://{domain}/{MediaObjectRules.EncodePath(key)}";
        var expires = RoundUpToStep(new DateTimeOffset(_utcNow().Add(expiry), TimeSpan.Zero).ToUnixTimeSeconds());
        return Task.FromResult(_signer.Sign(url, expires));
    }

    // Never shortens a link: the URL lives between the requested expiry and expiry + 10 minutes.
    private static long RoundUpToStep(long epochSeconds) =>
        (epochSeconds + SignedUrlExpiryStepSeconds - 1) / SignedUrlExpiryStepSeconds * SignedUrlExpiryStepSeconds;

    public async Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default)
    {
        var key = MediaObjectRules.NormalizePath(storagePath);
        try
        {
            await _s3.DeleteObjectAsync(RequireBucket(), key, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        _logger.LogInformation("Deleted media object {StoragePath} from S3 bucket {Bucket}", key, _options.BucketName);
    }

    private string RequireBucket() =>
        string.IsNullOrWhiteSpace(_options.BucketName)
            ? throw new InvalidOperationException("S3_STORAGE_NOT_CONFIGURED")
            : _options.BucketName;
}
