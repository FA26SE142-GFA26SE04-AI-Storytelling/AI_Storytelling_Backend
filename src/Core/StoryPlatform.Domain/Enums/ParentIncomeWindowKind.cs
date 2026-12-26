namespace StoryPlatform.Domain.Enums;

/// <summary>Vì sao phụ huynh được tính tiền trong một khoảng thời gian.</summary>
public enum ParentIncomeWindowKind
{
    /// <summary>Đã có truyện trong thư viện trước khi có bước duyệt; được giữ thu nhập trong thời gian chuyển tiếp.</summary>
    Transition = 1,
    /// <summary>Admin đã duyệt (hoặc mở lại sau khi tạm dừng).</summary>
    Approved = 2
}
