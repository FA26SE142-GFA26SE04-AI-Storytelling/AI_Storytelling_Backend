namespace StoryPlatform.Application.Abstractions.Realtime;

/// <summary>Các chủ đề cập nhật realtime giữa các vai trò qua SignalR.</summary>
public static class RealtimeTopics
{
    public const string ModerationQueue = "moderation_queue";
    public const string CommunityLibrary = "community_library";
    public const string CreatorStories = "creator_stories";
    public const string Roadmaps = "roadmaps";
    public const string Events = "events";
    public const string AdminTodo = "admin_todo";
}
