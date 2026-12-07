using System.Text.Json.Serialization;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

namespace StoryPlatform.Application.Features.ChildRoadmaps;

public class ChildRoadmapEnrollmentDto
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public int RoadmapId { get; set; }
    public string RoadmapName { get; set; } = string.Empty;
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string? OutcomeGoal { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime EnrolledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    /// <summary>Số truyện của đăng ký không tính truyện đã bỏ qua hoặc gỡ.</summary>
    public int TotalCount { get; set; }
    public int CompletedCount { get; set; }
    public int SkippedCount { get; set; }
    public int RemovedCount { get; set; }
}

public class ChildRoadmapEnrollmentStoryDto
{
    public int ItemId { get; set; }
    public int StoryId { get; set; }
    public string? Title { get; set; }
    public string Status { get; set; } = string.Empty;
    public int Position { get; set; }
    public string? Phase { get; set; }
    public string? FocusInteractionType { get; set; }
    public DateTime? OpenedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class ChildRoadmapEnrollmentDetailDto : ChildRoadmapEnrollmentDto
{
    public List<ChildRoadmapEnrollmentStoryDto> Stories { get; set; } = new();
}

public enum RoadmapInsertPosition
{
    NextUp = 1,
    End = 2,
    Stage = 3
}

public static class ChildRoadmapPolicy
{
    public const int MaxNoteLength = 500;
    public const int MinExpectedDays = 1;
    public const int MaxExpectedDays = 90;
    public const int MaxChildrenPerRequest = 20;
    public const int HistoryLimit = 20;
}

public static class ChildRoadmapSkipCodes
{
    public const string AlreadyEnrolled = "already_enrolled";
    public const string NoPermission = "no_permission";
    public const string ProfileInactive = "profile_inactive";
    public const string NoAccessToStory = "no_access_to_story";
    public const string BlockedTopic = "blocked_topic";
    public const string WrongAge = "wrong_age";
    public const string TooLong = "too_long";
    public const string StoryUnavailable = "story_unavailable";
    public const string AlreadyInRoadmap = "already_in_roadmap";
    public const string FamilyConfirmationRequired = "family_confirmation_required";
    public const string FamilyStoryNoInteraction = "family_story_no_interaction";
    public const string FamilyStorySkillMismatch = "family_story_skill_mismatch";
}

public class AddRoadmapStoryRequestDto
{
    public int StoryId { get; set; }
    public List<int> ChildProfileIds { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RoadmapInsertPosition Position { get; set; } = RoadmapInsertPosition.End;

    /// <summary>Bắt buộc khi Position = Stage: số chặng đang đọc hoặc một chặng đang chờ.</summary>
    public int? StageNumber { get; set; }

    public int? ExpectedDays { get; set; }
    public string? Note { get; set; }
}

public class ChildAddResultDto
{
    public int ChildProfileId { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string? SkipCode { get; set; }
    public string? Message { get; set; }
    public int? ItemId { get; set; }
    public List<string> Warnings { get; set; } = new();
}

public class AddRoadmapStoryResultDto
{
    public List<ChildAddResultDto> Results { get; set; } = new();
}

public class ReorderRoadmapRequestDto
{
    /// <summary>Bố cục mới của mọi truyện đang chờ: mỗi phần tử là một chặng (danh sách itemId).</summary>
    public List<List<int>> Stages { get; set; } = new();
}

public class ChildRoadmapItemDto
{
    public int Id { get; set; }
    public int StoryId { get; set; }
    public string? Title { get; set; }
    /// <summary>Số chặng của truyện trong lộ trình (các truyện cùng chặng có cùng số).</summary>
    public int Position { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? SkipReason { get; set; }
    public string? Note { get; set; }
    public int? ExpectedDays { get; set; }
    public DateTime? ExpectedCompletionAt { get; set; }
    public DateTime? OpenedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int AddedByUserId { get; set; }
    public bool IsStoryAvailable { get; set; }
}

public class ChildRoadmapDto
{
    public int ChildProfileId { get; set; }

    /// <summary>Mọi truyện đang mở của chặng hiện tại (rỗng khi không có).</summary>
    public List<ChildRoadmapItemDto> OpenItems { get; set; } = new();

    /// <summary>Số chặng đang đọc; null khi không có truyện đang mở.</summary>
    public int? CurrentStage { get; set; }

    public List<ChildRoadmapItemDto> Waiting { get; set; } = new();
    public List<ChildRoadmapItemDto> History { get; set; } = new();
    public int CompletedCount { get; set; }
    public int TotalCount { get; set; }
}
