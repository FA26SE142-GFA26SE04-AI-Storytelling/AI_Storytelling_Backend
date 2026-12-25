namespace StoryPlatform.Domain.Enums;

/// <summary>
/// Loại gói bán (Luồng 2). Legacy là gói Personal cũ, chỉ giữ để giao dịch cũ hiển thị đúng.
/// </summary>
public enum PlanType
{
    Legacy = 0,
    Reading = 1,
    Creative = 2,
    AddOn = 3,
    /// <summary>Gói Creator cũ: mua một lần, lượt không hết hạn. Đã ngừng bán, chỉ còn để áp giao dịch tạo trước đó.</summary>
    CreatorPack = 4,
    /// <summary>Gói tháng của Creator: lượt AI và lượt gửi duyệt cấp mỗi chu kỳ, hết hạn cùng chu kỳ.</summary>
    CreatorMonthly = 5
}
