using System;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Gói bổ sung đã áp cho một tài khoản phụ huynh: phần cộng thêm (hồ sơ trẻ, lượt đọc thư viện, trợ lý viết)
/// còn hiệu lực khi StartAt &lt;= now &lt; ExpiresAt. Lượt AI của Add-on vẫn nằm ở CreditLot.
/// </summary>
public class UserAddOn : BaseEntity
{
    public int UserId { get; set; }
    public virtual UserAccount? User { get; set; }

    /// <summary>Giao dịch đã áp; mỗi giao dịch chỉ tạo tối đa một dòng.</summary>
    public int PaymentId { get; set; }
    public virtual PaymentTransaction? Payment { get; set; }

    /// <summary>Chu kỳ mà Add-on gắn vào; null nếu lúc áp không còn chu kỳ. Lượt đọc cộng thêm chỉ tính cho chu kỳ này.</summary>
    public int? SubscriptionId { get; set; }
    public virtual UserSubscription? Subscription { get; set; }

    public int ChildProfiles { get; set; }
    public int LibraryStories { get; set; }
    public int WritingAssistPerDay { get; set; }

    public DateTime StartAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
