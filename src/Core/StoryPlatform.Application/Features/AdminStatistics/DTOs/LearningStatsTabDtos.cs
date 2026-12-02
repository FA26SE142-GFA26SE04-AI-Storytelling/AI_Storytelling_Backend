using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public class LearningStatsQuery : AdminStatisticsQueryDto
{
    public List<AgeBand> AgeBands { get; set; } = [];
    public List<StorySource> StorySources { get; set; } = [];
}

public class LearningStatsTabDto : AdminStatisticsBaseDto
{
    public List<StatBreakdownRowDto> ByAgeBand { get; set; } = [];
    public List<StatBreakdownRowDto> ByFeeling { get; set; } = [];
    public List<StatBreakdownRowDto> QuizScoreBands { get; set; } = [];
    public List<TopStoryDto> TopStories { get; set; } = [];
}
