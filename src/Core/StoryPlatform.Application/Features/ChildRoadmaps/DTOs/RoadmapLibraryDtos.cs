using System.Text.Json.Serialization;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

namespace StoryPlatform.Application.Features.ChildRoadmaps;

public class RoadmapLibraryQueryDto
{
    public string? AgeBand { get; set; }
    public int? ReadingLevel { get; set; }
    public int? ContentCategoryId { get; set; }
    /// <summary>Tuổi đích 6–10 của lộ trình theo kỹ năng.</summary>
    public int? TargetAge { get; set; }
    public string? Domain { get; set; }
    public string? SkillCode { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class RoadmapLibraryItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    public List<RoadmapCategoryDto> Categories { get; set; } = new();
    public int ReadingLevelMin { get; set; }
    public int ReadingLevelMax { get; set; }
    public int DefaultDaysPerStory { get; set; }
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string? OutcomeGoal { get; set; }
    /// <summary>Tổng số ngày của cả lộ trình (Days của từng truyện, mặc định DefaultDaysPerStory).</summary>
    public int TotalDays { get; set; }
    public int StoryCount { get; set; }
    public bool NeedsUpdate { get; set; }
    public DateTime? PublishedAt { get; set; }
}

public class RoadmapLibraryStoryDto
{
    public int StoryId { get; set; }
    public int Position { get; set; }
    public int? Days { get; set; }
    public string? Title { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    public int? ReadingLevel { get; set; }
    public bool IsAvailable { get; set; }
    public string? Phase { get; set; }
    public string? FocusInteractionType { get; set; }
}

public class RoadmapLibraryDetailDto : RoadmapLibraryItemDto
{
    public List<RoadmapLibraryStoryDto> Stories { get; set; } = new();
}

public class RoadmapCopyRequestDto
{
    public List<int> ChildProfileIds { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RoadmapInsertPosition Position { get; set; } = RoadmapInsertPosition.End;

    public int? DaysPerStory { get; set; }
}

public class RoadmapStepPlanDto
{
    public int StoryId { get; set; }
    public string? Title { get; set; }
    public int Position { get; set; }
    public int Days { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? SkipCode { get; set; }
    public string? Message { get; set; }
}

public class RoadmapChildPlanDto
{
    public int? EnrollmentId { get; set; }
    public int ChildProfileId { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string? SkipCode { get; set; }
    public string? Message { get; set; }
    public List<RoadmapStepPlanDto> Steps { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public class RoadmapCopyPlanDto
{
    public int RoadmapId { get; set; }
    public string RoadmapName { get; set; } = string.Empty;
    public List<RoadmapChildPlanDto> Children { get; set; } = new();
}
