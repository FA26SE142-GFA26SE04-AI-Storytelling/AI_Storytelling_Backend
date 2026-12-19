namespace StoryPlatform.Infrastructure.BackgroundServices;

/// <summary>
/// Idle wait of a polling worker: starts at the base delay and doubles after each empty poll up to the maximum.
/// Reset after work or a wake-up. Base is clamped to 1–30 s (as before), maximum to base–300 s.
/// </summary>
public sealed class IdleBackoff
{
    private readonly int _baseSeconds;
    private readonly int _maxSeconds;
    private int _currentSeconds;

    public IdleBackoff(int baseSeconds, int maxSeconds)
    {
        _baseSeconds = Math.Clamp(baseSeconds, 1, 30);
        _maxSeconds = Math.Clamp(maxSeconds, _baseSeconds, 300);
        _currentSeconds = _baseSeconds;
    }

    public TimeSpan Next()
    {
        var delay = TimeSpan.FromSeconds(_currentSeconds);
        _currentSeconds = Math.Min(_currentSeconds * 2, _maxSeconds);
        return delay;
    }

    public void Reset() => _currentSeconds = _baseSeconds;
}
