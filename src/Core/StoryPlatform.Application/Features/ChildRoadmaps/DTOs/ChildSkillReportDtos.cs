using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

namespace StoryPlatform.Application.Features.ChildRoadmaps;

public class ChildSkillVoiceDto
{
    public int Recordings { get; set; }
    public int GoodWords { get; set; }
    public int RetryWords { get; set; }
    public int SkippedWords { get; set; }
    public int TotalWords { get; set; }
}

public class ChildSkillResultDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string DomainName { get; set; } = string.Empty;
    public string ScoringMode { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string LabelText { get; set; } = string.Empty;

    /// <summary>Chỉ có khi đủ dữ liệu (chế độ A / B).</summary>
    public double? Score { get; set; }

    /// <summary>Trung bình các lượt đã có điểm, kể cả khi chưa đủ dữ liệu; chỉ để xem.</summary>
    public double? ObservedScore { get; set; }
    public int ValidTurns { get; set; }
    public int StoryCount { get; set; }
    public int ParticipatedCount { get; set; }
    public ChildSkillVoiceDto? Voice { get; set; }
    public string? Note { get; set; }
}

public class ChildSkillProfileDto
{
    public int ChildProfileId { get; set; }
    public int? Age { get; set; }
    public int WindowDays { get; set; }
    public List<ChildSkillResultDto> Skills { get; set; } = new();
    public string? Message { get; set; }
}

public class ChildSkillComparisonDto
{
    /// <summary>"Compared" hoặc "NotComparable".</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>no_before, no_after, difficulty_gap, difficulty_unknown, mode_not_scored.</summary>
    public string? Reason { get; set; }
    public double? BeforeScore { get; set; }
    public double? AfterScore { get; set; }
    public int BeforeTurns { get; set; }
    public int AfterTurns { get; set; }
    public double? Delta { get; set; }

    /// <summary>Một mốc dưới 5 lượt: chỉ tham khảo.</summary>
    public bool SmallSample { get; set; }
    public string? Note { get; set; }
}

public class ChildEnrollmentSkillReportDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ScoringMode { get; set; } = string.Empty;
    public double? OverallScore { get; set; }
    public int OverallTurns { get; set; }
    public int ParticipatedCount { get; set; }
    public ChildSkillVoiceDto? Voice { get; set; }
    public ChildSkillComparisonDto Comparison { get; set; } = new();
}

public class RoadmapRecommendationDto
{
    public int RoadmapId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string? OutcomeGoal { get; set; }
    public int StoryCount { get; set; }
    public int TotalDays { get; set; }

    /// <summary>Mã các kỹ năng cần ưu tiên mà bộ này rèn.</summary>
    public List<string> MatchedSkillCodes { get; set; } = new();
    public bool CompletedBefore { get; set; }
    public string? Reason { get; set; }
}

public class ChildRoadmapRecommendationsDto
{
    public int ChildProfileId { get; set; }
    public int? Age { get; set; }

    /// <summary>NoAge, Targeted, NoMatch, NoWeakSkill hoặc NoData.</summary>
    public string Mode { get; set; } = string.Empty;
    public string? Message { get; set; }
    public List<ChildSkillResultDto> WeakSkills { get; set; } = new();
    public List<RoadmapRecommendationDto> Roadmaps { get; set; } = new();
}

public class ChildEnrollmentReportDto
{
    public ChildRoadmapEnrollmentDetailDto Enrollment { get; set; } = new();

    /// <summary>Số lượt có điểm trên các truyện của đăng ký (đúng tuổi của bộ).</summary>
    public int ValidInteractionCount { get; set; }

    /// <summary>Số lượt có điểm dưới 100 (phải thử lại hoặc lộ đáp án).</summary>
    public int NeededRetryCount { get; set; }
    public List<ChildEnrollmentSkillReportDto> Skills { get; set; } = new();
}
