using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StoryPlatform.Infrastructure.Storage;

/// <summary>
/// Signs CloudFront canned-policy URLs. Registered as a singleton: the RSA key is imported once per process
/// (importing it costs about three times the signature itself), and each resource keeps its last signed URL so
/// callers asking for the same expiry get the cached string without signing again.
/// </summary>
public sealed class CloudFrontUrlSigner
{
    private const int MaxCachedUrls = 10_000;

    private readonly S3StorageOptions _options;
    private readonly Lazy<RSA> _key;
    private readonly object _signLock = new();
    private readonly ConcurrentDictionary<string, (long Expires, string Url)> _cache = new(StringComparer.Ordinal);
    private int _signatureCount;

    public CloudFrontUrlSigner(S3StorageOptions options)
    {
        _options = options;
        _key = new Lazy<RSA>(() =>
        {
            var rsa = RSA.Create();
            rsa.ImportFromPem(NormalizePem(_options.CdnPrivateKey));
            return rsa;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Number of RSA signatures produced (cache misses). Lets tests check the cache.</summary>
    internal int SignatureCount => Volatile.Read(ref _signatureCount);

    public string Sign(string resourceUrl, long expiresEpochSeconds)
    {
        if (_cache.TryGetValue(resourceUrl, out var cached) && cached.Expires == expiresEpochSeconds)
            return cached.Url;

        var signed = SignCannedUrl(resourceUrl, expiresEpochSeconds);
        if (_cache.Count >= MaxCachedUrls) _cache.Clear();
        _cache[resourceUrl] = (expiresEpochSeconds, signed);
        return signed;
    }

    // CloudFront canned policy: RSA-SHA1 over the policy JSON, URL-safe base64 ('+'->'-', '='->'_', '/'->'~').
    // https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/private-content-creating-signed-url-canned-policy.html
    private string SignCannedUrl(string url, long expiresEpochSeconds)
    {
        var epoch = expiresEpochSeconds.ToString(CultureInfo.InvariantCulture);
        var policy = "{\"Statement\":[{\"Resource\":\"" + url +
                     "\",\"Condition\":{\"DateLessThan\":{\"AWS:EpochTime\":" + epoch + "}}}]}";
        byte[] signature;
        lock (_signLock)
        {
            signature = _key.Value.SignData(Encoding.UTF8.GetBytes(policy), HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
        }
        Interlocked.Increment(ref _signatureCount);
        var encoded = Convert.ToBase64String(signature).Replace('+', '-').Replace('=', '_').Replace('/', '~');
        return $"{url}?Expires={epoch}&Signature={encoded}&Key-Pair-Id={Uri.EscapeDataString(_options.CdnKeyPairId.Trim())}";
    }

    // Secrets Manager / env vars sometimes carry the PEM with literal "\n" instead of line breaks.
    private static string NormalizePem(string pem) =>
        pem.Contains('\n') ? pem : pem.Replace("\\n", "\n", StringComparison.Ordinal);
}
