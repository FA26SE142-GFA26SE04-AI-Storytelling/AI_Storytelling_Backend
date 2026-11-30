namespace StoryPlatform.Application.Abstractions.Realtime;

/// <summary>Sự kiện thông báo có hoạt động mới để client đồng bộ lại dữ liệu từ REST API.</summary>
public sealed record RealtimeActivityEvent(
    string Topic,
    string Action,
    int? EntityId = null,
    int? StoryId = null,
    string? ItemType = null,
    int? ActorUserId = null,
    DateTime? OccurredAt = null);
