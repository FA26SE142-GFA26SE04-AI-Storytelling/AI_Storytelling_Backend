using StoryPlatform.Application.Features.MediaGeneration;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Share start times across regions. During quota recovery allow just one new probe at a time.
/// All workers pause only after every region has refused with no picture drawn in between.
/// </summary>
internal sealed class ImageRequestPacer(MediaBranchOptions images, int regions, TimeProvider? clock = null,
    TimeSpan? probeAnswer = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly TimeSpan _regional = TimeSpan.FromSeconds(60d / Math.Max(1, images.RateLimit.RequestsPerMinute));
    private readonly int _lanes = Math.Clamp(regions, 1, Math.Clamp(images.Concurrency, 1, 8));
    private DateTimeOffset _next;
    private DateTimeOffset _lastQuota;
    private DateTimeOffset _pauseUntil;
    private readonly HashSet<string> _refused = [];
    private int _pauses;
    private readonly TimeSpan _backoff = Pause(images, 2);
    private readonly TimeSpan _firstBackoff = Pause(images, 1);
    private int _pressure;
    private long _generation;

    private static TimeSpan Pause(MediaBranchOptions images, int factor) => TimeSpan.FromSeconds(Math.Min(
        Math.Clamp(images.QuotaRetryMaxDelaySeconds, 1, 3600),
        factor * Math.Clamp(images.QuotaRetryBaseDelaySeconds, 1, 600)));

    public TimeSpan PauseRemaining
    {
        get { lock (_sync) return _pauseUntil - _clock.GetUtcNow(); }
    }

    public void CheckAvailability()
    {
        var remaining = PauseRemaining;
        if (remaining > TimeSpan.Zero)
            throw new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: remaining);
    }

    private TimeSpan Spacing => _pressure switch
    {
        0 => _regional / _lanes,
        1 => _regional,
        _ => _regional * 2
    };

    internal sealed class Slot(long generation, SemaphoreSlim? recoveryTurn) : IDisposable
    {
        private SemaphoreSlim? _recoveryTurn = recoveryTurn;
        public bool Recovering { get; } = recoveryTurn != null;
        public long Generation { get; } = generation;
        public void Dispose() => EndProbe();
        public void EndProbe() => Interlocked.Exchange(ref _recoveryTurn, null)?.Release();
    }

    public async Task<Slot> WaitAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            var slot = await WaitForSlotAsync(ct);
            if (!slot.Recovering) _turn.Release();
            else _ = EndProbeAsync(slot);
            return slot;
        }
        catch
        {
            _turn.Release();
            throw;
        }
    }

    // Google từ chối trong vòng một giây; quá lâu hơn nghĩa là đang vẽ, nên lượt kế tiếp không phải chờ vẽ xong.
    private async Task EndProbeAsync(Slot slot)
    {
        await Task.Delay(probeAnswer ?? TimeSpan.FromSeconds(2));
        slot.EndProbe();
    }

    private async Task<Slot> WaitForSlotAsync(CancellationToken ct)
    {
        while (true)
        {
            TimeSpan delay;
            lock (_sync)
            {
                ct.ThrowIfCancellationRequested();
                var now = _clock.GetUtcNow();
                if (_pauseUntil > now)
                    throw new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: _pauseUntil - now);
                delay = _next - now;
                if (delay <= TimeSpan.Zero)
                {
                    if (now - _lastQuota >= TimeSpan.FromMinutes(1)) _pressure = 0;
                    _next = now + Spacing;
                    return new Slot(_generation, _pressure > 0 ? _turn : null);
                }
            }
            // Recheck after waking: an in-flight request may have received a 429.
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)), _clock, ct);
        }
    }

    public TimeSpan OnQuota(string region)
    {
        lock (_sync)
        {
            _generation++;
            var now = _clock.GetUtcNow();
            // An overloaded region can still fail over while another one is untried. Only a refusal
            // from every region pauses all workers; a repeat without a picture pauses longer.
            if (now >= _pauseUntil)
            {
                if (now - _lastQuota >= _backoff) _refused.Clear();
                _refused.Add(region);
                if (regions > 1 && _refused.Count >= regions)
                {
                    _pauseUntil = now + (_pauses++ == 0 ? _firstBackoff : _backoff);
                    _refused.Clear();
                }
            }
            _lastQuota = now;
            _pressure = Math.Min(2, _pressure + 1);
            var resume = _lastQuota + Spacing;
            if (resume > _next) _next = resume;
            return Spacing;
        }
    }

    public void OnSuccess(long generation)
    {
        lock (_sync)
        {
            if (_generation != generation) return;
            _refused.Clear();
            _pauses = 0;
            if (_pressure > 0) _pressure--;
        }
    }
}
