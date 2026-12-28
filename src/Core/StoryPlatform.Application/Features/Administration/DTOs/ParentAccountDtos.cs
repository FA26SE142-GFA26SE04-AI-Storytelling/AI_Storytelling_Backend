using System.ComponentModel.DataAnnotations;
using StoryPlatform.Application.Features.TokenQuota.DTOs;

namespace StoryPlatform.Application.Features.Administration.DTOs;

public class ParentAccountDto
{
    public int Id { get; init; }
    public string Username { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
    public DateTime? LastLoginAt { get; init; }
    public string CurrentPlanType { get; init; } = string.Empty;
    public string CurrentPlanName { get; init; } = string.Empty;
    public DateTime? CurrentCycleEndAt { get; init; }
    public int ChildProfileCount { get; init; }
}

public class ParentAccountDetailDto : ParentAccountDto
{
    public int ActiveChildProfileCount { get; init; }
    public IReadOnlyList<ParentChildProfileDto> ChildProfiles { get; init; } = [];
    public ParentCycleDto? CurrentCycle { get; init; }
    public IReadOnlyList<ParentCycleDto> UpcomingCycles { get; init; } = [];
    public IReadOnlyList<ParentCycleDto> CycleHistory { get; init; } = [];
    public required ParentLibraryStoriesDto LibraryStories { get; init; }
    public required MyQuotaDto AiCredits { get; init; }
    public IReadOnlyList<ParentPaymentDto> RecentPayments { get; init; } = [];
    public string? LockReason { get; init; }
    public DateTime? LockedAt { get; init; }
}

/// <summary>Một hồ sơ trẻ cho quản trị xem: chỉ tuổi và trạng thái, không có tên, ảnh hay ID của trẻ.</summary>
public record ParentChildProfileDto(int? Age, string AgeBand, string Status);

public record ParentLibraryStoriesDto(int? Limit, int Used, string Period, DateTime PeriodStart, DateTime ResetsAt, string Rule);

public record ParentCycleDto(
    int SubscriptionId, string? PlanName, string? PlanType, string Status,
    DateTime StartAt, DateTime EndAt, int PaymentId, int? NewLibraryStoriesLimit, string LibraryLimitRule);

public record ParentPaymentDto(
    int Id, string? PlanName, string? PlanType, int Amount, string Status, DateTime CreatedAt, DateTime? PaidAt);

public class LockParentAccountRequestDto
{
    private string _reason = string.Empty;

    [Required(ErrorMessage = "Cần ghi lý do khóa.")]
    [StringLength(500, ErrorMessage = "Lý do khóa tối đa 500 ký tự.")]
    public string Reason
    {
        get => _reason;
        set => _reason = value?.Trim() ?? string.Empty;
    }
}
