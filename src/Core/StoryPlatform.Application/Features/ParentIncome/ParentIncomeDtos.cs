namespace StoryPlatform.Application.Features.ParentIncome;

/// <param name="TermsVersion">Phiên bản điều khoản phụ huynh đã đọc; khác bản hiện tại thì phải tải lại trang.</param>
public sealed record SubmitParentIncomeRequest(
    string? PenName, string? Introduction, bool RightsConfirmed, string? TermsVersion, bool TermsAccepted);

/// <param name="Status">None, Pending, Rejected, Approved hoặc Suspended.</param>
/// <param name="BlockedReason">Vì sao chưa nộp được đơn dù trạng thái cho phép: published_story_required, hoặc null.</param>
/// <param name="PenName">Bút danh đang hiện công khai; null khi chưa được duyệt.</param>
/// <param name="TransitionEndsAt">Hạn của thời gian chuyển tiếp còn hiệu lực; null khi không có.</param>
/// <param name="ShowPayouts">Từng được tính tiền, có số dư khác 0 hoặc đã nhập tài khoản ngân hàng.</param>
public sealed record ParentIncomeEnrollmentDto(
    string Status, bool CanApply, string? BlockedReason, string? PenName, DateTime? TransitionEndsAt, DateTime? EarningSince,
    string? SuspendedReason, string TermsVersion, bool ShowPayouts, ParentIncomeLatestApplicationDto? LatestApplication);

public sealed record ParentIncomeLatestApplicationDto(
    int Id, string PenName, string Introduction, string Status, DateTime CreatedAt, DateTime? ReviewedAt, string? RejectionReason);

public sealed record ParentIncomeReasonRequest(string? Reason);

/// <param name="IncomeStatus">None, Transition, Active hoặc Suspended.</param>
/// <param name="PublishedStories">Truyện đang ở thư viện; chỉ có ở chi tiết, danh sách trả null.</param>
/// <param name="RemovedForViolationCount">Số truyện từng bị gỡ vì vi phạm; chỉ có ở chi tiết, danh sách trả null.</param>
public sealed record AdminParentIncomeApplicationDto(
    int Id, int ApplicantUserId, string ApplicantUsername, string ApplicantFullName, string ApplicantEmail, string ApplicantStatus,
    string PenName, string Introduction, string Status, DateTime CreatedAt, DateTime? ReviewedAt, string? ReviewedByName,
    string? RejectionReason, string IncomeStatus, DateTime? IncomeSince, string? SuspendedReason,
    IReadOnlyList<ParentIncomeStoryDto>? PublishedStories, int? RemovedForViolationCount);

public sealed record ParentIncomeStoryDto(int StoryId, string Title);
