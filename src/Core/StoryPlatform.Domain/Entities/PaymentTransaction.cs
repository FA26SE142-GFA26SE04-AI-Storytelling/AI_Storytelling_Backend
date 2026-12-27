using System;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

public class PaymentTransaction : BaseEntity
{
    public int PlanId { get; set; }
    public virtual SubscriptionPlan? Plan { get; set; }

    public int PayerUserId { get; set; }
    public virtual UserAccount? PayerUser { get; set; }


    public string TransactionCode { get; set; } = string.Empty;
    /// <summary>Tổng tiền phải trả, đã nhân số lượng và trừ giảm giá.</summary>
    public int Amount { get; set; }
    /// <summary>Số đơn vị đã mua; các cột lượt bên dưới đã nhân sẵn số này.</summary>
    public int Quantity { get; set; } = 1;
    /// <summary>Phần trăm đã giảm lúc tạo giao dịch.</summary>
    public int DiscountPercent { get; set; }
    /// <summary>Số lượt AI của gói chốt lúc tạo giao dịch; null với giao dịch cũ thì dùng số của gói.</summary>
    public int? AiCredits { get; set; }
    /// <summary>Số lượt gửi duyệt chốt lúc tạo giao dịch; null với giao dịch cũ (gói của Creator thì dùng số của gói).</summary>
    public int? SubmitCredits { get; set; }
    /// <summary>Hạn mức truyện thư viện mới mỗi chu kỳ, chốt từ SubscriptionPlan.WeeklyNewLibraryStories lúc tạo giao dịch; null là không giới hạn.</summary>
    public int? NewLibraryStoriesLimit { get; set; }
    public LibraryLimitRule LibraryLimitRule { get; set; } = LibraryLimitRule.NewStories;

    // Quyền lợi gói chu kỳ (Reading/Creative) chốt lúc tạo giao dịch; chỉ đọc khi BenefitsSnapshotted = true.
    /// <summary>True khi các cột quyền lợi gói chu kỳ đã được chốt; false với giao dịch cũ thì đọc từ gói.</summary>
    public bool BenefitsSnapshotted { get; set; }
    public int? MaxChildProfiles { get; set; }
    public bool? CanCopyRoadmapTemplates { get; set; }
    /// <summary>Null khi đã chốt nghĩa là không giới hạn.</summary>
    public int? ReadAloudPerMonth { get; set; }
    public int? WritingAssistPerDay { get; set; }

    // Phần cộng thêm của Gói bổ sung chốt lúc tạo giao dịch; null với gói khác hoặc giao dịch cũ (coi như 0).
    public int? AddOnChildProfiles { get; set; }
    public int? AddOnLibraryStories { get; set; }
    public int? AddOnWritingAssistPerDay { get; set; }
    /// <summary>Tỷ lệ góp quỹ Creator của Gói bổ sung có bán lượt đọc, chốt lúc tạo giao dịch; null là không góp quỹ.</summary>
    public int? AddOnFundPercent { get; set; }
    /// <summary>Tỷ lệ góp quỹ Creator của gói tháng phụ huynh, chốt lúc tạo giao dịch; null là chưa chốt, dùng tỷ lệ đang cấu hình.</summary>
    public int? CycleFundPercent { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string? SepayTransactionId { get; set; }
    public string? QrCodeUrl { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? PaidAt { get; set; }
}
