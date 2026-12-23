using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

[CollectionDefinition("Media provider real-time gate", DisableParallelization = true)]
public sealed class MediaProviderRealTimeGateCollection { }

[Collection("Media provider real-time gate")]
public sealed class MediaProviderCooldownTests
{
    [Fact]
    public async Task TtsQuotaFailureDefersOtherAudioRequests()
    {
        var clock = new Clock();
        var gate = new MediaBranchProviderGate(new(), modality: "Audio", clock: clock);
        var failure = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(_ =>
            throw new TransientMediaGenerationException("GEMINI_TTS_HTTP_429", retryAfter: TimeSpan.FromSeconds(40)), default));

        Assert.Equal("GEMINI_TTS_HTTP_429", failure.ErrorCode);
        Assert.True(failure.RetryAfter >= TimeSpan.FromSeconds(40));
        var deferred = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(_ =>
            throw new InvalidOperationException("Provider must not be called during cooldown"), default));
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", deferred.ErrorCode);
    }

    [Fact]
    public async Task Audio_circuit_waits_until_deadline_then_recovers_without_extending_on_blocked_calls()
    {
        var clock=new Clock();
        var gate=new MediaBranchProviderGate(new() {RateLimit=new(){BurstSize=100},
            CircuitBreaker=new(){FailureThreshold=2,DurationOfBreakSeconds=20}},modality:"Audio",clock:clock);
        var calls=0;
        Task<GeneratedMedia> Fail(CancellationToken _) {calls++;throw new TimeoutException();}
        for(var i=0;i<2;i++)await Assert.ThrowsAsync<TimeoutException>(()=>gate.ExecuteAsync(Fail,default));
        clock.Now+=TimeSpan.FromSeconds(10);
        for(var i=0;i<3;i++)
        {
            var blocked=await Assert.ThrowsAsync<TransientMediaGenerationException>(()=>gate.ExecuteAsync(Fail,default));
            Assert.Equal("MEDIA_CIRCUIT_OPEN",blocked.ErrorCode);
            Assert.Equal(TimeSpan.FromSeconds(10),blocked.RetryAfter);
        }
        Assert.Equal(2,calls);
        clock.Now+=TimeSpan.FromSeconds(11);
        await gate.ExecuteAsync(_=>{calls++;return Task.FromResult(new GeneratedMedia([1],"audio/wav"));},default);
        Assert.Equal(3,calls);
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static MediaBranchProviderGate Gate(Clock clock) => new(new MediaBranchOptions
    {
        RateLimit = new() { BurstSize = 100 },
        QuotaRetryBaseDelaySeconds = 10,
        QuotaRetryMaxDelaySeconds = 40,
    }, modality: "Image", clock: clock);

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public async Task Quota_failure_defers_all_workers_and_resumes_after_shared_deadline(int retryAfterSeconds)
    {
        var clock = new Clock();
        var gate = Gate(clock);
        var calls = 0;
        Task<GeneratedMedia> Fail(CancellationToken _) { calls++; throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429",
            retryAfter: retryAfterSeconds == 0 ? null : TimeSpan.FromSeconds(retryAfterSeconds)); }
        var first = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(Fail, default));
        Assert.True(first.RetryAfter >= TimeSpan.FromSeconds(Math.Max(10, retryAfterSeconds)));
        var blocked = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(Fail, default))));
        Assert.All(blocked, ex => Assert.Equal("MEDIA_PROVIDER_COOLDOWN", ex.ErrorCode));
        Assert.Equal(1, calls);
        clock.Now += first.RetryAfter!.Value + TimeSpan.FromMilliseconds(1);
        var second = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(Fail, default));
        Assert.True(second.RetryAfter >= TimeSpan.FromSeconds(20));
        clock.Now += second.RetryAfter!.Value + TimeSpan.FromMilliseconds(1);
        await gate.ExecuteAsync(_ => Task.FromResult(new GeneratedMedia([1], "image/png")), default);
        var reset = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(Fail, default));
        if (retryAfterSeconds == 0) Assert.InRange(reset.RetryAfter!.Value.TotalSeconds, 10, 12.5);
    }

    private static Task<GeneratedMedia> Refuse(CancellationToken _) =>
        throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429");

    private static async Task<TimeSpan> RefusedAsync(Task<GeneratedMedia> call) =>
        (await Assert.ThrowsAsync<TransientMediaGenerationException>(() => call)).RetryAfter!.Value;

    [Fact]
    public async Task Refusals_of_requests_sent_together_count_as_one()
    {
        var clock = new Clock();
        var gate = Gate(clock);
        var replies = Enumerable.Range(0, 5).Select(_ =>
            new TaskCompletionSource<GeneratedMedia>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var calls = replies.Select(reply => gate.ExecuteAsync(_ => reply.Task, default)).ToArray();
        for (var i = 0; i < calls.Length; i++)
        {
            replies[i].SetException(new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429"));
            Assert.InRange((await RefusedAsync(calls[i])).TotalSeconds, 9, 12.5);
            clock.Now += TimeSpan.FromMilliseconds(100);
        }

        // The next round is refused again: only now does the rest double.
        clock.Now += TimeSpan.FromSeconds(13);
        Assert.InRange((await RefusedAsync(gate.ExecuteAsync(Refuse, default))).TotalSeconds, 20, 25);
    }

    [Fact]
    public async Task Refusal_from_the_same_round_still_honours_a_longer_retry_after()
    {
        var clock = new Clock();
        var gate = Gate(clock);
        var reply = new TaskCompletionSource<GeneratedMedia>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slower = gate.ExecuteAsync(_ => reply.Task, default);
        await RefusedAsync(gate.ExecuteAsync(Refuse, default));
        reply.SetException(new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.FromSeconds(90)));
        Assert.Equal(TimeSpan.FromSeconds(90), await RefusedAsync(slower));
        clock.Now += TimeSpan.FromSeconds(60);
        Assert.Equal(TimeSpan.FromSeconds(30), await RefusedAsync(gate.ExecuteAsync(Refuse, default)));
    }

    [Theory]
    [InlineData(5, 40, 45)]
    [InlineData(60, 10, 12.5)]
    public async Task Quiet_minute_after_a_rest_forgets_earlier_refusals(int quietSeconds, double min, double max)
    {
        var clock = new Clock();
        var gate = Gate(clock);
        for (var i = 0; i < 2; i++)
            clock.Now += await RefusedAsync(gate.ExecuteAsync(Refuse, default));
        clock.Now += TimeSpan.FromSeconds(quietSeconds);
        Assert.InRange((await RefusedAsync(gate.ExecuteAsync(Refuse, default))).TotalSeconds, min, max);
    }

    [Fact]
    public async Task Worker_already_waiting_for_a_rate_token_rechecks_shared_cooldown()
    {
        var gate = new MediaBranchProviderGate(new()
        {
            RateLimit = new() { BurstSize = 1, RequestsPerMinute = 60 },
            QuotaRetryBaseDelaySeconds = 300,
            QuotaRetryMaxDelaySeconds = 300,
        }, modality: "Image");
        var firstResponse = new TaskCompletionSource<GeneratedMedia>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var first = gate.ExecuteAsync(_ => { Interlocked.Increment(ref calls); return firstResponse.Task; }, default);
        var second = gate.ExecuteAsync(_ => { Interlocked.Increment(ref calls); return Task.FromResult(new GeneratedMedia([1], "image/png")); }, default);
        firstResponse.SetException(new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429"));
        await Assert.ThrowsAsync<TransientMediaGenerationException>(() => first);
        var blocked = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => second.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", blocked.ErrorCode);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Cancellation_while_waiting_for_rate_token_never_calls_provider()
    {
        var gate = new MediaBranchProviderGate(new() { RateLimit = new() { BurstSize = 1, RequestsPerMinute = 1 } }, modality: "Image");
        await gate.ExecuteAsync(_ => Task.FromResult(new GeneratedMedia([1], "image/png")), default);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.ExecuteAsync(_ =>
            throw new InvalidOperationException("Provider must not be called"), cts.Token));
    }

    [Fact]
    public async Task Older_inflight_success_does_not_clear_a_new_cooldown()
    {
        var clock = new Clock();
        var gate = Gate(clock);
        var pending = new TaskCompletionSource<GeneratedMedia>(TaskCreationOptions.RunContinuationsAsynchronously);
        var older = gate.ExecuteAsync(_ => pending.Task, default);
        await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(_ =>
            throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429"), default));
        pending.SetResult(new GeneratedMedia([1], "image/png"));
        await older;
        var blocked = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(_ =>
            throw new InvalidOperationException("Provider must not be called"), default));
        Assert.Equal("MEDIA_PROVIDER_COOLDOWN", blocked.ErrorCode);
    }

    [Fact]
    public async Task Circuit_open_response_blocks_other_workers_without_calling_provider()
    {
        var clock = new Clock();
        var gate = Gate(clock);
        await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(_ =>
            throw new TransientMediaGenerationException("MEDIA_CIRCUIT_OPEN", retryAfter: TimeSpan.FromSeconds(25)), default));
        var blocked = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => gate.ExecuteAsync(_ =>
            throw new InvalidOperationException("Provider must not be called"), default));
        Assert.Equal("MEDIA_CIRCUIT_OPEN", blocked.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(25), blocked.RetryAfter);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.ExecuteAsync(_ =>
            throw new InvalidOperationException("Provider must not be called"), cts.Token));
    }
}
