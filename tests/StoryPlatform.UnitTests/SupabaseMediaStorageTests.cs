using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Infrastructure.Storage;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class SupabaseMediaStorageTests
{
    [Fact]
    public async Task ReadAsync_UsesAuthenticatedObjectRouteAndValidatesBinary()
    {
        byte[] validWebp = [0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 1, 2];
        var storage = CreateStorage(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://project.supabase.co/storage/v1/object/authenticated/story-media/123/image.webp", request.RequestUri!.AbsoluteUri);
            Assert.Equal("test-secret", Assert.Single(request.Headers.GetValues("apikey")));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validWebp) };
            response.Content.Headers.ContentType = new("image/webp"); return Task.FromResult(response);
        });
        var result = await storage.ReadAsync("123/image.webp");
        Assert.Equal(validWebp, result.Content); Assert.Equal("image/webp", result.MimeType);
    }

    [Theory]
    [InlineData("https://foreign.example/image.webp")]
    [InlineData("../private.webp")]
    public async Task ReadAsync_RejectsForeignUrlsAndTraversalBeforeHttp(string path)
    {
        var storage = CreateStorage(_ => throw new InvalidOperationException("Must not make a request"));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.ReadAsync(path));
    }

    [Fact]
    public async Task UploadAsync_ReportsProviderThrottlingAndKeepsRetryAfter()
    {
        var storage = CreateStorage(_ =>
        {
            var response = JsonResponse(HttpStatusCode.TooManyRequests, "internal details");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(41));
            return Task.FromResult(response);
        });
        using var content = new MemoryStream([0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 1, 2]);

        var failure = await Assert.ThrowsAsync<StoryPlatform.Application.Features.MediaGeneration.TransientMediaGenerationException>(
            () => storage.UploadAsync("123/scene-1.webp", content, "image/webp"));

        Assert.Equal("MEDIA_STORAGE_UPLOAD_RATE_LIMITED", failure.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(41), failure.RetryAfter);
        Assert.Null(failure.InnerException);
    }

    [Fact]
    public async Task UploadAsync_SendsPrivateBackendRequestAndReturnsStoragePath()
    {
        HttpRequestMessage? captured = null;
        byte[]? capturedBody = null;
        var storage = CreateStorage(async request =>
        {
            captured = request;
            capturedBody = await request.Content!.ReadAsByteArrayAsync();
            return JsonResponse(HttpStatusCode.OK, "{}");
        });

        byte[] validWebp = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50, 0x01, 0x02];
        using var content = new MemoryStream(validWebp);
        var result = await storage.UploadAsync(
            "123/scene-1.webp",
            content,
            "image/webp");

        Assert.Equal("123/scene-1.webp", result);
        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal("https://project.supabase.co/storage/v1/object/story-media/123/scene-1.webp", captured.RequestUri!.AbsoluteUri);
        Assert.Equal("test-secret", Assert.Single(captured.Headers.GetValues("apikey")));
        Assert.Equal("true", Assert.Single(captured.Headers.GetValues("x-upsert")));
        Assert.Equal("image/webp", captured.Content!.Headers.ContentType!.MediaType);
        Assert.Equal(validWebp, capturedBody);
        Assert.Null(captured.Headers.Authorization);
        Assert.True(content.CanRead);
    }

    [Theory]
    [InlineData("/object/sign/story-media/123/scene-1.webp?token=abc")]
    [InlineData("https://project.supabase.co/storage/v1/object/sign/story-media/123/scene-1.webp?token=abc")]
    public async Task GetSignedUrlAsync_ReturnsAbsolutePrivateUrl(string returnedSignedUrl)
    {
        var storage = CreateStorage(_ => Task.FromResult(JsonResponse(
            HttpStatusCode.OK,
            $"{{\"signedURL\":\"{returnedSignedUrl}\"}}")));

        var result = await storage.GetSignedUrlAsync("123/scene-1.webp", TimeSpan.FromMinutes(5));

        Assert.Equal(
            "https://project.supabase.co/storage/v1/object/sign/story-media/123/scene-1.webp?token=abc",
            result);
    }

    [Fact]
    public async Task GetSignedUrlsAsync_SignsEveryPathInOneRequestAndLeavesOutMissingObjects()
    {
        var requests = new List<(Uri? Uri, string Body)>();
        var storage = CreateStorage(async request =>
        {
            requests.Add((request.RequestUri, await request.Content!.ReadAsStringAsync()));
            return JsonResponse(HttpStatusCode.OK, """
                [{"error":null,"path":"123/a.webp","signedURL":"/object/sign/story-media/123/a.webp?token=1"},
                 {"error":"Either the object does not exist or you do not have access to it","path":"123/gone.webp","signedURL":null}]
                """);
        });

        var result = await storage.GetSignedUrlsAsync(["123/a.webp", "123/gone.webp", "../escape.webp"], TimeSpan.FromMinutes(10));

        var (uri, body) = Assert.Single(requests);
        Assert.Equal("https://project.supabase.co/storage/v1/object/sign/story-media", uri!.AbsoluteUri);
        Assert.Contains("\"expiresIn\":600", body);
        Assert.DoesNotContain("escape", body);
        var link = Assert.Single(result!);
        Assert.Equal(("123/a.webp", "https://project.supabase.co/storage/v1/object/sign/story-media/123/a.webp?token=1"), (link.Key, link.Value));
    }

    [Fact]
    public async Task TryGetSignedUrlsAsync_FallsBackToSingleLinksWhenTheBatchFails()
    {
        var storage = CreateStorage(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(path.EndsWith("/story-media", StringComparison.Ordinal) || path.EndsWith("gone.webp", StringComparison.Ordinal)
                ? JsonResponse(HttpStatusCode.BadRequest, "{}")
                : JsonResponse(HttpStatusCode.OK, "{\"signedURL\":\"/object/sign/story-media/123/a.webp?token=1\"}"));
        });

        var result = await storage.TryGetSignedUrlsAsync(["123/a.webp", "123/gone.webp"], TimeSpan.FromMinutes(10), null);

        Assert.EndsWith("/123/a.webp?token=1", result["123/a.webp"]);
        Assert.Null(result["123/gone.webp"]);
    }

    [Fact]
    public async Task DeleteAsync_NotFound_IsIdempotent()
    {
        var storage = CreateStorage(_ => Task.FromResult(JsonResponse(HttpStatusCode.NotFound, "{}")));

        await storage.DeleteAsync("123/audio-1.mp3");
    }

    [Fact]
    public async Task DeleteAsync_SendsOnlyTheExactObjectPath()
    {
        string? body = null;
        Uri? requestUri = null;
        var storage = CreateStorage(async request =>
        {
            requestUri = request.RequestUri;
            body = await request.Content!.ReadAsStringAsync();
            return JsonResponse(HttpStatusCode.OK, "[]");
        });

        await storage.DeleteAsync("123/audio-1.mp3");

        Assert.Equal("https://project.supabase.co/storage/v1/object/story-media", requestUri!.AbsoluteUri);
        Assert.Contains("\"123/audio-1.mp3\"", body);
        Assert.DoesNotContain("123/\"", body);
    }

    [Theory]
    [InlineData("../other/file.png")]
    [InlineData("123/file.png?token=bad")]
    [InlineData("123/file.png#fragment")]
    public async Task Operations_RejectUnsafePaths(string path)
    {
        var storage = CreateStorage(_ => throw new InvalidOperationException("HTTP should not be called"));

        await Assert.ThrowsAsync<ArgumentException>(() => storage.DeleteAsync(path));
    }

    [Fact]
    public async Task UploadAsync_RejectsMimeOutsideBucketAllowList()
    {
        var storage = CreateStorage(_ => throw new InvalidOperationException("HTTP should not be called"));

        await Assert.ThrowsAsync<ArgumentException>(() => storage.UploadAsync(
            "123/file.svg", new MemoryStream([1]), "image/svg+xml"));
    }

    [Fact]
    public async Task UploadAsync_RejectsMismatchedMagicBytesForDeclaredMime()
    {
        var storage = CreateStorage(_ => throw new InvalidOperationException("HTTP should not be called"));

        // Content is invalid / dummy bytes, declared MIME is image/png
        using var dummyContent = new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8]);
        await Assert.ThrowsAsync<ArgumentException>(() => storage.UploadAsync(
            "123/image.png", dummyContent, "image/png"));

        // Content is valid WebP, but declared MIME is audio/wav
        byte[] webpBytes = [0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 0x01, 0x02];
        using var webpContent = new MemoryStream(webpBytes);
        await Assert.ThrowsAsync<ArgumentException>(() => storage.UploadAsync(
            "123/audio.wav", webpContent, "audio/wav"));
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D }, "image/png")]
    // JPEG: SOI + APP0 marker + minimal JFIF-style padding so the validator accepts it.
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 }, "image/jpeg")]
    public async Task UploadAsync_AcceptsValidImageBytesForMatchingMime(byte[] payload, string mime)
    {
        var storage = CreateStorage(_ => Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}")));

        using var content = new MemoryStream(payload);
        var result = await storage.UploadAsync("123/img.bin", content, mime);

        Assert.Equal("123/img.bin", result);
    }

    [Theory]
    [InlineData(new byte[] { 0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, "audio/mpeg")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45 }, "audio/wav")]
    public async Task UploadAsync_AcceptsValidAudioBytesForMatchingMime(byte[] payload, string mime)
    {
        var storage = CreateStorage(_ => Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}")));

        using var content = new MemoryStream(payload);
        var result = await storage.UploadAsync("123/audio.bin", content, mime);

        Assert.Equal("123/audio.bin", result);
    }

    [Fact]
    public async Task UploadAsync_RejectsGarbageBytesDeclaredAsAudio()
    {
        var storage = CreateStorage(_ => throw new InvalidOperationException("HTTP should not be called"));

        using var garbage = new MemoryStream(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.UploadAsync("123/audio.mp3", garbage, "audio/mpeg"));
    }

    [Theory]
    [InlineData("""{"statusCode":"404","error":"Bucket not found","message":"Bucket not found","code":"NoSuchBucket"}""", "MEDIA_STORAGE_UPLOAD_BUCKET_NOT_FOUND")]
    [InlineData("""{"statusCode":"403","error":"Unauthorized","message":"new row violates row-level security policy"}""", "MEDIA_STORAGE_UPLOAD_ACCESS_DENIED")]
    [InlineData("""{"statusCode":"413","error":"Payload too large","code":"EntityTooLarge"}""", "MEDIA_STORAGE_UPLOAD_INVALID")]
    [InlineData("""{"statusCode":"402","error":"Payment Required"}""", "MEDIA_STORAGE_UPLOAD_QUOTA_EXCEEDED")]
    [InlineData("not json", "MEDIA_STORAGE_UPLOAD_REJECTED")]
    public async Task UploadAsync_Http400_UsesTheStatusSupabasePutsInTheBody(string body, string expectedCode)
    {
        var storage = CreateStorage(_ => Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, body)));
        using var content = new MemoryStream([0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 1, 2]);

        var failure = await Assert.ThrowsAsync<StoryPlatform.Application.Features.MediaGeneration.PermanentMediaGenerationException>(
            () => storage.UploadAsync("123/scene-1.webp", content, "image/webp"));

        Assert.Equal(expectedCode, failure.ErrorCode);
    }

    [Fact]
    public async Task UploadAsync_Failure_LogsProviderCodeWithoutMessageOrSecret()
    {
        var logger = new ListLogger();
        var storage = CreateStorage(_ => Task.FromResult(JsonResponse(HttpStatusCode.BadRequest,
            """{"statusCode":"404","error":"Bucket not found","message":"private-path 123/scene-1.webp","code":"NoSuchBucket"}""")), logger);
        using var content = new MemoryStream([0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 1, 2]);

        await Assert.ThrowsAnyAsync<Exception>(() => storage.UploadAsync("123/scene-1.webp", content, "image/webp"));

        var line = Assert.Single(logger.Messages, m => m.Contains("upload failed", StringComparison.Ordinal));
        Assert.Contains("Status=400", line);
        Assert.Contains("ProviderStatus=404", line);
        Assert.Contains("ProviderCode=NoSuchBucket", line);
        Assert.DoesNotContain("Bucket not found", line);
        Assert.DoesNotContain("private-path", line);
        Assert.DoesNotContain("test-secret", line);
    }

    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger<SupabaseMediaStorage>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private static SupabaseMediaStorage CreateStorage(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> responder,
        Microsoft.Extensions.Logging.ILogger<SupabaseMediaStorage>? logger = null)
    {
        var options = new SupabaseStorageOptions
        {
            Url = "https://project.supabase.co",
            SecretKey = "test-secret",
            Bucket = "story-media"
        };
        var authHandler = new SupabaseStorageHttpClientHandler(options)
        {
            InnerHandler = new StubHandler(responder)
        };
        return new SupabaseMediaStorage(
            new HttpClient(authHandler),
            options,
            logger ?? NullLogger<SupabaseMediaStorage>.Instance);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) => new(statusCode)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => responder(request);
    }
}
