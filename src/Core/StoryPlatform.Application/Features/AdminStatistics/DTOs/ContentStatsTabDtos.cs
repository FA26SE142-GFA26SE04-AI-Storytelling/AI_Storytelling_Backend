using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public enum StoryStatusGroup { Draft, InReview, Approved, Rejected }

public class ContentStatsQuery : AdminStatisticsQueryDto
{
    public List<StoryStatusGroup> StoryStatuses { get; set; } = [];
    public List<int> CategoryIds { get; set; } = [];
    public List<StorySource> Sources { get; set; } = [];
    public List<StoryScope> Scopes { get; set; } = [];
}

public class TopStoryDto
{
    public int StoryId { get; set; }
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public string Scope { get; set; } = "";
    public int CompletedReadings { get; set; }
}

public class ContentStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatBreakdownRowDto> ByCategory { get; set; } = [];
    public List<StatBreakdownRowDto> BySource { get; set; } = [];
    public List<StatBreakdownRowDto> ByScope { get; set; } = [];
    public List<StatBreakdownRowDto> ByStatusGroup { get; set; } = [];
    public List<TopStoryDto> TopStories { get; set; } = [];
    public List<StatOptionDto> CategoryOptions { get; set; } = [];
}
