using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

public class SubscriptionPlan : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public PlanType PlanType { get; set; } = PlanType.Legacy;
    public PlanAudience Audience { get; set; } = PlanAudience.User;
    public int PriceVnd { get; set; }
    public int AiCredits { get; set; }
    /// <summary>Số lượt gửi duyệt của gói (gói của Creator và Gói bổ sung của phụ huynh).</summary>
    public int SubmitCredits { get; set; }
    public bool IsActive { get; set; } = true;

    // Quyền lợi (chỉ có nghĩa với gói chu kỳ Reading/Creative).
    public int MaxChildProfiles { get; set; }
    /// <summary>Số truyện thư viện công khai mới mỗi tuần; null = không giới hạn.</summary>
    public int? WeeklyNewLibraryStories { get; set; }
    public bool CanCopyRoadmapTemplates { get; set; }
    /// <summary>Chỉ lưu, chưa chặn (để sau Defense 1.1).</summary>
    public int? ReadAloudPerMonth { get; set; }
    public int WritingAssistPerDay { get; set; }

    // Phần cộng thêm của Gói bổ sung (chỉ có nghĩa với AddOn); hết hạn cùng chu kỳ gói hiện tại.
    /// <summary>Số hồ sơ trẻ cộng thêm.</summary>
    public int AddOnChildProfiles { get; set; }
    /// <summary>Số lượt đọc thư viện cộng thêm vào hạn mức của chu kỳ.</summary>
    public int AddOnLibraryStories { get; set; }
    /// <summary>Số lượt trợ lý viết cộng thêm mỗi ngày.</summary>
    public int AddOnWritingAssistPerDay { get; set; }

    // Mua nhiều một lần (chỉ Gói bổ sung của phụ huynh bán một loại lượt); gói khác giữ 1 và null.
    /// <summary>Số đơn vị tối đa mỗi lần mua; một đơn vị là toàn bộ lượt ghi trên gói.</summary>
    public int MaxQuantity { get; set; } = 1;
    /// <summary>Bậc giảm giá dạng JSON [{ minQuantity, discountPercent }]; null là không giảm.</summary>
    public string? QuantityDiscounts { get; set; }
}
