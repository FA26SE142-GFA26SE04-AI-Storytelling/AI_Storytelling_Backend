using System.Text;
using Moq;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class ImageRequestPacerTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
        public List<TimeSpan> Delays { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            _now += dueTime;
            callback(state);
            return Mock.Of<ITimer>();
        }
    }

    private static MediaBranchOptions Images() => new() { Concurrency = 20, RateLimit = new() { RequestsPerMinute = 12, BurstSize = 1 } };

    [Fact]
    public async Task BackoffSurvivesLateSuccessAndRecoversGradually()
    {
        var clock = new Clock();
        var options = Images();
        options.Concurrency = 2;
        var pacer = new ImageRequestPacer(options, 3, clock);
        using var previous = await pacer.WaitAsync(default);
        using var second = await pacer.WaitAsync(default);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), Assert.Single(clock.Delays));
        Assert.Equal(TimeSpan.FromSeconds(5), pacer.OnQuota("global"));
        Assert.Equal(TimeSpan.FromSeconds(10), pacer.OnQuota("global"));
        pacer.OnSuccess(previous.Generation);
        for (var n = 0; n < 4; n++)
        {
            using var slot = await pacer.WaitAsync(default);
            pacer.OnSuccess(slot.Generation);
        }
        Assert.Equal(new[] { 10d, 10d, 5d, 2.5 }, clock.Delays.Skip(1).Select(x => Math.Round(x.TotalSeconds, 3)));
    }

    [Fact]
    public async Task ProbeThatIsStillDrawingLetsTheNextOneStart()
    {
        var pacer = new ImageRequestPacer(Images(), 3, new Clock(), TimeSpan.FromMilliseconds(100));
        pacer.OnQuota("us");
        // Google refuses within a second, so a request still running after that is being drawn.
        using var drawing = await pacer.WaitAsync(default);
        Assert.True(drawing.Recovering);
        using var next = await pacer.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(next);
    }

    [Fact]
    public async Task ThreeRegionsShareStartTimesEvenWhenOnlyOneIsThrottled()
    {
        var clock = new Clock();
        var options = Images();
        options.Concurrency = 2;
        var pacer = new ImageRequestPacer(options, 3, clock);
        var a = new MediaBranchProviderGate(options, clock: clock, imagePacer: pacer);
        var b = new MediaBranchProviderGate(options, clock: clock, imagePacer: pacer);
        var c = new MediaBranchProviderGate(options, clock: clock, imagePacer: pacer);
        var starts = new List<double>();
        foreach (var gate in new[] { a, b, c })
        {
            try
            {
                await gate.ExecuteAsync(_ =>
                {
                    starts.Add((clock.GetUtcNow() - DateTimeOffset.UnixEpoch).TotalSeconds);
                    if (gate == b) throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429");
                    return Task.FromResult(new StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia([1], "image/png"));
                }, default);
            }
            catch (TransientMediaGenerationException ex) when (gate == b && ex.ErrorCode == "GEMINI_IMAGE_HTTP_429") { }
        }
        Assert.Equal(new[] { 0d, 2.5, 7.5 }, starts.Select(x => Math.Round(x, 3)));
        var blocked = await Assert.ThrowsAsync<TransientMediaGenerationException>(() =>
            b.ExecuteAsync(_ => throw new InvalidOperationException(), default));
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", blocked.ErrorCode);
    }

    [Fact]
    public async Task RecoveryIsSpacedAndSuccessClearsPreviousRegionalRefusal()
    {
        var clock = new Clock();
        var options = Images();
        options.Concurrency = 2;
        var pacer = new ImageRequestPacer(options, 3, clock);
        pacer.OnQuota("global");
        pacer.OnQuota("us");
        pacer.OnQuota("eu");
        await Assert.ThrowsAsync<TransientMediaGenerationException>(() => pacer.WaitAsync(default));
        clock.Advance(pacer.PauseRemaining);
        using (var probe = await pacer.WaitAsync(default)) pacer.OnSuccess(probe.Generation);
        pacer.OnQuota("eu");
        pacer.CheckAvailability();
        using var next = await pacer.WaitAsync(default);
        Assert.Equal(TimeSpan.FromSeconds(10), Assert.Single(clock.Delays));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void PausesOnlyWhenEveryRegionHasRefused(int count)
    {
        var regions = new[] { "global", "us", "eu" }.Take(count).ToArray();
        var pacer = new ImageRequestPacer(Images(), count, new Clock());
        foreach (var region in regions[..^1])
        {
            pacer.OnQuota(region);
            pacer.OnQuota(region);
            pacer.CheckAvailability();
        }
        pacer.OnQuota(regions[^1]);
        Assert.Equal(TimeSpan.FromSeconds(15), pacer.PauseRemaining);
    }

    [Fact]
    public async Task PausesLongerWhenEveryRegionRefusesAgainUntilAPictureIsDrawn()
    {
        var clock = new Clock();
        var options = Images();
        options.Concurrency = 2;
        var pacer = new ImageRequestPacer(options, 3, clock);
        double RefuseEverywhere()
        {
            foreach (var region in new[] { "global", "us", "eu" }) pacer.OnQuota(region);
            var pause = pacer.PauseRemaining;
            clock.Advance(pause);
            return pause.TotalSeconds;
        }
        Assert.Equal(new[] { 15d, 30, 30 }, new[] { RefuseEverywhere(), RefuseEverywhere(), RefuseEverywhere() });
        using (var probe = await pacer.WaitAsync(default)) pacer.OnSuccess(probe.Generation);
        Assert.Equal(15, RefuseEverywhere());
    }

    [Fact]
    public void OldRefusalsDoNotCountTowardsAPause()
    {
        var clock = new Clock();
        var options = Images();
        options.Concurrency = 2;
        var pacer = new ImageRequestPacer(options, 3, clock);
        pacer.OnQuota("global");
        pacer.OnQuota("us");
        clock.Advance(TimeSpan.FromSeconds(31));
        pacer.OnQuota("eu");
        pacer.CheckAvailability();
    }

    [Fact]
    public async Task OtherRegionWaitsForRecoveryAndCancellationReleasesTheProbe()
    {
        var clock = new Clock();
        var options = Images();
        options.Concurrency = 2;
        var pacer = new ImageRequestPacer(options, 3, clock);
        var first = new MediaBranchProviderGate(options, modality: "us", clock: clock, imagePacer: pacer);
        var second = new MediaBranchProviderGate(options, modality: "eu", clock: clock, imagePacer: pacer);
        pacer.OnQuota("global");
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = first.ExecuteAsync(async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }, stop.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clock.Advance(TimeSpan.FromSeconds(15));
        var calls = 0;
        var waiting = second.ExecuteAsync(_ =>
        {
            calls++;
            return Task.FromResult(new StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia([1], "image/png"));
        }, default);
        Assert.Equal(0, calls);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, calls);
        using var recovered = await pacer.WaitAsync(default);
        Assert.False(recovered.Recovering);
    }

    [Fact]
    public async Task CancelledWaitDoesNotSendAnImage()
    {
        var pacer = new ImageRequestPacer(Images(), 3);
        await pacer.WaitAsync(default);
        using var stop = new CancellationTokenSource();
        var waiting = pacer.WaitAsync(stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Theory]
    [InlineData("invalid", "Unknown")]
    [InlineData("{\"error\":{\"message\":\"private\",\"status\":\"RESOURCE_EXHAUSTED\"}}", "ResourceExhausted")]
    [InlineData("{\"error\":{\"details\":[{\"@type\":\"type.googleapis.com/google.rpc.QuotaFailure\"}]}}", "QuotaFailure")]
    public void LogsOnlyKnownQuotaSignals(string response, string expected) =>
        Assert.Equal(expected, GeminiImageGenerationProvider.ThrottleDetail(Encoding.UTF8.GetBytes(response)));
}
