using System.Collections.Concurrent;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>Câu đã duyệt và nhân vật vừa được nói tới; <c>Choices</c> là các nhân vật người kể vừa hỏi lại bé (tên → mã câu đáp).</summary>
public sealed record StorytellingFocus(string? ItemId, string? Name, IReadOnlyDictionary<string, string>? Choices);

/// <summary>
/// Trí nhớ hội thoại tạm thời trong RAM cho từng phiên đọc:
/// chỉ giữ tối đa 2 lượt hỏi–đáp gần nhất (đã lọc PII), không ghi xuống DB hay telemetry,
/// và tự hết hạn hoặc bị xóa khi kết thúc phiên, đổi bản truyện/gói hoặc thu hồi quyền.
/// </summary>
public sealed class StorytellingSessionMemory : IDisposable
{
    public const int MaxTurnsPerSession = 2;
    private const int MaxSessions = 4096;
    private const int MaxUtteranceLength = 240;
    private const int MaxReplyLength = 280;
    private static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(30);

    private sealed record SessionMemoryEntry(
        int ChildProfileId,
        int StoryVersionId,
        int PackageRevision,
        IReadOnlyList<GroundedConversationTurn> Turns,
        DateTime ExpiresAtUtc);

    private readonly ConcurrentDictionary<int, SessionMemoryEntry> _sessions = new();
    private readonly ConcurrentDictionary<int, (int VersionId, int Revision, StorytellingFocus Focus, DateTime ExpiresAtUtc)> _focuses = new();
    private readonly TimeProvider _clock;
    private readonly ITimer _expiryTimer;

    public StorytellingSessionMemory(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        var sessions = _sessions;
        var focuses = _focuses;
        var time = _clock;
        var interval = TimeSpan.FromSeconds(1);
        _expiryTimer = time.CreateTimer(_ =>
        {
            var now = time.GetUtcNow().UtcDateTime;
            foreach (var pair in sessions)
                if (pair.Value.ExpiresAtUtc <= now)
                    sessions.TryRemove(pair);
            foreach (var pair in focuses)
                if (pair.Value.ExpiresAtUtc <= now)
                    focuses.TryRemove(pair.Key, out var _);
        }, null, interval, interval);
    }

    public IReadOnlyList<GroundedConversationTurn> GetRecentTurns(
        int sessionId,
        int childProfileId,
        int storyVersionId,
        int packageRevision)
    {
        PruneExpiredIfNeeded();
        if (!_sessions.TryGetValue(sessionId, out var entry))
            return [];

        var now = _clock.GetUtcNow().UtcDateTime;
        if (entry.ExpiresAtUtc <= now
            || entry.ChildProfileId != childProfileId
            || entry.StoryVersionId != storyVersionId
            || entry.PackageRevision != packageRevision)
        {
            _sessions.TryRemove(new KeyValuePair<int, SessionMemoryEntry>(sessionId, entry));
            return [];
        }

        return entry.Turns;
    }

    public void RecordTurn(
        int sessionId,
        int childProfileId,
        int storyVersionId,
        int packageRevision,
        string sanitizedUtterance,
        string narratorReply)
    {
        var q = Clamp(sanitizedUtterance, MaxUtteranceLength);
        var a = Clamp(narratorReply, MaxReplyLength);
        if (q.Length == 0 || a.Length == 0)
            return;

        PruneExpiredIfNeeded();
        var now = _clock.GetUtcNow().UtcDateTime;
        var expiresAt = now.Add(SessionTtl);
        var turn = new GroundedConversationTurn(q, a);

        _sessions.AddOrUpdate(
            sessionId,
            _ => new SessionMemoryEntry(childProfileId, storyVersionId, packageRevision, [turn], expiresAt),
            (_, existing) =>
            {
                var sameContext = existing.ExpiresAtUtc > now
                                  && existing.ChildProfileId == childProfileId
                                  && existing.StoryVersionId == storyVersionId
                                  && existing.PackageRevision == packageRevision;
                var updatedTurns = sameContext
                    ? existing.Turns.Append(turn).TakeLast(MaxTurnsPerSession).ToArray()
                    : [turn];
                return new SessionMemoryEntry(childProfileId, storyVersionId, packageRevision, updatedTurns, expiresAt);
            });
    }

    /// <summary>Không chứa lời bé nên không cần quyền dùng AI; vẫn hết hạn và xoá cùng phiên.</summary>
    public StorytellingFocus? GetFocus(int sessionId, int storyVersionId, int packageRevision) =>
        _focuses.TryGetValue(sessionId, out var entry) && entry.VersionId == storyVersionId && entry.Revision == packageRevision
        && entry.ExpiresAtUtc > _clock.GetUtcNow().UtcDateTime ? entry.Focus : null;

    public void SetFocus(int sessionId, int storyVersionId, int packageRevision, StorytellingFocus focus) =>
        _focuses[sessionId] = (storyVersionId, packageRevision, focus, _clock.GetUtcNow().UtcDateTime.Add(SessionTtl));

    public void ClearSession(int sessionId)
    {
        _sessions.TryRemove(sessionId, out _);
        _focuses.TryRemove(sessionId, out _);
    }

    public void ClearChild(int childProfileId)
    {
        foreach (var pair in _sessions)
        {
            if (pair.Value.ChildProfileId == childProfileId)
                _sessions.TryRemove(new KeyValuePair<int, SessionMemoryEntry>(pair.Key, pair.Value));
        }
    }

    private void PruneExpiredIfNeeded()
    {
        if (_sessions.Count <= MaxSessions)
            return;

        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var pair in _sessions)
        {
            if (pair.Value.ExpiresAtUtc <= now)
                _sessions.TryRemove(new KeyValuePair<int, SessionMemoryEntry>(pair.Key, pair.Value));
        }
    }

    public void Dispose()
    {
        _expiryTimer.Dispose();
        _sessions.Clear();
        _focuses.Clear();
    }

    private static string Clamp(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen].TrimEnd();
    }
}
