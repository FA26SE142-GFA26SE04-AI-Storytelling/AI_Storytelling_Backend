namespace StoryPlatform.Application.Features.Badges.DTOs;

public sealed class BadgeDefinitionWriteRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HowToEarn { get; set; } = string.Empty;
    /// <summary>Tên enum BadgeCriteriaType, ví dụ "StoriesCompleted".</summary>
    public string CriteriaType { get; set; } = string.Empty;
    public int Threshold { get; set; }
    public int DisplayOrder { get; set; }
}

public sealed record BadgeDecisionRequest(bool Approved, string? Reason);
public sealed record BadgeRetireRequest(string? Reason);

public sealed record BadgeCriteriaTypeDto(string Code, string Name, int MinThreshold, int MaxThreshold);

public sealed class BadgeDefinitionDto
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HowToEarn { get; set; } = string.Empty;
    /// <summary>Link ký (có hạn) tới ảnh trong kho media; null khi chưa có ảnh.</summary>
    public string? IconUrl { get; set; }
    public string CriteriaType { get; set; } = string.Empty;
    public int Threshold { get; set; }
    public int DisplayOrder { get; set; }
    public string Status { get; set; } = string.Empty;
    /// <summary>Số bé đã nhận huy hiệu này.</summary>
    public int EarnedCount { get; set; }
    public int? CreatedByUserId { get; set; }
    public int? SubmittedByUserId { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public int? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTime? RetiredAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
