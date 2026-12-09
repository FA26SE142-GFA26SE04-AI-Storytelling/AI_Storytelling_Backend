namespace StoryPlatform.Domain.Enums;

/// <summary>Cách xác định thời điểm phần quỹ được ghi nhận cho một kỳ đã chốt.</summary>
public enum CreatorFundBasis
{
    /// <summary>Quỹ tính theo ngày giao dịch được thanh toán; dùng cho các kỳ chốt trước 2026-12-08.</summary>
    PaidAt = 1,

    /// <summary>Quỹ chia theo thời gian chu kỳ gói nằm trong kỳ.</summary>
    CycleDays = 2
}
