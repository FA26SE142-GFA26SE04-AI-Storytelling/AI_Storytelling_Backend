using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

/// <summary>Bước AI gặp lỗi, theo thứ tự người dùng đi qua.</summary>
public enum AiErrorStep { Idea, Outline, Content, Learning, Media, Assistance, SafetyCheck }

/// <summary>Bộ lọc của tab "Lỗi AI"; danh sách rỗng là lấy tất cả.</summary>
public class AiErrorStatsQuery : AdminStatisticsQueryDto
{
    public List<StoryScope> Scopes { get; set; } = [];
    public List<AiErrorStep> Steps { get; set; } = [];
    public List<GenerationFailureSource> Sources { get; set; } = [];
}

/// <summary>
/// Tab "Lỗi AI": lỗi AI người dùng hay gặp. Summary có <c>totalErrors</c>, <c>affectedUsers</c>, <c>affectedStories</c>,
/// <c>systemErrors</c>; series có <c>totalErrors</c>, <c>affectedUsers</c>.
/// </summary>
public class AiErrorStatsTabDto : AdminStatisticsBaseDto
{
    /// <summary>Luôn đủ 3 dòng system, user, unknown.</summary>
    public List<StatBreakdownRowDto> BySource { get; set; } = [];
    /// <summary>Luôn đủ 7 bước.</summary>
    public List<StatBreakdownRowDto> ByStep { get; set; } = [];
    /// <summary>Mỗi dòng là một bộ (bước, nhóm lỗi, nguồn), nhiều lần nhất trước; tối đa 50 dòng.</summary>
    public List<AiErrorRowDto> Rows { get; set; } = [];
}

public class AiErrorRowDto
{
    public string Step { get; set; } = "";
    public string StepLabel { get; set; } = "";
    public string Category { get; set; } = "";
    public string CategoryLabel { get; set; } = "";
    /// <summary>system, user hoặc unknown.</summary>
    public string Source { get; set; } = "";
    public int Count { get; set; }
    /// <summary>Số người khác nhau.</summary>
    public int Users { get; set; }
    /// <summary>Số truyện khác nhau.</summary>
    public int Stories { get; set; }
    public DateTime LastAt { get; set; }
    /// <summary>Tối đa 5 mã gốc nhiều nhất của dòng.</summary>
    public List<AiErrorCodeDto> Codes { get; set; } = [];
}

public class AiErrorCodeDto
{
    public string Code { get; set; } = "";
    public int Count { get; set; }
}
