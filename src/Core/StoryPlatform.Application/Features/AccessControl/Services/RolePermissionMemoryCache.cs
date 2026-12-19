using System.Collections.Concurrent;

namespace StoryPlatform.Application.Features.AccessControl.Services;

/// <summary>
/// Bản nhớ trong RAM của process cho quyền theo role, sống <see cref="Ttl"/> (singleton). Đứng trước Redis để mỗi
/// request có [HasPermission] không phải gọi Redis/DB. Administrator sửa quyền thì <c>PermissionService.InvalidateAsync</c>
/// xóa bản của process đó; instance khác (nếu có) có thể dùng quyền cũ tối đa <see cref="Ttl"/>.
/// </summary>
public sealed class RolePermissionMemoryCache(TimeProvider? clock = null)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(15);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAt, IReadOnlySet<string> Codes)> _entries =
        new(StringComparer.Ordinal);

    public bool TryGet(string roleCode, out IReadOnlySet<string> codes)
    {
        if (_entries.TryGetValue(roleCode, out var entry) && _clock.GetUtcNow() < entry.ExpiresAt)
        {
            codes = entry.Codes;
            return true;
        }
        codes = null!;
        return false;
    }

    public void Set(string roleCode, IReadOnlySet<string> codes) =>
        _entries[roleCode] = (_clock.GetUtcNow() + Ttl, codes);

    public void Remove(string roleCode) => _entries.TryRemove(roleCode, out _);
}
