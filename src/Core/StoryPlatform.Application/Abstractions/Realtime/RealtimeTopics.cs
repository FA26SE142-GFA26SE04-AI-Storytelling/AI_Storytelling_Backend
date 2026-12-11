namespace StoryPlatform.Application.Abstractions.Realtime;

/// <summary>Các chủ đề cập nhật realtime giữa các vai trò qua SignalR.</summary>
public static class RealtimeTopics
{
    public const string ModerationQueue = "moderation_queue";
    public const string CommunityLibrary = "community_library";
    public const string CreatorStories = "creator_stories";
    public const string Roadmaps = "roadmaps";
    /// <summary>Tiến độ lộ trình của một bé thay đổi (bé đọc xong truyện); EntityId = mã hồ sơ bé. Gửi tới chủ hồ sơ.</summary>
    public const string ChildRoadmap = "child_roadmap";
    public const string Events = "events";
    public const string AdminTodo = "admin_todo";
    /// <summary>Số dư / danh sách chi của Creator thay đổi (vừa chốt kỳ). Gửi tới Creator được cộng tiền và vai trò Administrator.</summary>
    public const string CreatorPayouts = "creator_payouts";
}
