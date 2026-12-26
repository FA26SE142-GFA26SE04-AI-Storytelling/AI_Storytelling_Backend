namespace StoryPlatform.Domain.Enums;

/// <summary>Trạng thái một đơn đăng ký nhận thu nhập của phụ huynh.</summary>
public enum ParentIncomeApplicationStatus
{
    /// <summary>Chờ Admin duyệt.</summary>
    Pending = 1,
    /// <summary>Admin đã duyệt; lượt đọc từ lúc duyệt được chia tiền.</summary>
    Approved = 2,
    /// <summary>Admin từ chối kèm lý do; phụ huynh có thể nộp đơn mới.</summary>
    Rejected = 3
}
