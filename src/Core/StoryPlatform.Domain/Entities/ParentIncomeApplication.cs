using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Một lần phụ huynh nộp đơn để được chia tiền từ quỹ tác giả. Bị từ chối thì nộp lại thành đơn mới.
/// Mỗi tài khoản có tối đa một đơn Pending. Đơn không ảnh hưởng tới việc duyệt nội dung truyện.
/// </summary>
public class ParentIncomeApplication : BaseEntity
{
    public int ApplicantUserId { get; set; }
    public virtual UserAccount? Applicant { get; set; }

    /// <summary>Tên hiện công khai thay cho "Phụ huynh" sau khi được duyệt.</summary>
    public string PenName { get; set; } = string.Empty;
    public string Introduction { get; set; } = string.Empty;

    public string TermsVersion { get; set; } = string.Empty;
    public DateTime TermsAcceptedAt { get; set; }

    public ParentIncomeApplicationStatus Status { get; set; } = ParentIncomeApplicationStatus.Pending;

    public int? ReviewedByUserId { get; set; }
    public virtual UserAccount? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }

    /// <summary>Lý do từ chối, bắt buộc khi Rejected; phụ huynh thấy lý do này.</summary>
    public string? RejectionReason { get; set; }
}
