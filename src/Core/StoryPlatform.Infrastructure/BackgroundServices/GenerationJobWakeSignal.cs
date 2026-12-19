namespace StoryPlatform.Infrastructure.BackgroundServices;

/// <summary>
/// Wakes the generation workers as soon as a <c>StoryGenerationJob</c> is saved, so they can sleep longer when idle
/// without delaying new jobs. Singleton; every <see cref="Notify"/> wakes all waiting workers.
/// </summary>
public sealed class GenerationJobWakeSignal
{
    private readonly object _gate = new();
    private TaskCompletionSource _next = NewSource();
    private long _version;

    /// <summary>Number of notifications so far. Read it before polling and pass it to <see cref="WaitAsync"/>.</summary>
    public long Version => Interlocked.Read(ref _version);

    public void Notify()
    {
        TaskCompletionSource fired;
        lock (_gate)
        {
            _version++;
            fired = _next;
            _next = NewSource();
        }
        fired.TrySetResult();
    }

    /// <summary>
    /// Returns at once if a notification happened after <paramref name="seenVersion"/> was read (none is lost),
    /// otherwise when notified or after <paramref name="timeout"/>.
    /// </summary>
    public async Task WaitAsync(long seenVersion, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task notified;
        lock (_gate)
        {
            if (_version != seenVersion) return;
            notified = _next.Task;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(timeout, timeoutCts.Token);
        await Task.WhenAny(notified, delay).ConfigureAwait(false);
        timeoutCts.Cancel(); // stop the timer when woken early
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
