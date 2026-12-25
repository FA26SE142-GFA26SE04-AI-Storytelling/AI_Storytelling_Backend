using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

public class PublicReviewPackageDto
{
    public bool HasPublicComparison { get; set; }
    public bool ReadingMediaOnly { get; init; }
    public int ItemId { get; set; }
    public int StoryId { get; set; }
    public int StoryVersionId { get; set; }
    public int VersionNo { get; set; }
    public bool IsResubmission { get; set; }
    /// <summary>Mã tài khoản Creator gửi duyệt phiên bản này.</summary>
    public int? CreatedByUserId { get; set; }
    /// <summary>Tên hiển thị của Creator gửi duyệt (họ tên, dự phòng tên đăng nhập); không trả email.</summary>
    public string? CreatedByName { get; set; }
    /// <summary>Thời điểm gửi yêu cầu duyệt lên hàng đợi.</summary>
    public DateTime SubmittedAt { get; set; }
    public PublicReviewStoryDto Story { get; set; } = new();
    public List<PublicReviewLabelDto> ProposedLabels { get; set; } = new();
    public PublicReviewVersionDto Version { get; set; } = new();
    public List<PublicReviewSceneDto> Scenes { get; set; } = new();
    public List<PublicReviewVocabularyDto> Vocabulary { get; set; } = new();
    public List<PublicReviewQuizDto> Quizzes { get; set; } = new();
    public List<PublicReviewListeningDto> ListeningInteractions { get; set; } = new();
    public List<PublicReviewFlagDto> Flags { get; set; } = new();
    public bool AllFlagsResolved { get; set; }
    public PublicReviewProgressDto Progress { get; set; } = new();
    public PublicReviewChecklistDto Checklist { get; set; } = new();
    public List<ApproveBlockerDto> ApproveBlockers { get; set; } = new();
    public bool CanApprove { get; set; }
    /// <summary>Số tranh/âm thanh không ký được URL (file không còn trong kho); các mục đó có URL rỗng.</summary>
    public int UnavailableMediaCount { get; set; }
    /// <summary>Trạng thái quét an toàn AI của phiên bản đang duyệt (Safe, GrayZone, HardBlock hoặc NotChecked).</summary>
    public PublicReviewSafetyScanDto SafetyScan { get; set; } = new();
    public string? PreviousModeratorName { get; set; }
    public List<PublicReviewHistoryEntryDto> ReviewHistory { get; set; } = new();
    public List<ModerationItemEventSubmissionDto> EventSubmissions { get; set; } = new();
    /// <summary>Mục lỗi đã ghi cho chính mục duyệt này (rỗng khi mục chưa quyết định).</summary>
    public List<ModerationFindingDto> Findings { get; set; } = new();
    /// <summary>Mục lỗi vòng trước kèm phản hồi của creator, để moderator chọn Đạt / Chưa đạt khi duyệt lại (rỗng nếu không phải lần gửi lại).</summary>
    public List<ModerationFindingDto> PreviousFindings { get; set; } = new();
}

public class PublicReviewSafetyScanDto
{
    public string Status { get; set; } = "NotChecked";
    public string? Zone { get; set; }
    public decimal? RiskScore { get; set; }
    public string? Phase { get; set; }
    public string? Provider { get; set; }
    public string? Model { get; set; }
    /// <summary>Các lưu ý mức nhẹ AI ghi nhận khi kết luận vẫn là Safe; chỉ để tham khảo, không chặn duyệt.</summary>
    public List<PublicReviewFlagDto> AdvisoryFindings { get; set; } = new();
}

public class PublicReviewStoryDto
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Genre { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    /// <summary>Tuổi cụ thể 6–10 mà truyện nhắm tới (đã ghim khi tạo); null khi truyện không ghim tuổi, lúc đó dùng AgeBand.</summary>
    public int? Age { get; set; }
    public int? ReadingLevel { get; set; }
    public string? VocabularyLevel { get; set; }
    public string Language { get; set; } = string.Empty;
    public string? MoralLesson { get; set; }
    public string? CoverImageUrl { get; set; }
    public List<PublicReviewLabelDto> Labels { get; set; } = new();
}

public class PublicReviewLabelDto
{
    public int ContentCategoryId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Nhóm nhãn: Genre, LifeValue, Learning hoặc SafetyWarning.</summary>
    public string Group { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
}

public class PublicReviewVersionDto
{
    public string Title { get; set; } = string.Empty;
    public string? OutlineOpening { get; set; }
    public string? OutlineDevelopment { get; set; }
    public string? OutlineEnding { get; set; }
    public string? Content { get; set; }
    public string? Lesson { get; set; }
    /// <summary>Lời nhắn bé nghe sau khi đọc xong; null khi truyện không có phần này.</summary>
    public string? LessonMessage { get; set; }
}

public class PublicReviewSceneDto
{
    public int SceneId { get; set; }
    public int SceneIndex { get; set; }
    public string SceneText { get; set; } = string.Empty;
    public string? VisualDescription { get; set; }
    public bool Viewed { get; set; }
    public List<PublicReviewIllustrationDto> Illustrations { get; set; } = new();
    public List<PublicReviewSegmentDto> Segments { get; set; } = new();
}

public class PublicReviewIllustrationDto
{
    public string Source { get; set; } = "AiGenerated";
    public string? SourceDeclaration { get; set; }
    public string? RightsDeclaration { get; set; }
    public int BeatOrder { get; set; }
    public string VisualFocus { get; set; } = string.Empty;
    public int? AssetId { get; set; }
    public string? Url { get; set; }
}

public class PublicReviewSegmentDto
{
    public string AudioSource { get; set; } = "AiGenerated";
    public bool RequiresFullAudioReview { get; set; }
    public string? SourceDeclaration { get; set; }
    public string? RightsDeclaration { get; set; }
    public int SegmentId { get; set; }
    public int SegmentOrder { get; set; }
    public string Text { get; set; } = string.Empty;
    public int? AudioAssetId { get; set; }
    public string? AudioUrl { get; set; }
    public bool HasPronunciationWarning { get; set; }
    public bool Heard { get; set; }
}

public class PublicReviewVocabularyDto
{
    public string? SourceQuote { get; set; }
    public string? Example { get; set; }
    public int Id { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Definition { get; set; } = string.Empty;
}

public class PublicReviewQuizDto
{
    public string? SourceQuote { get; set; }
    public string? Explanation { get; set; }
    public string? Hint { get; set; }
    public string? LearningGoal { get; set; }
    public string? OptionFeedbackJson { get; set; }
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public string? CorrectAnswer { get; set; }
    public string? Choices { get; set; }
}

/// <summary>Một tương tác lúc nghe cho Moderator, kèm đáp án.</summary>
public class PublicReviewListeningDto
{
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Kind { get; set; }
    public int? StorySceneId { get; set; }
    public int AnchorOffset { get; set; }
    public string? Prompt { get; set; }
    public string? SourceQuote { get; set; }
    public string? CharacterName { get; set; }
    public string? HiddenWord { get; set; }
    public string? Hint { get; set; }
    public int? RevealOffset { get; set; }
    public string? Explanation { get; set; }
    public string? MatchFeedback { get; set; }
    public string? NoMatchFeedback { get; set; }
    public string? WaitFeedback { get; set; }
    public List<PublicReviewListeningOptionDto> Options { get; set; } = new();
    public List<PublicReviewListeningAudioDto> Audio { get; set; } = new();
}

public class PublicReviewListeningOptionDto
{
    public int Id { get; set; }
    public int SortOrder { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? Feedback { get; set; }
    public bool IsMatch { get; set; }
    /// <summary>None, Item, Target, Result, Clue, Node, Card, Fact.</summary>
    public string Role { get; set; } = "None";
    public int? CorrectOrder { get; set; }
    public string? SourceQuote { get; set; }
    public string? ImageDescription { get; set; }
    public string? ImageUrl { get; set; }
}

public class PublicReviewListeningAudioDto
{
    /// <summary>Null với audio của cả tương tác; có giá trị với audio của một thẻ (text, feedback).</summary>
    public int? OptionId { get; set; }
    public string? PartKey { get; set; }
    public int AssetId { get; set; }
    public string? Url { get; set; }
}

public class PublicReviewFlagDto
{
    public int? StartOffset { get; set; }
    public int? EndOffset { get; set; }
    public string? CriterionCode { get; set; }
    public string? EvidenceQuote { get; set; }
    public string? ContextNote { get; set; }
    public string FlagId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public bool Resolved { get; set; }
    public string? ResolvedReason { get; set; }
}

public class PublicReviewProgressDto
{
    public int TotalScenes { get; set; }
    public List<int> MissingSceneIds { get; set; } = new();
    public int AudioHeardCount { get; set; }
    public List<int> MissingWarningSegmentIds { get; set; } = new();
    public bool NeedsAtLeastOneAudio { get; set; }
    public bool RequiredViewsComplete { get; set; }
}

public class PublicReviewChecklistDto
{
    public bool? Safety { get; set; }
    public bool? AgeFit { get; set; }
    public bool? Education { get; set; }
    public bool? Language { get; set; }
    public bool? Copyright { get; set; }
    public bool? Image { get; set; }
    public bool? Audio { get; set; }
    public bool? Interaction { get; set; }
    internal bool InteractionRequired { get; init; } = true;

    public bool AllPassed =>
        Safety == true && AgeFit == true && Education == true && Language == true
        && Copyright == true && Image == true && Audio == true && (!InteractionRequired || Interaction == true);
}

public class MarkPartViewedRequestDto
{
    public string PartType { get; set; } = string.Empty;
    public int PartId { get; set; }
}

public class ResolveFlagRequestDto
{
    public string FlagId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class PublicReviewFlagsResultDto
{
    public List<PublicReviewFlagDto> Flags { get; set; } = new();
    public bool AllFlagsResolved { get; set; }
    public bool VersionCleared { get; set; }
}

public class ApproveBlockerDto
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class PublicReviewDecisionResultDto
{
    public int ItemId { get; set; }
    public string Decision { get; set; } = string.Empty;
    public int StoryId { get; set; }
    public int StoryVersionId { get; set; }
    public bool StoryPublished { get; set; }
    public DateTime DecidedAt { get; set; }
    public string? ModerationOutcome { get; set; }
    public List<string> ViolatedParts { get; set; } = new();
    public int? TargetVersionId { get; set; }
}

public class ChangeRequestPartDto
{
    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }
    /// <summary>Câu trích trong cảnh (chỉ với scene_text, tối đa 500 ký tự).</summary>
    public string? Quote { get; set; }
    /// <summary>"Minor" hoặc "Safety" (không phân biệt hoa thường); thiếu = Minor.</summary>
    public string? Severity { get; set; }

    /// <summary>Mã lý do an toàn; bắt buộc ≥ 1 khi Safety, phải rỗng khi Minor.</summary>
    public List<string>? SafetyReasons { get; set; }
    public string Note { get; set; } = string.Empty;
}

public class RequestChangesDto
{
    public bool ReadingMediaOnlyVerified { get; init; }
    public string GeneralNote { get; set; } = string.Empty;
    public List<ChangeRequestPartDto> Parts { get; set; } = new();
    public List<string>? ViolatedParts { get; set; }
    public int? TargetVersionId { get; set; }
    /// <summary>Kết luận cho từng mục lỗi của vòng trước (bắt buộc đủ khi item là lần gửi lại có mục lỗi).</summary>
    public List<FindingVerdictDto>? FindingVerdicts { get; set; }
}

public class RejectRequestDto
{
    public bool ReadingMediaOnlyVerified { get; init; }
    public string Reason { get; set; } = string.Empty;
    /// <summary>Mã lý do từ chối (bắt buộc ít nhất một, xem <c>StoryRejectionReasons</c>).</summary>
    public List<string>? RejectionReasons { get; set; }
    public List<string>? ViolatedParts { get; set; }
    /// <summary>Các vị trí lỗi (tùy chọn) để creator hiểu lý do; không có vòng phản hồi.</summary>
    public List<ChangeRequestPartDto>? Parts { get; set; }
    public int? TargetVersionId { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ArchivedReason? ArchiveReason { get; set; }
    /// <summary>Kết luận cho từng mục lỗi của vòng trước (bắt buộc đủ khi item là lần gửi lại có mục lỗi).</summary>
    public List<FindingVerdictDto>? FindingVerdicts { get; set; }
}

public class SubmitPublicStoryRequestDto
{
    public int StoryId { get; set; }
    public int StoryVersionId { get; set; }
    public List<int> ContentCategoryIds { get; set; } = new();
}

public class PublicStorySubmissionResultDto
{
    public int ItemId { get; set; }
    public int StoryId { get; set; }
    public int StoryVersionId { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsResubmission { get; set; }
    public int? PreviousItemId { get; set; }
}

public class PublicReviewHistoryEntryDto
{
    public int ItemId { get; set; }
    public int? StoryVersionId { get; set; }
    public int? VersionNo { get; set; }
    public string Decision { get; set; } = string.Empty;
    public int? DecidedByUserId { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? Reason { get; set; }
    public string? Feedback { get; set; }
}

public class PublicVersionComparisonDto
{
    public List<FindingChangeMarkDto> FindingMarks { get; set; } = new();
    public List<TextDiffEntryDto> FieldChanges { get; set; } = new();
    public string Against { get; set; } = string.Empty;
    public int BaseVersionId { get; set; }
    public int BaseVersionNo { get; set; }
    public int CurrentVersionId { get; set; }
    public int CurrentVersionNo { get; set; }
    public bool IsIdentical { get; set; }
    public List<TextDiffEntryDto> TextDiff { get; set; } = new();
    public PublicVersionMetricsDto BaseMetrics { get; set; } = new();
    public PublicVersionMetricsDto CurrentMetrics { get; set; } = new();
    public List<string> ChangedFields { get; set; } = new();
    /// <summary>Bản mới chưa chia cảnh (chưa chuẩn bị tranh, giọng đọc) nên không so sánh theo cảnh; không phải cảnh đã bị bỏ.</summary>
    public bool CurrentScenesNotPrepared { get; set; }
    public List<SceneChangeDto> SceneChanges { get; set; } = new();
    public List<ArtifactChangeDto> ArtifactChanges { get; set; } = new();
}

/// <summary>Một mục lỗi và trạng thái thay đổi tại đúng vị trí đó giữa hai phiên bản.</summary>
public class FindingChangeMarkDto
{
    public int FindingId { get; set; }
    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }
    public int? SceneIndex { get; set; }
    public string? Quote { get; set; }
    /// <summary>Khóa học liệu (câu hỏi, từ, khóa tương tác nghe) để giao diện tô sáng đúng mục.</summary>
    public string? Key { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingSeverity Severity { get; set; } = FindingSeverity.Minor;
    public string Note { get; set; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingCreatorResponse? CreatorResponse { get; set; }
    /// <summary>Changed | Unchanged | Removed | NotComparable | NotPrepared.</summary>
    public string Status { get; set; } = string.Empty;
    public bool FixedButUnchanged { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
}

public class TextDiffEntryDto
{
    public string Type { get; set; } = string.Empty;
    public string? Before { get; set; }
    public string? After { get; set; }
}

public class PublicVersionMetricsDto
{
    public decimal? SafetyScore { get; set; }
    public int WordCount { get; set; }
    public int SentenceCount { get; set; }
    public double AverageSentenceLength { get; set; }
    public decimal? ReadabilityFkgl { get; set; }
    public decimal? ReadabilityFre { get; set; }
}

public class SceneChangeDto
{
    public int SceneIndex { get; set; }
    public string Change { get; set; } = string.Empty;
    public bool TextChanged { get; set; }
    public bool ImageChanged { get; set; }
    public bool AudioChanged { get; set; }
}

public class ArtifactChangeDto
{
    public string? Before { get; set; }
    public string? After { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Change { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
}
