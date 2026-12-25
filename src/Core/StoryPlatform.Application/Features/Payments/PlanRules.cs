using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Payments;

/// <summary>Quy tắc theo loại gói, dùng chung cho màn mua gói và bước áp gói để hai nơi không lệch nhau.</summary>
public static class PlanRules
{
    /// <summary>Số ngày dùng được của lượt truyện AI phụ huynh mua thêm, tính từ lúc thanh toán.</summary>
    public const int ParentAiAddOnValidDays = 90;

    /// <summary>
    /// Số ngày dùng được của phần lượt AI trong Gói bổ sung; null khi lượt hết hạn cùng chu kỳ hoặc gói không có phần này.
    /// Chỉ áp cho phụ huynh, Gói bổ sung của Creator vẫn hết hạn cùng chu kỳ.
    /// </summary>
    public static int? AiCreditsValidDays(SubscriptionPlan plan, int aiCredits) =>
        plan.PlanType == PlanType.AddOn && plan.Audience == PlanAudience.User && aiCredits > 0
            ? ParentAiAddOnValidDays
            : null;

    /// <summary>Gói chạy theo chu kỳ tháng (có UserSubscription).</summary>
    public static bool IsMonthly(PlanType type) =>
        type is PlanType.Reading or PlanType.Creative or PlanType.CreatorMonthly;

    /// <summary>
    /// Nâng cấp thì gói mới có hiệu lực ngay: Gói Đọc lên Gói Sáng tạo, hoặc sang gói khác cùng loại có giá cao hơn.
    /// Các trường hợp còn lại nối sau chu kỳ hiện tại.
    /// </summary>
    public static bool IsUpgrade(SubscriptionPlan current, SubscriptionPlan next) =>
        (current.PlanType == PlanType.Reading && next.PlanType == PlanType.Creative)
        || (IsMonthly(next.PlanType) && current.PlanType == next.PlanType && current.Id != next.Id
            && next.PriceVnd > current.PriceVnd);

    /// <summary>New | Renew | Upgrade | Switch; null khi <paramref name="next"/> không phải gói tháng.</summary>
    public static string? ChangeType(SubscriptionPlan? current, SubscriptionPlan next) =>
        !IsMonthly(next.PlanType) ? null
        : current == null ? "New"
        : current.Id == next.Id ? "Renew"
        : IsUpgrade(current, next) ? "Upgrade"
        : "Switch";
}
