using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class RegionalImageProviderTests
{
    private sealed class Region : IImageGenerationProvider
    {
        public Queue<Exception?> Outcomes { get; } = [];
        public int Calls { get; private set; }
        public Region(params Exception?[] outcomes) { foreach (var outcome in outcomes) Outcomes.Enqueue(outcome); }
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Outcomes.TryDequeue(out var error) && error is not null
                ? Task.FromException<GeneratedMedia>(error)
                : Task.FromResult(new GeneratedMedia([1], "image/png"));
        }
    }

    private static TransientMediaGenerationException Refused(string code, int seconds) => new(code, retryAfter: TimeSpan.FromSeconds(seconds));
    private static RegionalImageProvider Create(Region global, Region us, Region eu) => new([("global", global), ("us", us), ("eu", eu)]);

    [Fact]
    public async Task UsesTheMainRegionWhileItHasCapacity()
    {
        Region global = new(), us = new(), eu = new();
        await Create(global, us, eu).GenerateAsync(null!);
        Assert.Equal((1, 0, 0), (global.Calls, us.Calls, eu.Calls));
    }

    [Fact]
    public async Task RoundRobinSpreadsRequestsAcrossRegions()
    {
        Region global = new(), us = new(), eu = new();
        var provider = Create(global, us, eu);
        await provider.GenerateAsync(null!);
        await provider.GenerateAsync(null!);
        await provider.GenerateAsync(null!);
        Assert.Equal((1, 1, 1), (global.Calls, us.Calls, eu.Calls));
    }

    [Fact]
    public async Task RoundRobinDisabledAlwaysStartsWithMainRegion()
    {
        Region global = new(), us = new(), eu = new();
        var provider = new RegionalImageProvider([("global", global), ("us", us), ("eu", eu)], roundRobin: false);
        await provider.GenerateAsync(null!);
        await provider.GenerateAsync(null!);
        await provider.GenerateAsync(null!);
        Assert.Equal((3, 0, 0), (global.Calls, us.Calls, eu.Calls));
    }

    [Theory]
    [InlineData("GEMINI_IMAGE_HTTP_429")]
    [InlineData("MEDIA_PROVIDER_COOLDOWN")]
    [InlineData("MEDIA_CIRCUIT_OPEN")]
    public async Task MovesOnWhenARegionRefusesBeforeDrawingAndStopsAtTheFirstPicture(string code)
    {
        Region global = new(Refused(code, 15)), us = new(), eu = new();
        await Create(global, us, eu).GenerateAsync(null!);
        Assert.Equal((1, 1, 0), (global.Calls, us.Calls, eu.Calls));
    }

    [Fact]
    public async Task WhenEveryRegionRefusesItWaitsForTheOneThatReopensFirst()
    {
        var provider = Create(new(Refused("MEDIA_PROVIDER_COOLDOWN", 40)), new(Refused("GEMINI_IMAGE_HTTP_429", 15)),
            new(Refused("MEDIA_PROVIDER_COOLDOWN", 8)));
        var error = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => provider.GenerateAsync(null!));
        Assert.Equal("GEMINI_IMAGE_HTTP_429", error.ErrorCode);
        Assert.InRange(error.RetryAfter!.Value.TotalSeconds, 7.9, 8);
    }

    [Fact]
    public async Task OtherFailuresAreNotRepeatedInAnotherRegion()
    {
        foreach (var error in new Exception[] { new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_503"),
            new PermanentMediaGenerationException("GEMINI_IMAGE_NO_INLINE_DATA"), new TimeoutException() })
        {
            Region global = new(error), us = new();
            Assert.Same(error, await Assert.ThrowsAnyAsync<Exception>(() => Create(global, us, new()).GenerateAsync(null!)));
            Assert.Equal(0, us.Calls);
        }
    }

    private sealed class RecoveryClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Now += dueTime;
            callback(state);
            return Moq.Mock.Of<ITimer>();
        }
    }

    private static RegionalImageProvider CreatePaced(RecoveryClock clock, Region global, Region us, Region eu)
    {
        var quota = new MediaBranchOptions
        {
            RateLimit = new() { BurstSize = 10, RequestsPerMinute = 6000 },
            QuotaRetryBaseDelaySeconds = 15, QuotaRetryMaxDelaySeconds = 30, Concurrency = 3
        };
        var pacer = new ImageRequestPacer(quota, 3, clock);
        GatedImageProvider Gate(Region region, string name) => new(region,
            new MediaBranchProviderGate(quota, modality: name, imagePacer: pacer, clock: clock));
        return new([("global", Gate(global, "global")), ("us", Gate(us, "us")), ("eu", Gate(eu, "eu"))], pacer: pacer);
    }

    [Fact]
    public async Task TwoThrottledRegionsStillLetTheThirdRegionDraw()
    {
        Region global = new(Refused("GEMINI_IMAGE_HTTP_429", 90)), us = new(Refused("GEMINI_IMAGE_HTTP_429", 20)), eu = new();
        await CreatePaced(new(), global, us, eu).GenerateAsync(null!);
        Assert.Equal((1, 1, 1), (global.Calls, us.Calls, eu.Calls));
    }

    [Fact]
    public async Task ThreeThrottledRegionsPauseWorkersUntilTheFirstRegionReopens()
    {
        var clock = new RecoveryClock();
        Region global = new(Refused("GEMINI_IMAGE_HTTP_429", 90)), us = new(Refused("GEMINI_IMAGE_HTTP_429", 20)),
            eu = new(Refused("GEMINI_IMAGE_HTTP_429", 40));
        var provider = CreatePaced(clock, global, us, eu);
        var first = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => provider.GenerateAsync(null!));
        Assert.Equal("GEMINI_IMAGE_HTTP_429", first.ErrorCode);
        // Retry-After của Google (us: 20 giây) dài hơn lần nghỉ chung đầu tiên (15 giây) nên được giữ.
        Assert.InRange(first.RetryAfter!.Value.TotalSeconds, 19, 20);
        var next = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => provider.GenerateAsync(null!));
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", next.ErrorCode);
        Assert.Equal((1, 1, 1), (global.Calls, us.Calls, eu.Calls));
        clock.Now += first.RetryAfter.Value;
        await provider.GenerateAsync(null!);
        Assert.Equal((1, 2, 1), (global.Calls, us.Calls, eu.Calls));
    }

    [Fact]
    public async Task EachRegionKeepsItsOwnCooldown()
    {
        var quota = new MediaBranchOptions { RateLimit = new() { BurstSize = 100 } };
        Region global = new(Refused("GEMINI_IMAGE_HTTP_429", 30)), us = new();
        var provider = new RegionalImageProvider([
            ("global", new GatedImageProvider(global, new MediaBranchProviderGate(quota))),
            ("us", new GatedImageProvider(us, new MediaBranchProviderGate(quota)))]);
        await provider.GenerateAsync(null!);
        await provider.GenerateAsync(null!);
        // Lần hai global đang nghỉ nên không bị gọi nữa; us vẫn nhận.
        Assert.Equal((1, 2), (global.Calls, us.Calls));
    }

    [Fact]
    public void LocationsSkipBlanksAndDuplicates() =>
        Assert.Equal(["global", "us", "eu"], RegionalImageProvider.Locations("global", [" us ", "", "GLOBAL", "eu", "us"]));

    [Theory]
    [InlineData("global", "https://aiplatform.googleapis.com/v1/projects/p/locations/global/")]
    [InlineData("us", "https://aiplatform.us.rep.googleapis.com/v1/projects/p/locations/us/")]
    [InlineData("eu", "https://aiplatform.eu.rep.googleapis.com/v1/projects/p/locations/eu/")]
    [InlineData("us-central1", "https://us-central1-aiplatform.googleapis.com/v1/projects/p/locations/us-central1/")]
    public void EachLocationUsesItsOwnHost(string location, string prefix) =>
        Assert.StartsWith(prefix, VertexUrlResolver.Resolve(
            new VertexOptions { UseVertex = true, ProjectId = "p", Location = location }, new GeminiOptions(), "m"));
}
