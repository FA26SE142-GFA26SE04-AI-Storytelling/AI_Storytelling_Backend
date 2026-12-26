using System.Text.Json.Serialization;

namespace StoryPlatform.Application.Features.Payments.DTOs;

public class SubscriptionPlanDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Reading | Creative | AddOn | CreatorMonthly.</summary>
    public string PlanType { get; set; } = string.Empty;
    /// <summary>User (phụ huynh) | Creator.</summary>
    public string Audience { get; set; } = string.Empty;
    public int PriceVnd { get; set; }
    public int AiCredits { get; set; }
    /// <summary>Số lượt gửi duyệt (gói của Creator và Gói bổ sung của phụ huynh).</summary>
    public int SubmitCredits { get; set; }
    /// <summary>
    /// Việc mua gói tháng này là gì so với gói đang dùng: New | Renew (nối sau) | Upgrade (dùng ngay) | Switch (nối sau);
    /// null với Gói bổ sung.
    /// </summary>
    public string? ChangeType { get; set; }
    /// <summary>False khi người gọi chưa đủ điều kiện mua (Add-on cần đang có gói còn hiệu lực).</summary>
    public bool IsPurchasable { get; set; } = true;
    public string? LockedReason { get; set; }
    /// <summary>Quyền lợi của gói chu kỳ (Gói Đọc, Gói Sáng tạo); null với Gói bổ sung và gói của Creator.</summary>
    public PlanBenefitsInputDto? Benefits { get; set; }
    /// <summary>Phần cộng thêm của Gói bổ sung; null với gói khác.</summary>
    public AddOnBenefitsDto? AddOnBenefits { get; set; }
    /// <summary>
    /// Ngày các phần mua thêm hết hạn cùng chu kỳ; lượt AI và lượt gửi duyệt của phụ huynh theo
    /// <see cref="AiCreditsValidDays"/> và <see cref="SubmitCreditsValidDays"/>.
    /// Chỉ có với Gói bổ sung đang mua được.
    /// </summary>
    public DateTime? AddOnExpiresAt { get; set; }
    /// <summary>Số ngày dùng được của lượt AI mua thêm, tính từ lúc thanh toán; null khi lượt hết hạn cùng chu kỳ.</summary>
    public int? AiCreditsValidDays { get; set; }
    /// <summary>Số ngày dùng được của lượt gửi duyệt mua thêm, tính từ lúc thanh toán; null khi lượt hết hạn cùng chu kỳ.</summary>
    public int? SubmitCreditsValidDays { get; set; }
    /// <summary>Số đơn vị tối đa mỗi lần mua; một đơn vị là toàn bộ lượt ghi trên gói. 1 là không cho mua nhiều.</summary>
    public int MaxQuantity { get; set; } = 1;
    /// <summary>Bậc giảm giá theo số lượng, tăng dần; rỗng là không giảm.</summary>
    public List<QuantityDiscountDto> QuantityDiscounts { get; set; } = [];
}

/// <summary>Một bậc giảm giá: mua từ MinQuantity đơn vị thì giảm DiscountPercent phần trăm.</summary>
public class QuantityDiscountDto
{
    public int MinQuantity { get; set; }
    public int DiscountPercent { get; set; }
}

/// <summary>Quyền lợi của gói chu kỳ (Luồng 2, 2h).</summary>
public class PlanBenefitsInputDto
{
    /// <summary>Số hồ sơ trẻ tối đa (≥ 1).</summary>
    public int MaxChildProfiles { get; set; }
    /// <summary>Số truyện thư viện công khai mới mỗi tuần; null = không giới hạn.</summary>
    public int? WeeklyNewLibraryStories { get; set; }
    public bool CanCopyRoadmapTemplates { get; set; }
    /// <summary>Số lần đọc to mỗi tháng — chỉ lưu, chưa chặn.</summary>
    public int? ReadAloudPerMonth { get; set; }
    /// <summary>Số lần dùng trợ lý viết mỗi ngày (giờ Việt Nam).</summary>
    public int WritingAssistPerDay { get; set; }
}

/// <summary>Phần cộng thêm của Gói bổ sung; hết hạn cùng chu kỳ gói hiện tại của phụ huynh.</summary>
public class AddOnBenefitsDto
{
    /// <summary>Số hồ sơ trẻ cộng thêm (0–10).</summary>
    public int ChildProfiles { get; set; }
    /// <summary>Số lượt đọc thư viện cộng thêm vào hạn mức của chu kỳ (0–10.000).</summary>
    public int LibraryStories { get; set; }
    /// <summary>Số lượt trợ lý viết cộng thêm mỗi ngày (0–1.000).</summary>
    public int WritingAssistPerDay { get; set; }
}

public class CreatePaymentTransactionRequestDto
{
    public int PlanId { get; set; }
    /// <summary>Số đơn vị muốn mua, từ 1 đến MaxQuantity của gói; bỏ trống là 1.</summary>
    public int? Quantity { get; set; }
}

public class PaymentTransactionDto
{
    public int Id { get; set; }
    public int PlanId { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public string PlanType { get; set; } = string.Empty;
    /// <summary>Tổng tiền phải trả, đã trừ giảm giá.</summary>
    public int Amount { get; set; }
    /// <summary>Số đơn vị đã mua.</summary>
    public int Quantity { get; set; } = 1;
    /// <summary>Phần trăm đã giảm theo số lượng; 0 là không giảm.</summary>
    public int DiscountPercent { get; set; }
    public string TransactionCode { get; set; } = string.Empty;
    /// <summary>Chỉ có khi giao dịch Pending còn hạn.</summary>
    public string? QrCodeUrl { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? SepayTransactionId { get; set; }
}

/// <summary>
/// Payload webhook SePay gửi tới — chỉ ánh xạ các trường cần dùng, tên trùng JSON key thật của SePay.
/// </summary>
public class SePayWebhookPayloadDto
{
    [JsonPropertyName("content")]
    public string? Content { get; set; }

    [JsonPropertyName("transferAmount")]
    public int TransferAmount { get; set; }

    [JsonPropertyName("referenceCode")]
    public string? ReferenceCode { get; set; }
}

/// <summary>Bộ lọc danh sách giao dịch của Admin. Search khớp một phần mã giao dịch, email hoặc tên đăng nhập người mua.</summary>
public class AdminTransactionQueryDto
{
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Status { get; set; }
    public string? Search { get; set; }
}

/// <summary>Giao dịch kèm người mua, cho Admin. Status và QrCodeUrl là giá trị đang lưu.</summary>
public class AdminPaymentTransactionDto : PaymentTransactionDto
{
    public int PayerUserId { get; set; }
    public string PayerEmail { get; set; } = string.Empty;
    public string PayerName { get; set; } = string.Empty;
}

public class AdminSubscriptionPlanDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PlanType { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public int PriceVnd { get; set; }
    public int AiCredits { get; set; }
    public int SubmitCredits { get; set; }
    public bool IsActive { get; set; }
    public PlanBenefitsInputDto? Benefits { get; set; }
    /// <summary>Phần cộng thêm (chỉ Gói bổ sung); null với gói khác.</summary>
    public AddOnBenefitsDto? AddOnBenefits { get; set; }
    /// <summary>Số đơn vị tối đa mỗi lần mua; một đơn vị là toàn bộ lượt ghi trên gói. 1 là không cho mua nhiều.</summary>
    public int MaxQuantity { get; set; } = 1;
    /// <summary>Bậc giảm giá theo số lượng, tăng dần; rỗng là không giảm.</summary>
    public List<QuantityDiscountDto> QuantityDiscounts { get; set; } = [];
}

/// <summary>Admin tạo gói mới (Luồng 5, 5a). Gói Reading/Creative bắt buộc có quyền lợi.</summary>
public class CreateSubscriptionPlanRequestDto
{
    public string Name { get; set; } = string.Empty;
    /// <summary>User (phụ huynh) | Creator.</summary>
    public string Audience { get; set; } = string.Empty;
    /// <summary>Reading | Creative | AddOn (phụ huynh) hoặc CreatorPack (Creator).</summary>
    public string PlanType { get; set; } = string.Empty;
    public int PriceVnd { get; set; }
    public int AiCredits { get; set; }
    /// <summary>Số lượt gửi duyệt — chỉ dùng cho Gói Creator.</summary>
    public int SubmitCredits { get; set; }
    public bool IsActive { get; set; } = true;
    public PlanBenefitsInputDto? Benefits { get; set; }
    /// <summary>Phần cộng thêm — chỉ dùng cho Gói bổ sung; bỏ trống thì coi như 0.</summary>
    public AddOnBenefitsDto? AddOnBenefits { get; set; }
    /// <summary>Số đơn vị tối đa mỗi lần mua (1–100) — chỉ Gói bổ sung của phụ huynh bán một loại lượt; bỏ trống thì là 1.</summary>
    public int? MaxQuantity { get; set; }
    /// <summary>Bậc giảm giá theo số lượng (tối đa 5 bậc); bỏ trống thì không giảm.</summary>
    public List<QuantityDiscountDto>? QuantityDiscounts { get; set; }
}

public class UpdateSubscriptionPlanRequestDto
{
    public string Name { get; set; } = string.Empty;
    public int PriceVnd { get; set; }
    public int AiCredits { get; set; }
    /// <summary>Số lượt gửi duyệt (Gói Creator); bỏ trống thì giữ nguyên.</summary>
    public int? SubmitCredits { get; set; }
    public bool IsActive { get; set; }
    /// <summary>Quyền lợi (chỉ gói Reading/Creative); bỏ trống thì giữ nguyên.</summary>
    public PlanBenefitsInputDto? Benefits { get; set; }
    /// <summary>Phần cộng thêm (chỉ Gói bổ sung); bỏ trống thì giữ nguyên.</summary>
    public AddOnBenefitsDto? AddOnBenefits { get; set; }
    /// <summary>Số đơn vị tối đa mỗi lần mua (1–100) — chỉ Gói bổ sung của phụ huynh bán một loại lượt; bỏ trống thì giữ nguyên.</summary>
    public int? MaxQuantity { get; set; }
    /// <summary>Bậc giảm giá theo số lượng (tối đa 5 bậc); bỏ trống thì giữ nguyên, danh sách rỗng thì xóa hết bậc.</summary>
    public List<QuantityDiscountDto>? QuantityDiscounts { get; set; }
}

/// <summary>Giao dịch đã Paid nhưng chưa được áp gói, chờ Admin xử lý (UC-L2-13).</summary>
public class ReconciliationExceptionDto
{
    public int Id { get; set; }
    /// <summary>Open | Resolved.</summary>
    public string Status { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolvedByName { get; set; }
    public AdminPaymentTransactionDto Transaction { get; set; } = new();
}
