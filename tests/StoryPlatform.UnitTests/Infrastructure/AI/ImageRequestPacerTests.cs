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

    [Fact]
    public async Task BackoffSurvivesLateSuccessAndRecoversGradually()
    {
        var clock = new Clock();
        var pacer = new ImageRequestPacer(new MediaGenerationOptions().Images, 3, clock);
        var previous = await pacer.WaitAsync(default);
        await pacer.WaitAsync(default);
        Assert.Equal(TimeSpan.FromMilliseconds(1667), Assert.Single(clock.Delays));
        Assert.Equal(TimeSpan.FromSeconds(5), pacer.OnQuota("global"));
        Assert.Equal(TimeSpan.FromSeconds(10), pacer.OnQuota("global"));
        pacer.OnSuccess(previous);
        for (var n = 0; n < 4; n++) pacer.OnSuccess(await pacer.WaitAsync(default));
        Assert.Equal(new[] { 10d, 10d, 5d, 1.667 }, clock.Delays.Skip(1).Select(x => Math.Round(x.TotalSeconds, 3)));
    }

    [Fact]
    public async Task ThreeRegionsShareStartTimesEvenWhenOnlyOneIsThrottled()
    {
        var clock = new Clock();
        var options = new MediaGenerationOptions().Images;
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
        Assert.Equal(new[] { 0d, 1.667, 6.667 }, starts.Select(x => Math.Round(x, 3)));
        var blocked = await Assert.ThrowsAsync<TransientMediaGenerationException>(() =>
            b.ExecuteAsync(_ => throw new InvalidOperationException(), default));
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", blocked.ErrorCode);
    }

    [Fact]
    public async Task RecoveryIsSpacedAndSuccessClearsPreviousRegionalRefusal()
    {
        var clock = new Clock();
        var pacer = new ImageRequestPacer(new MediaGenerationOptions().Images, 3, clock);
        pacer.OnQuota("global");
        pacer.OnQuota("us");
        await Assert.ThrowsAsync<TransientMediaGenerationException>(() => pacer.WaitAsync(default));
        clock.Advance(pacer.PauseRemaining);
        pacer.OnSuccess(await pacer.WaitAsync(default));
        pacer.OnQuota("eu");
        pacer.CheckAvailability();
        await pacer.WaitAsync(default);
        Assert.Equal(TimeSpan.FromSeconds(10), Assert.Single(clock.Delays));
    }

    [Fact]
    public async Task CancelledWaitDoesNotSendAnImage()
    {
        var pacer = new ImageRequestPacer(new MediaGenerationOptions().Images, 3);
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
