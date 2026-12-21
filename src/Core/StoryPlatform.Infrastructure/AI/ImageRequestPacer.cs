using StoryPlatform.Application.Features.MediaGeneration;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>One start schedule for all image regions in this process. No lock is held while drawing.</summary>
internal sealed class ImageRequestPacer(MediaBranchOptions images, int regions, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly TimeSpan _regional = TimeSpan.FromSeconds(60d / Math.Max(1, images.RateLimit.RequestsPerMinute));
    private readonly int _lanes = Math.Clamp(regions, 1, Math.Clamp(images.Concurrency, 1, 8));
    private DateTimeOffset _next;
    private DateTimeOffset _lastQuota;
    private DateTimeOffset _pauseUntil;
    private string? _lastRefusal;
    private readonly TimeSpan _backoff = TimeSpan.FromSeconds(Math.Min(
        Math.Clamp(images.QuotaRetryMaxDelaySeconds, 1, 3600),
        2 * Math.Clamp(images.QuotaRetryBaseDelaySeconds, 1, 600)));
    private int _pressure;
    private long _generation;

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

    public async Task<long> WaitAsync(CancellationToken ct)
    {
        // Only one timer is needed even if several workers are queued.
        await _turn.WaitAsync(ct);
        try { return await WaitForSlotAsync(ct); }
        finally { _turn.Release(); }
    }

    private async Task<long> WaitForSlotAsync(CancellationToken ct)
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
                    return _generation;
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
            // A single overloaded region can still fail over. Multiple refusals with no
            // intervening success pause all workers instead of probing every endpoint.
            if (_lastRefusal is not null && _lastRefusal != region && now - _lastQuota < _backoff && now >= _pauseUntil)
                _pauseUntil = now + _backoff;
            _lastRefusal = region;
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
            _lastRefusal = null;
            if (_pressure > 0) _pressure--;
        }
    }
}
