using System.Text.Json.Serialization;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ContentReports.DTOs;

public class CreateContentReportRequestDto
{
    public int StoryId { get; set; }

    /// <summary>SafetyConcern, Inappropriate, WrongAgeBand, Copyright, Cultural hoặc Other.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContentReportReason Reason { get; set; }

    /// <summary>Mô tả tùy chọn, tối đa 2000 ký tự.</summary>
    public string? Description { get; set; }

    /// <summary>Nguồn đính kèm tùy chọn, URL http/https tuyệt đối tối đa 500 ký tự.</summary>
    public string? AttachmentUrl { get; set; }
}

public class ContentReportResultDto
{
    public int ReportId { get; set; }
    public int StoryId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

/// <summary>Một báo cáo phụ huynh đã gửi, kèm tên truyện và mô tả để phụ huynh xem lại.</summary>
public class MyContentReportDto : ContentReportResultDto
{
    public string StoryTitle { get; set; } = string.Empty;
    public string? Description { get; set; }
}

/// <summary>
/// Chi tiết một mục report cho Moderator. Cố ý không có danh tính phụ huynh báo cáo, hồ sơ trẻ hay dữ liệu học tập;
/// mọi văn bản đã che số điện thoại, email và biệt danh bé.
/// </summary>
public class ContentReportDetailDto
{
    public int MinorRevisionDeadlineDays { get; init; }
    public bool ReadingMediaOnly { get; init; }
    public int ItemId { get; set; }
    public int ReportId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? AttachmentUrl { get; set; }
    public bool IsReviewItem { get; set; }
    /// <summary>Moderator tạo yêu cầu rà soát; chỉ có khi IsReviewItem = true, report của phụ huynh luôn null.</summary>
    public int? RequestedByUserId { get; set; }
    /// <summary>Tên hiển thị của Moderator đó (họ tên, dự phòng tên đăng nhập); không trả email.</summary>
    public string? RequestedByName { get; set; }
    /// <summary>"Claimed": mục đang do chính Moderator gọi API giữ.</summary>
    public string ItemStatus { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public ReportedStoryDto Story { get; set; } = new();
    public ReportedVersionDto? Version { get; set; }
    public List<ReportedSceneDto> Scenes { get; set; } = new();
    public List<ReportedVocabularyDto> Vocabulary { get; set; } = new();
    public List<ReportedQuizDto> Quizzes { get; set; } = new();
    public List<ReportedListeningDto> Listening { get; set; } = new();
    /// <summary>Mục lỗi đã ghi cho mục này (rỗng khi mục chưa quyết định).</summary>
    public List<ModerationFindingDto> Findings { get; set; } = new();
}

public class ReportedStoryDto
{
    public bool IsPublished { get; init; }
    public int StoryId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Genre { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    public int? ReadingLevel { get; set; }
    public string Language { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    /// <summary>
    /// Creator tác giả truyện; chỉ trả ở chi tiết report và chỉ khi Scope = "Creator".
    /// Truyện riêng của gia đình luôn null để không lộ phụ huynh.
    /// </summary>
    public int? AuthorUserId { get; set; }
    /// <summary>Tên hiển thị của Creator tác giả (họ tên, dự phòng tên đăng nhập); không trả email.</summary>
    public string? AuthorName { get; set; }
    public List<ReportedLabelDto> Labels { get; set; } = new();
}

public class ReportedLabelDto
{
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Nhóm nhãn: Genre, LifeValue, Learning hoặc SafetyWarning.</summary>
    public string Group { get; set; } = string.Empty;
}

public class ReportedVersionDto
{
    public int VersionId { get; set; }
    public int VersionNo { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string? Lesson { get; set; }
    public string? LessonMessage { get; set; }
}

public class ReportedSceneDto
{
    /// <summary>Id cảnh, dùng làm partId khi chỉ ra vị trí cần sửa.</summary>
    public int SceneId { get; set; }
    public int SceneIndex { get; set; }
    public string Text { get; set; } = string.Empty;
    public List<string> ImageUrls { get; set; } = new();
    public List<string> AudioUrls { get; set; } = new();
}

public class ReportedVocabularyDto
{
    /// <summary>Id mục, dùng làm partId khi chỉ ra vị trí cần sửa.</summary>
    public int Id { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Definition { get; set; } = string.Empty;
}

public class ReportedQuizDto
{
    /// <summary>Id mục, dùng làm partId khi chỉ ra vị trí cần sửa.</summary>
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public string? CorrectAnswer { get; set; }
    public string? Choices { get; set; }
}

public class ReportedListeningDto
{
    /// <summary>Id mục, dùng làm partId khi chỉ ra vị trí cần sửa.</summary>
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Kind { get; set; }
    public string? Prompt { get; set; }
    public string? CharacterName { get; set; }
    public string? SourceQuote { get; set; }
    public string? HiddenWord { get; set; }
    public string? Hint { get; set; }
    public string? Explanation { get; set; }
    public string? MatchFeedback { get; set; }
    public string? NoMatchFeedback { get; set; }
    public string? WaitFeedback { get; set; }
    public List<ReportedListeningOptionDto> Options { get; set; } = new();
}

public class ReportedListeningOptionDto
{
    public string Text { get; set; } = string.Empty;
    public string? Feedback { get; set; }
    public bool IsMatch { get; set; }
    /// <summary>None, Item, Target, Result, Clue, Node, Card, Fact.</summary>
    public string Role { get; set; } = "None";
    public int? CorrectOrder { get; set; }
    public string? ImageDescription { get; set; }
    public string? ImageUrl { get; set; }
}

public class DismissReportRequestDto
{
    /// <summary>Lý do không vi phạm (bắt buộc, tối đa 1000 ký tự).</summary>
    public string Reason { get; set; } = string.Empty;
}

public class ArchiveReportRequestDto
{
    public bool ReadingMediaOnlyVerified { get; init; }
    /// <summary>Lý do gỡ: SafetyConcern, Copyright hoặc Inappropriate.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ArchivedReason ArchiveReason { get; set; }

    /// <summary>Lý do chi tiết nội bộ (bắt buộc, tối đa 1000 ký tự).</summary>
    public string Reason { get; set; } = string.Empty;

    public List<string>? ViolatedParts { get; set; }

    public int? TargetVersionId { get; set; }
}

public class ContentReportStoryDecisionDto
{
    public bool ReadingMediaOnlyVerified { get; init; }
    /// <summary>RequestEditAndResubmit hoặc RemoveAndLock.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StoryModerationOutcome Outcome { get; set; }

    public List<string> ViolatedParts { get; set; } = new();

    public int? TargetVersionId { get; set; }

    /// <summary>
    /// Khi Outcome = RemoveAndLock và không gửi RejectionReasons: bắt buộc SafetyConcern, Copyright hoặc Inappropriate.
    /// Có RejectionReasons thì có thể bỏ trống: hệ thống tự suy ra từ lý do gỡ.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ArchivedReason? ArchiveReason { get; set; }

    /// <summary>
    /// Mã lý do gỡ &amp; khóa (giống Từ chối &amp; khóa ở Duyệt truyện, xem <c>StoryRejectionReasons</c>).
    /// Có giá trị thì Phần vi phạm không bắt buộc.
    /// </summary>
    public List<string>? RejectionReasons { get; set; }

    /// <summary>Vị trí lỗi: bắt buộc ≥ 1 khi RequestEditAndResubmit, tùy chọn khi RemoveAndLock.</summary>
    public List<ChangeRequestPartDto>? Parts { get; set; }

    /// <summary>Lý do chi tiết (bắt buộc, 1..1000 ký tự).</summary>
    public string Reason { get; set; } = string.Empty;
}

public class ContentReportDecisionResultDto
{
    public int ItemId { get; set; }
    public int ReportId { get; set; }
    public int StoryId { get; set; }
    public string Decision { get; set; } = string.Empty;
    public bool StoryArchived { get; set; }
    public DateTime DecidedAt { get; set; }
    public string? ModerationOutcome { get; set; }
    public List<string> ViolatedParts { get; set; } = new();
    public int? TargetVersionId { get; set; }
    public bool StoryPublished { get; set; }
    /// <summary>true khi yêu cầu sửa chỉ có lỗi Nhẹ và truyện vẫn công khai.</summary>
    public bool KeptPublic { get; init; }

    /// <summary>Hạn Creator sửa và gửi lại (chỉ khi KeptPublic).</summary>
    public DateTime? RevisionDueAt { get; init; }
}

public class CreateReviewItemRequestDto
{
    public int StoryId { get; set; }

    /// <summary>Khi rà soát một truyện trong bộ truyện mẫu: Id bộ (bộ phải đang công khai và chứa truyện).</summary>
    public int? ReadingRoadmapId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContentReportReason Reason { get; set; }

    /// <summary>Ghi chú tùy chọn, tối đa 2000 ký tự.</summary>
    public string? Description { get; set; }

    /// <summary>Nguồn đính kèm tùy chọn (URL http hoặc https, tối đa 500 ký tự).</summary>
    public string? AttachmentUrl { get; set; }
}
