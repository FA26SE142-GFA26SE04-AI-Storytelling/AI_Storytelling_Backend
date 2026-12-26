using System.Text.Json;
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

    /// <summary>Số ngày dùng được của lượt gửi duyệt phụ huynh mua thêm, tính từ lúc thanh toán.</summary>
    public const int ParentSubmitAddOnValidDays = 90;

    /// <summary>
    /// Số ngày dùng được của phần lượt gửi duyệt trong Gói bổ sung; cùng quy tắc với <see cref="AiCreditsValidDays"/>.
    /// </summary>
    public static int? SubmitCreditsValidDays(SubscriptionPlan plan, int submitCredits) =>
        plan.PlanType == PlanType.AddOn && plan.Audience == PlanAudience.User && submitCredits > 0
            ? ParentSubmitAddOnValidDays
            : null;

    /// <summary>Mua từ <paramref name="MinQuantity"/> đơn vị thì giảm <paramref name="DiscountPercent"/> phần trăm.</summary>
    public sealed record QuantityDiscount(int MinQuantity, int DiscountPercent);

    /// <summary>Đọc bậc giảm giá lưu trên gói; không có thì trả danh sách rỗng.</summary>
    public static IReadOnlyList<QuantityDiscount> ReadDiscounts(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<QuantityDiscount>>(json, JsonSerializerOptions.Web) ?? [];

    /// <summary>Danh sách rỗng lưu thành null.</summary>
    public static string? WriteDiscounts(IReadOnlyList<QuantityDiscount> tiers) =>
        tiers.Count == 0 ? null : JsonSerializer.Serialize(tiers, JsonSerializerOptions.Web);

    /// <summary>Phần trăm giảm của bậc cao nhất mà số lượng đạt tới; 0 khi chưa tới bậc nào.</summary>
    public static int DiscountPercentFor(IReadOnlyList<QuantityDiscount> tiers, int quantity) =>
        tiers.Where(tier => tier.MinQuantity <= quantity).MaxBy(tier => tier.MinQuantity)?.DiscountPercent ?? 0;

    /// <summary>Tổng tiền phải trả. Có giảm giá thì làm tròn xuống nghìn đồng, không giảm thì giữ nguyên.</summary>
    public static long TotalPrice(int unitPriceVnd, int quantity, int discountPercent)
    {
        var full = (long)unitPriceVnd * quantity;
        return discountPercent == 0 ? full : full * (100 - discountPercent) / 100 / 1000 * 1000;
    }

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
