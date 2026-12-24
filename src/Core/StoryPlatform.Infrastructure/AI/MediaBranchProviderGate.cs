using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>One singleton per modality. Also covers SDK providers outside the HTTP pipeline.</summary>
internal sealed class MediaBranchProviderGate(MediaBranchOptions options, ILogger? logger = null, string modality = "Media",
    TimeProvider? clock = null, ImageRequestPacer? imagePacer = null)
{
    private readonly MediaRequestRateLimiter _limiter = new(new MediaGenerationOptions { RateLimit = options.RateLimit });
    private readonly object _sync = new();
    private int _failures;
    private DateTimeOffset _openUntil;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTimeOffset _cooldownUntil;
    private int _quotaFailures;
    private static readonly TimeSpan QuotaMemory = TimeSpan.FromMinutes(1);

    private void CheckAvailability()
    {
        imagePacer?.CheckAvailability();
        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            if (_openUntil > now)
                throw new TransientMediaGenerationException("MEDIA_CIRCUIT_OPEN", retryAfter: _openUntil - now);
            if (_cooldownUntil > now)
                throw new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: _cooldownUntil - now);
        }
    }

    public async Task<GeneratedMedia> ExecuteAsync(Func<CancellationToken, Task<GeneratedMedia>> call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CheckAvailability();
        var wait = Stopwatch.StartNew();
        await _limiter.WaitAsync(ct);
        CheckAvailability();
        using var slot = imagePacer is null ? null : await imagePacer.WaitAsync(ct);
        logger?.LogInformation("Media provider wait Modality={Modality} DurationMs={DurationMs}", modality, wait.Elapsed.TotalMilliseconds);
        CheckAvailability();
        try
        {
            var result = await call(ct);
            if (slot != null) imagePacer!.OnSuccess(slot.Generation);
            lock (_sync)
            {
                _failures = 0;
                // An older in-flight success must not cancel a newer quota cooldown.
                if (_cooldownUntil <= _clock.GetUtcNow()) _quotaFailures = 0;
            }
            return result;
        }
        catch (TransientMediaGenerationException ex) when (!ct.IsCancellationRequested &&
            (ex.ErrorCode is "GEMINI_IMAGE_HTTP_429" or "GEMINI_TTS_HTTP_429" or "GOOGLE_CLOUD_TTS_HTTP_429"))
        {
            var spacing = imagePacer?.OnQuota(modality);
            TimeSpan delay;
            lock (_sync)
            {
                var now = _clock.GetUtcNow();
                // No call starts during a cooldown, so a refusal arriving in one was sent before it: same round, same rest.
                if (_cooldownUntil <= now)
                {
                    if (now - _cooldownUntil >= QuotaMemory) _quotaFailures = 0;
                    var baseSeconds = Math.Clamp(options.QuotaRetryBaseDelaySeconds, 1, 600);
                    var maxSeconds = Math.Clamp(options.QuotaRetryMaxDelaySeconds, baseSeconds, 3600);
                    var seconds = Math.Min(maxSeconds, baseSeconds * Math.Pow(2, Math.Min(_quotaFailures++, 8)));
                    _cooldownUntil = now.AddSeconds(seconds + Random.Shared.NextDouble() * Math.Min(5, seconds * 0.25));
                }
                if (ex.RetryAfter is { } after && now + after > _cooldownUntil) _cooldownUntil = now + after;
                delay = _cooldownUntil - now;
            }
            logger?.LogWarning("Media provider cooldown Modality={Modality} Code={Code} RetryDelayMs={RetryDelayMs} SharedSpacingMs={SharedSpacingMs} SharedPauseMs={SharedPauseMs}",
                modality, ex.ErrorCode, delay.TotalMilliseconds, spacing?.TotalMilliseconds, Math.Max(0, imagePacer?.PauseRemaining.TotalMilliseconds ?? 0));
            throw new TransientMediaGenerationException(ex.ErrorCode, ex, delay);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is not PermanentMediaGenerationException &&
            ex is not MediaProviderPrivacyException &&
            ex is not MediaProviderContextException)
        {
            lock (_sync)
            {
                if (ex is TransientMediaGenerationException { ErrorCode: "MEDIA_CIRCUIT_OPEN" } open)
                    _openUntil = _clock.GetUtcNow().Add(open.RetryAfter ?? TimeSpan.FromSeconds(Math.Max(10, options.CircuitBreaker.DurationOfBreakSeconds)));
                else if (++_failures >= Math.Max(2, options.CircuitBreaker.FailureThreshold))
                    _openUntil = _clock.GetUtcNow().AddSeconds(Math.Max(10, options.CircuitBreaker.DurationOfBreakSeconds));
            }
            throw;
        }
    }
}

internal sealed class GatedImageProvider(IImageGenerationProvider inner, MediaBranchProviderGate gate) : IImageGenerationProvider
{
    public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default) =>
        gate.ExecuteAsync(ct => inner.GenerateAsync(specification, ct), cancellationToken);
}

/// <summary>
/// Vẽ ảnh qua nhiều khu vực, mỗi khu vực có lượt và thời gian nghỉ riêng. Chỉ chuyển khu vực khi khu vực trước từ chối
/// TRƯỚC khi vẽ (hết lượt hoặc đang nghỉ), nên một lượt gọi không bao giờ vẽ hai ảnh. Lỗi khác giữ nguyên cách xử lý cũ.
/// Hỗ trợ làn Priority PayGo riêng (trên global), ưu tiên trước (Always) hoặc chỉ nâng cấp khi các vùng thường đều nghẽn (OnThrottle).
/// </summary>
internal sealed class RegionalImageProvider(
    IReadOnlyList<(string Location, IImageGenerationProvider Provider)> regions, ILogger? logger = null, bool roundRobin = true,
    ImageRequestPacer? pacer = null,
    (string Location, IImageGenerationProvider Provider)? priorityLane = null,
    bool priorityFirst = false,
    int priorityMaxCallsPerHour = 0,
    TimeProvider? clock = null) : IImageGenerationProvider
{
    private const string QuotaCode = "GEMINI_IMAGE_HTTP_429";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _prioritySync = new();
    private readonly List<DateTimeOffset> _priorityCalls = [];
    private int _priorityDowngradeStreak;
    private DateTimeOffset _priorityDowngradedUntil = DateTimeOffset.MinValue;
    private int _cursor;
    private int _resumeRegion = -1;

    private bool TryReservePrioritySlot(out DateTimeOffset? reservedAt)
    {
        reservedAt = null;
        if (priorityLane is null) return false;
        if (priorityMaxCallsPerHour <= 0) return true;
        lock (_prioritySync)
        {
            var now = _clock.GetUtcNow();
            var cutoff = now.AddHours(-1);
            _priorityCalls.RemoveAll(t => t <= cutoff);
            if (_priorityCalls.Count >= priorityMaxCallsPerHour) return false;
            _priorityCalls.Add(now);
            reservedAt = now;
            return true;
        }
    }

    private void ReleasePrioritySlot(DateTimeOffset? reservedAt)
    {
        if (reservedAt is not { } timestamp) return;
        lock (_prioritySync)
        {
            var index = _priorityCalls.IndexOf(timestamp);
            if (index >= 0) _priorityCalls.RemoveAt(index);
        }
    }

    private bool IsPriorityDowngraded()
    {
        if (regions.Count == 0) return false;
        lock (_prioritySync) return _clock.GetUtcNow() < _priorityDowngradedUntil;
    }

    private void RecordPriorityTraffic(string? trafficType)
    {
        lock (_prioritySync)
        {
            if (string.Equals(trafficType, "ON_DEMAND", StringComparison.OrdinalIgnoreCase))
            {
                if (++_priorityDowngradeStreak >= 2)
                    _priorityDowngradedUntil = _clock.GetUtcNow().AddSeconds(30);
            }
            else
            {
                _priorityDowngradeStreak = 0;
                _priorityDowngradedUntil = DateTimeOffset.MinValue;
            }
        }
    }

    public async Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var refusals = new List<(TransientMediaGenerationException Error, long At)>();
        var priorityTried = false;

        async Task<GeneratedMedia?> TryPriorityAsync()
        {
            if (priorityTried || !TryReservePrioritySlot(out var reservedAt)) return null;
            priorityTried = true;
            var (location, provider) = priorityLane!.Value;
            try
            {
                var media = await provider.GenerateAsync(specification, cancellationToken);
                RecordPriorityTraffic(media.GetMetadata("trafficType"));
                logger?.LogInformation("Image region used Location={Location} Refused={Refused}", location, refusals.Count);
                return media;
            }
            catch (TransientMediaGenerationException ex) when (!cancellationToken.IsCancellationRequested &&
                ex.ErrorCode is QuotaCode or "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_CIRCUIT_OPEN")
            {
                // Local cooldown/circuit rejections never issued an HTTP request, so refund the hourly slot.
                if (ex.ErrorCode is "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_CIRCUIT_OPEN")
                    ReleasePrioritySlot(reservedAt);
                refusals.Add((ex, Stopwatch.GetTimestamp()));
                return null;
            }
        }

        var standardPaused = pacer?.PauseRemaining is { } initialPause && initialPause > TimeSpan.Zero;
        if (priorityFirst && (standardPaused || !IsPriorityDowngraded()))
        {
            var priorityMedia = await TryPriorityAsync();
            if (priorityMedia is not null) return priorityMedia;
        }

        standardPaused = pacer?.PauseRemaining is { } currentPause && currentPause > TimeSpan.Zero;
        if (standardPaused)
        {
            if (priorityLane is null)
                pacer!.CheckAvailability();
            refusals.Add((new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: pacer!.PauseRemaining), Stopwatch.GetTimestamp()));
        }
        else if (regions.Count > 0)
        {
            var start = roundRobin && regions.Count > 1
                ? (int)(((uint)Interlocked.Increment(ref _cursor) - 1) % (uint)regions.Count)
                : 0;
            var resume = Interlocked.Exchange(ref _resumeRegion, -1);
            if (resume >= 0) start = resume;
            for (var offset = 0; offset < regions.Count; offset++)
            {
                var (location, provider) = regions[(start + offset) % regions.Count];
                try
                {
                    var media = await provider.GenerateAsync(specification, cancellationToken);
                    logger?.LogInformation("Image region used Location={Location} Refused={Refused}", location, refusals.Count);
                    return media;
                }
                catch (TransientMediaGenerationException ex) when (!cancellationToken.IsCancellationRequested &&
                    ex.ErrorCode is QuotaCode or "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_CIRCUIT_OPEN")
                {
                    refusals.Add((ex, Stopwatch.GetTimestamp()));
                    if (pacer?.PauseRemaining > TimeSpan.Zero)
                    {
                        // Keep the first untried region for the recovery probe. A locally
                        // blocked worker must not rotate the cursor during the pause.
                        if (roundRobin && ex.ErrorCode == QuotaCode && offset + 1 < regions.Count)
                            Interlocked.Exchange(ref _resumeRegion, (start + offset + 1) % regions.Count);
                        break;
                    }
                }
            }
        }

        if (!priorityTried)
        {
            var priorityMedia = await TryPriorityAsync();
            if (priorityMedia is not null) return priorityMedia;
        }

        if (refusals.Count == 0)
            throw new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: TimeSpan.FromSeconds(10));

        // Wait for both the shared pause and the earliest regional retry deadline.
        var now = Stopwatch.GetTimestamp();
        var soonest = refusals.Select(x => (x.Error, Remaining: x.Error.RetryAfter - Stopwatch.GetElapsedTime(x.At, now)))
            .MinBy(x => x.Remaining ?? TimeSpan.MaxValue);
        var retry = soonest.Remaining < TimeSpan.Zero ? TimeSpan.Zero : soonest.Remaining;
        if (priorityLane is null && pacer?.PauseRemaining is { } pause && pause > (retry ?? TimeSpan.Zero)) retry = pause;
        throw new TransientMediaGenerationException(
            refusals.Any(x => x.Error.ErrorCode == QuotaCode) ? QuotaCode : soonest.Error.ErrorCode,
            soonest.Error, retry);
    }

    /// <summary>Khu vực chính rồi tới các khu vực dự phòng, bỏ mục trống và mục trùng.</summary>
    public static IReadOnlyList<string> Locations(string primary, IEnumerable<string>? fallbacks) =>
        new[] { primary }.Concat(fallbacks ?? []).Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant()).Distinct().ToArray();
}

internal sealed class GatedTtsProvider(ITtsProvider inner, MediaBranchProviderGate gate) : ITtsProvider
{
    public string? ConfigurationFingerprint => inner.ConfigurationFingerprint;
    public bool SupportsNarrationDirection => inner.SupportsNarrationDirection;
    public Task<GeneratedMedia> GenerateAsync(string text, CancellationToken cancellationToken = default) =>
        gate.ExecuteAsync(ct => inner.GenerateAsync(text, ct), cancellationToken);

    public Task<GeneratedMedia> GenerateAsync(string text, string? narrationDirection, CancellationToken cancellationToken = default) =>
        gate.ExecuteAsync(ct => inner.GenerateAsync(text, narrationDirection, ct), cancellationToken);
}
