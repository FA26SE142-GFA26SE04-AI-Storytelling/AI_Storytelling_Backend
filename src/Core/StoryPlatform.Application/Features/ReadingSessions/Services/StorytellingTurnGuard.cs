using System.Collections.Concurrent;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>
/// Chống xử lý lặp theo ClientEventId và khóa mỗi turn tối đa một lần phân giải
/// để bỏ qua kết quả đến muộn hoặc yêu cầu gửi trùng.
/// </summary>
public sealed class StorytellingTurnGuard
{
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(15);
    private const int MaxEntries = 4096;

    private readonly ConcurrentDictionary<(int SessionId, string ClientEventId), (StorytellingInteractResponseDto Response, DateTime ExpiresAtUtc)> _clientEvents = new();
    private readonly ConcurrentDictionary<(int SessionId, string TurnId), DateTime> _resolvedTurns = new();
    private readonly ConcurrentDictionary<int, (int Count, DateTime ExpiresAtUtc)> _unheard = new();
    private readonly TimeProvider _clock;

    public StorytellingTurnGuard(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public bool TryGetDuplicateEvent(int sessionId, string clientEventId, out StorytellingInteractResponseDto response)
    {
        PruneExpiredIfNeeded();
        if (_clientEvents.TryGetValue((sessionId, clientEventId), out var entry)
            && entry.ExpiresAtUtc > _clock.GetUtcNow().UtcDateTime)
        {
            response = entry.Response;
            return true;
        }

        response = default!;
        return false;
    }

    public bool IsTurnResolved(int sessionId, string turnId)
    {
        PruneExpiredIfNeeded();
        return _resolvedTurns.TryGetValue((sessionId, turnId), out var expiresAt)
               && expiresAt > _clock.GetUtcNow().UtcDateTime;
    }

    /// <summary>
    /// Giành quyền phân giải turn một cách nguyên tử: chỉ một request được xử lý (gọi ASR, chọn phản hồi);
    /// request đồng thời hoặc đến muộn của cùng turn nhận false.
    /// </summary>
    public bool TryClaimTurn(int sessionId, string turnId)
    {
        PruneExpiredIfNeeded();
        var now = _clock.GetUtcNow().UtcDateTime;
        var expiresAt = now.Add(EntryTtl);
        var key = (sessionId, turnId);
        while (true)
        {
            if (_resolvedTurns.TryAdd(key, expiresAt)) return true;
            if (!_resolvedTurns.TryGetValue(key, out var existing)) continue;
            if (existing > now) return false;
            // Bản ghi đã hết hạn: chỉ một request thay được giá trị cũ.
            if (_resolvedTurns.TryUpdate(key, expiresAt, existing)) return true;
        }
    }

    /// <summary>Trả lại turn đã giành khi xử lý lỗi trước khi có phản hồi, để client thử lại cùng turn.</summary>
    public void ReleaseTurn(int sessionId, string turnId) => _resolvedTurns.TryRemove((sessionId, turnId), out _);

    public void RecordResolution(int sessionId, string clientEventId, string turnId, StorytellingInteractResponseDto response)
    {
        PruneExpiredIfNeeded();
        var expiresAt = _clock.GetUtcNow().UtcDateTime.Add(EntryTtl);
        _resolvedTurns.TryAdd((sessionId, turnId), expiresAt);
        _clientEvents.TryAdd((sessionId, clientEventId), (response, expiresAt));
    }

    /// <summary>Số lượt liền nhau không nghe rõ lời bé trong phiên, tính cả lượt này.</summary>
    public int CountUnheard(int sessionId)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        return _unheard.AddOrUpdate(sessionId, (1, now.Add(EntryTtl)),
            (_, current) => (current.ExpiresAtUtc > now ? current.Count + 1 : 1, now.Add(EntryTtl))).Count;
    }

    public void ClearUnheard(int sessionId) => _unheard.TryRemove(sessionId, out _);

    private void PruneExpiredIfNeeded()
    {
        if (_unheard.Count > MaxEntries) _unheard.Clear();
        if (_clientEvents.Count <= MaxEntries && _resolvedTurns.Count <= MaxEntries)
            return;

        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var pair in _clientEvents)
        {
            if (pair.Value.ExpiresAtUtc <= now)
                _clientEvents.TryRemove(pair.Key, out _);
        }

        foreach (var pair in _resolvedTurns)
        {
            if (pair.Value <= now)
                _resolvedTurns.TryRemove(pair.Key, out _);
        }
    }
}
