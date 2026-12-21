namespace StoryPlatform.Domain.Enums;

/// <summary>Trạng thái một lượt AI gợi ý sửa mục lỗi. Lưu dạng chuỗi (varchar 16).</summary>
public enum FindingSuggestionStatus
{
    Ready = 1,
    Applied = 2,
    Discarded = 3,
    /// <summary>AI viết xong nhưng không qua kiểm tra an toàn; không bao giờ trả nội dung về client.</summary>
    SafetyRejected = 4
}
