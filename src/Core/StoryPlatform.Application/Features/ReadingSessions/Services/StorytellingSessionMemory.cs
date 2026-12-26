using System.Collections.Concurrent;
using System.Security.Cryptography;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>Câu đã duyệt và nhân vật vừa được nói tới; <c>Choices</c> là các nhân vật người kể vừa hỏi lại bé (tên → mã câu đáp).</summary>
public sealed record StorytellingFocus(string? ItemId, string? Name, IReadOnlyDictionary<string, string>? Choices);

/// <summary>
/// Trí nhớ hội thoại tạm thời trong RAM cho từng phiên đọc:
/// chỉ giữ số lượt hỏi–đáp gần nhất Admin đặt, không quá 10 (đã lọc PII), không ghi xuống DB hay telemetry,
/// và tự hết hạn hoặc bị xóa khi kết thúc phiên, đổi bản truyện/gói hoặc thu hồi quyền.
/// </summary>
public sealed class StorytellingSessionMemory : IDisposable
{
    /// <summary>Trần cứng, bằng con số ghi trong lời xin phép phụ huynh; số đang dùng do Admin đặt trong khoảng này.</summary>
    public const int MaxTurnsPerSession = 10;
    private const int MaxSessions = 4096;
    private const int MaxUtteranceLength = StorytellingUtterancePrivacy.MaxLength;
    private const int MaxReplyLength = 440;
    private static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(30);

    private sealed record SessionMemoryEntry(
        int ChildProfileId,
        int StoryVersionId,
        int PackageRevision,
        IReadOnlyList<GroundedConversationTurn> Turns,
        DateTime ExpiresAtUtc);

    private readonly ConcurrentDictionary<int, SessionMemoryEntry> _sessions = new();
    private readonly ConcurrentDictionary<int, (int VersionId, int Revision, StorytellingFocus Focus, DateTime ExpiresAtUtc)> _focuses = new();
    private readonly ConcurrentDictionary<int, (int VersionId, int Revision, int Page, DateTime ExpiresAtUtc)> _sections = new();
    private readonly ConcurrentDictionary<int, (byte[] AudioHash, IReadOnlyList<string> Heard, DateTime ExpiresAtUtc)> _hearings = new();
    private static readonly TimeSpan HearingTtl = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _clock;
    private readonly ITimer _expiryTimer;

    public StorytellingSessionMemory(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        var sessions = _sessions;
        var focuses = _focuses;
        var sections = _sections;
        var hearings = _hearings;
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
            foreach (var pair in sections)
                if (pair.Value.ExpiresAtUtc <= now)
                    sections.TryRemove(pair);
            foreach (var pair in hearings)
                if (pair.Value.ExpiresAtUtc <= now)
                    hearings.TryRemove(pair);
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
        string narratorReply,
        int maxTurns = MaxTurnsPerSession)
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
                    ? existing.Turns.Append(turn).TakeLast(Math.Clamp(maxTurns, 1, MaxTurnsPerSession)).ToArray()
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

    /// <summary>Số trang vừa được hỏi, 0 khi chưa hỏi đoạn nào. Không phải lời bé nên không cần quyền dùng AI.</summary>
    public int GetSection(int sessionId, int storyVersionId, int packageRevision) =>
        _sections.TryGetValue(sessionId, out var entry) && entry.VersionId == storyVersionId && entry.Revision == packageRevision
        && entry.ExpiresAtUtc > _clock.GetUtcNow().UtcDateTime ? entry.Page : 0;

    public void SetSection(int sessionId, int storyVersionId, int packageRevision, int page) =>
        _sections[sessionId] = (storyVersionId, packageRevision, page, _clock.GetUtcNow().UtcDateTime.Add(SessionTtl));

    /// <summary>
    /// Giữ chữ của câu vừa được xác nhận là gọi Tale trong chốc lát, để lượt hỏi gửi lên ngay sau đó khỏi nghe lại cùng đoạn ghi.
    /// Mỗi phiên một câu, dùng một lần, chỉ ở trong bộ nhớ.
    /// </summary>
    public void RememberHearing(int sessionId, byte[] audio, IReadOnlyList<string> heard) =>
        _hearings[sessionId] = (SHA256.HashData(audio), heard, _clock.GetUtcNow().UtcDateTime.Add(HearingTtl));

    /// <summary>Null khi đoạn ghi khác, đã dùng hoặc đã hết hạn.</summary>
    public IReadOnlyList<string>? TakeHearing(int sessionId, byte[] audio) =>
        _hearings.TryRemove(sessionId, out var entry) && entry.ExpiresAtUtc > _clock.GetUtcNow().UtcDateTime
        && entry.AudioHash.AsSpan().SequenceEqual(SHA256.HashData(audio)) ? entry.Heard : null;

    public void ClearSession(int sessionId)
    {
        _hearings.TryRemove(sessionId, out _);
        _sessions.TryRemove(sessionId, out _);
        _focuses.TryRemove(sessionId, out _);
        _sections.TryRemove(sessionId, out _);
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
        _sections.Clear();
        _hearings.Clear();
    }

    private static string Clamp(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen].TrimEnd();
    }
}
