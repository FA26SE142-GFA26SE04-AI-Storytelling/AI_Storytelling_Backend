using System.Linq.Expressions;
using System.Security.Cryptography;
using Amazon.S3;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Storage;
using Xunit;

namespace StoryPlatform.UnitTests;

// Spec: docs/superpowers/specs/2026-12-25-cover-webp-preview-design.md (mục 5.3, 5.4).
public sealed class StoryCoverResolverTests
{
    private const string Cover = "scene:1#crop=0.1,0.2,0.5,0.5";
    private const string Original = "https://cdn.test/1/a.png";
    private const string Preview = "https://cdn.test/1/a.png.preview.webp";
    private static readonly string PrivateKey = CreateKey();

    private DateTime _now = new(2026, 12, 25, 10, 0, 5, DateTimeKind.Utc);
    private readonly List<MediaAsset> _assets = [];

    [Fact]
    public async Task Uses_preview_and_keeps_crop()
    {
        AddAsset("1/a.png.preview.webp");

        var url = (await Resolver().ResolveAsync([Cover]))(Cover);

        Assert.StartsWith(Preview + "?", url);
        Assert.EndsWith("#crop=0.1,0.2,0.5,0.5", url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1/old.png.preview.webp")]
    public async Task Falls_back_to_original(string? previewUrl)
    {
        AddAsset(previewUrl);

        Assert.StartsWith(Original + "?", (await Resolver().ResolveAsync([Cover]))(Cover));
    }

    [Fact]
    public async Task Original_method_ignores_preview()
    {
        AddAsset("1/a.png.preview.webp");

        var url = (await Resolver().ResolveOriginalAsync([Cover]))(Cover);

        Assert.StartsWith(Original + "?", url);
        Assert.EndsWith("#crop=0.1,0.2,0.5,0.5", url);
        Assert.Equal(At(12, 10), ExpiresOf(url));
    }

    [Fact]
    public async Task Other_covers_pass_through()
    {
        AddAsset("1/a.png.preview.webp");

        var resolve = await Resolver().ResolveAsync([Cover, "scene:99", "https://example.com/c.png", null]);

        Assert.Equal("https://example.com/c.png", resolve("https://example.com/c.png"));
        Assert.Null(resolve(null));
        Assert.Null(resolve("scene:99"));
    }

    [Theory]
    [InlineData("1/a.png.preview.webp")]
    [InlineData(null)]
    public async Task Link_is_stable_within_two_hours(string? previewUrl)
    {
        AddAsset(previewUrl);
        var first = await UrlAtAsync(10, 0, 5);

        Assert.Equal(first, await UrlAtAsync(11, 59, 50));
        Assert.NotEqual(first, await UrlAtAsync(12, 0, 5));
    }

    [Theory]
    [InlineData(10, 0, 0, 14)]
    [InlineData(10, 0, 5, 14)]
    [InlineData(11, 59, 50, 14)]
    [InlineData(12, 0, 0, 16)]
    [InlineData(12, 0, 5, 16)]
    public async Task Link_lives_two_to_four_hours(int hour, int minute, int second, int expiresHour)
    {
        AddAsset("1/a.png.preview.webp");

        Assert.Equal(At(expiresHour, 0), ExpiresOf(await UrlAtAsync(hour, minute, second)));
    }

    private void AddAsset(string? previewUrl) => _assets.Add(new MediaAsset
    {
        Id = 1, StoryVersionId = 1, Type = MediaType.Illustration, Status = MediaStatus.Ready, Url = "1/a.png", PreviewUrl = previewUrl
    });

    private async Task<string?> UrlAtAsync(int hour, int minute, int second)
    {
        _now = new DateTime(2026, 12, 25, hour, minute, second, DateTimeKind.Utc);
        return (await Resolver().ResolveAsync([Cover]))(Cover);
    }

    private StoryCoverResolver Resolver()
    {
        var options = new S3StorageOptions { BucketName = "b", CdnDomain = "cdn.test", CdnKeyPairId = "K1", CdnPrivateKey = PrivateKey };
        var storage = new S3MediaStorage(Mock.Of<IAmazonS3>(), options, NullLogger<S3MediaStorage>.Instance, () => _now);
        var repository = new Mock<IGenericRepository<MediaAsset>>();
        repository.Setup(x => x.FindAsync(It.IsAny<Expression<Func<MediaAsset, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<MediaAsset, bool>> filter, string? _, CancellationToken _) => _assets.Where(filter.Compile()).ToList());
        var uow = Mock.Of<IUnitOfWork>(x => x.Repository<MediaAsset>() == repository.Object);
        return new StoryCoverResolver(uow, new ChildMediaUrlSigner(storage, NullLogger<ChildMediaUrlSigner>.Instance), new Clock(() => _now));
    }

    private static long At(int hour, int minute) =>
        new DateTimeOffset(2026, 12, 25, hour, minute, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static long ExpiresOf(string? url) => long.Parse(url!.Split("Expires=")[1].Split('&')[0]);

    private static string CreateKey()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportRSAPrivateKeyPem();
    }

    private sealed class Clock(Func<DateTime> now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now(), TimeSpan.Zero);
    }
}
