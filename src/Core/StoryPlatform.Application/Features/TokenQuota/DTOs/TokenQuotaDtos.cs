using StoryPlatform.Application.Features.PlanBenefits.DTOs;

namespace StoryPlatform.Application.Features.TokenQuota.DTOs;

public class TokenQuotaStatusDto
{
    public bool IsUnlimited { get; set; }
    public string? Scope { get; set; }
    public int? QuotaLimit { get; set; }
    public int? QuotaUsed { get; set; }
    public int? Remaining { get; set; }
    public DateOnly? PeriodStart { get; set; }
    public DateOnly? PeriodEnd { get; set; }
}

public class QuotaPlanDto
{
    public string PlanType { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
}

/// <summary>
/// Lượt AI còn lại của tài khoản phụ huynh, tách theo nguồn (UC-L2-12). Plan null = mức Miễn phí.
/// </summary>
public class MyQuotaDto
{
    public QuotaPlanDto? Plan { get; set; }
    public QuotaPlanDto? NextPlan { get; set; }
    public int TrialCredits { get; set; }
    public int CycleCredits { get; set; }
    public int AddOnCredits { get; set; }
    /// <summary>Hạn sớm nhất trong các lượt AI mua thêm còn dùng được; null khi không có.</summary>
    public DateTime? AddOnCreditsExpiresAt { get; set; }
    public int OtherCredits { get; set; }
    public int TotalRemaining { get; set; }
    /// <summary>Quyền lợi đang áp dụng: gói chu kỳ đang hiệu lực hoặc mức Miễn phí (Luồng 2, 2h).</summary>
    public PlanBenefitsDto? Benefits { get; set; }
    /// <summary>Số truyện thư viện mới đã mở trong tuần (tính từ 00:00 thứ Hai giờ Việt Nam).</summary>
    public int NewLibraryStoriesThisWeek { get; set; }
    /// <summary>Số truyện thư viện mới đã mở trong kỳ đang áp dụng theo Benefits.</summary>
    public int NewLibraryStoriesUsed { get; set; }
    /// <summary>Số lần dùng trợ lý viết hôm nay (giờ Việt Nam).</summary>
    public int WritingAssistsToday { get; set; }
}

/// <summary>Admin cấp (Amount dương) hoặc trừ (Amount âm) lượt cho một tài khoản phụ huynh; Reason bắt buộc.</summary>
public class AdjustCreditsRequestDto
{
    public int UserId { get; set; }
    public int Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public class CreditAdjustmentDto
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int AdminId { get; set; }
    public string AdminName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    /// <summary>Tổng lượt còn lại ngay sau lần điều chỉnh; chỉ có ở response của thao tác điều chỉnh.</summary>
    public int? TotalRemainingAfter { get; set; }
}

/// <summary>
/// Lượt gửi duyệt của phụ huynh. <paramref name="Remaining"/> gồm cả lượt miễn phí và lượt mua thêm;
/// <paramref name="PurchasedRemaining"/> là phần mua thêm, <paramref name="PurchasedExpiresAt"/> là hạn sớm nhất của phần đó.
/// </summary>
public sealed record ParentSubmitQuotaDto(
    int MonthlyAllowance, int Remaining, DateTime ResetsAt, int PurchasedRemaining, DateTime? PurchasedExpiresAt);

/// <summary>Lượt còn lại của Content Creator (Luồng 2, 2f): lượt AI và lượt gửi duyệt, tách theo nguồn.</summary>
public class CreatorQuotaDto
{
    /// <summary>Gói tháng đang dùng; null = mức Miễn phí.</summary>
    public QuotaPlanDto? Plan { get; set; }
    /// <summary>Gói đã trả tiền, bắt đầu sau chu kỳ hiện tại.</summary>
    public QuotaPlanDto? NextPlan { get; set; }
    public CreatorCreditBalanceDto AiCredits { get; set; } = new();
    public CreatorCreditBalanceDto SubmitCredits { get; set; } = new();
    /// <summary>Thời điểm hạn mức tháng hết hạn và được cấp lại (00:00 ngày 1 tháng sau, giờ Việt Nam, lưu UTC).</summary>
    public DateTime MonthlyAllowanceResetsAt { get; set; }
}

public class CreatorCreditBalanceDto
{
    /// <summary>Số lượt hạn mức mỗi tháng.</summary>
    public int MonthlyAllowance { get; set; }
    /// <summary>Lượt hạn mức tháng còn lại.</summary>
    public int MonthlyRemaining { get; set; }
    /// <summary>Lượt còn lại trong gói tháng; hết hạn cùng chu kỳ.</summary>
    public int PlanRemaining { get; set; }
    /// <summary>Lượt mua thêm (Gói bổ sung) còn lại; hết hạn cùng chu kỳ.</summary>
    public int AddOnRemaining { get; set; }
    /// <summary>Lượt mua từ Gói Creator mua một lần trước đây còn lại (không hết hạn).</summary>
    public int PurchasedRemaining { get; set; }
    /// <summary>Lượt từ nguồn khác (ví dụ Admin cấp).</summary>
    public int OtherRemaining { get; set; }
    public int TotalRemaining { get; set; }
}
