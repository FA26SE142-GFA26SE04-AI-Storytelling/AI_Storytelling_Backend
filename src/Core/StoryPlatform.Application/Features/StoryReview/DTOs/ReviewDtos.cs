using System.Text.Json;
using System.Text.Json.Serialization;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Domain.Enums;
namespace StoryPlatform.Application.Features.StoryReview.DTOs;

#region Review Package

public sealed record ReviewPackageDto
{
    public string? AssistanceRevisionToken { get; init; }
    public int StoryId { get; init; }
    public string OutputMode { get; init; } = "learning";
    public int StoryVersionId { get; init; }
    public string StoryStatus { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string Lesson { get; init; } = string.Empty;
    /// <summary>Lời nhắn bé nghe sau khi đọc xong; null khi truyện không có phần này.</summary>
    public string? LessonMessage { get; init; }
    public string ReadabilityAlgorithm { get; init; } = string.Empty;
    public decimal? ReadabilityFkgl { get; init; }
    public decimal? ReadabilityFre { get; init; }

    // Artifact statuses
    public ArtifactStatusDto Vocabulary { get; init; } = new();
    public ArtifactStatusDto Quiz { get; init; } = new();
    public ArtifactStatusDto Listening { get; init; } = new();

    // Permissions
    public bool CanEdit { get; init; }
    public bool CanApprove { get; init; }
    public bool CanConfirmContent { get; init; }
    public bool CanReject { get; init; }
}

public sealed record ArtifactStatusDto
{
    public string State { get; init; } = "pending";
    public int ItemCount { get; init; }
}

#endregion

#region Story Review

public sealed record StorySafetyWarningDto
{
    public string Category { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int? StartOffset { get; init; }
    public int? EndOffset { get; init; }
}

public sealed record StoryReviewDto
{
    public int StoryId { get; init; }
    public string OutputMode { get; init; } = "learning";
    public int VersionId { get; init; }
    public string Title { get; init; } = string.Empty;
    /// <summary>Mô tả ngắn hiện ở thư viện; lưu ở truyện, không theo phiên bản.</summary>
    public string? Description { get; init; }
    public string Content { get; init; } = string.Empty;
    public string Lesson { get; init; } = string.Empty;
    /// <summary>Lời nhắn bé nghe sau khi đọc xong; null khi truyện không có phần này.</summary>
    public string? LessonMessage { get; init; }
    public string ReadabilityAlgorithm { get; init; } = string.Empty;
    public decimal? ReadabilityFkgl { get; init; }
    public decimal? ReadabilityFre { get; init; }
    public IReadOnlyList<StorySafetyWarningDto> SafetyWarnings { get; init; } = [];
}

public sealed record UpdateStoryRequestDto
{
    public StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceReference[]? AssistanceReferences { get; init; }
    public int VersionId { get; init; }
    public string Title { get; init; } = string.Empty;
    /// <summary>Bỏ trống trường (null) thì giữ mô tả đang có.</summary>
    public string? Description { get; init; }
    public string Content { get; init; } = string.Empty;
    public string Lesson { get; init; } = string.Empty;
    /// <summary>Bỏ trống trường (null) thì giữ lời nhắn đang có.</summary>
    public string? LessonMessage { get; init; }
}

public sealed record PartialEditRequestDto
{
    public int VersionId { get; init; }
    public TextSelectionDto Selection { get; init; } = new();
    public string Instruction { get; init; } = string.Empty;
}

public sealed record TextSelectionDto
{
    public int Start { get; init; }
    public int EndExclusive { get; init; }
    public string Text { get; init; } = string.Empty;
}

#endregion

#region Vocabulary Review

public sealed record VocabularyReviewDto
{
    /// <summary>Số lần sinh lại bằng AI đã dùng và còn lại của truyện.</summary>
    public RegenerationCounterDto? Regeneration { get; init; }
    public int StoryId { get; init; }
    public int VersionId { get; init; }
    public List<VocabularyItemDto> Items { get; init; } = new();
}

public sealed record VocabularyItemDto
{
    public string? SourceQuote { get; init; }
    public string? Example { get; init; }
    public int? SourceStart { get; init; }
    public int? SourceEnd { get; init; }
    public int? Id { get; init; }
    public string Term { get; init; } = string.Empty;
    public string Definition { get; init; } = string.Empty;
    /// <summary>Chỉ đọc: đoạn truyện liên quan đã bị sửa, người duyệt cần xem lại mục này.</summary>
    public bool NeedsReview { get; init; }
    /// <summary>Chỉ dùng khi lưu: người duyệt xác nhận mục "cần xem lại" này vẫn đúng.</summary>
    public bool Reviewed { get; init; }
}

/// <summary>Nghĩa tham khảo cho một từ; người soạn chọn rồi sửa, hệ thống không tự lưu.</summary>
public sealed class VocabularySuggestionsDto
{
    /// <summary>false khi từ điển đang không trả lời; khác với tra được nhưng không có từ này.</summary>
    public bool DictionaryAvailable { get; init; }
    public IReadOnlyList<string> Dictionary { get; init; } = [];
    /// <summary>Trang của từ trong từ điển, để ghi nguồn.</summary>
    public string? DictionaryUrl { get; init; }
    public IReadOnlyList<PastMeaningDto> Stories { get; init; } = [];
}

/// <summary>Nghĩa đã được duyệt ở một truyện khác.</summary>
public sealed record PastMeaningDto(string Definition, string StoryTitle);

public sealed record UpdateVocabularyRequestDto
{
    public int VersionId { get; init; }
    public List<VocabularyItemDto> Items { get; init; } = new();
}

#endregion

#region Quiz Review

public sealed record QuizReviewDto
{
    /// <summary>Số lần sinh lại bằng AI đã dùng và còn lại của truyện; null ở bản xem trước công khai.</summary>
    public RegenerationCounterDto? Regeneration { get; init; }
    public int StoryId { get; init; }
    public int VersionId { get; init; }
    public List<QuizItemDto> Items { get; init; } = new();
}

public sealed record QuizItemDto
{
    /// <summary>Chỉ đọc: đoạn truyện liên quan đã bị sửa, người duyệt cần xem lại mục này.</summary>
    public bool NeedsReview { get; init; }
    /// <summary>Chỉ dùng khi lưu: người duyệt xác nhận mục "cần xem lại" này vẫn đúng.</summary>
    public bool Reviewed { get; init; }
    public string? SourceQuote { get; init; }
    public string? Explanation { get; init; }
    public string? Hint { get; init; }
    public string? LearningGoal { get; init; }
    public List<string>? OptionFeedback { get; init; }
    public int? SourceStart { get; init; }
    public int? SourceEnd { get; init; }
    public int? Id { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Question { get; init; } = string.Empty;
    public string? CorrectAnswer { get; init; }
    public List<string>? Choices { get; init; }
}

public sealed record UpdateQuizRequestDto
{
    public int VersionId { get; init; }
    public List<QuizItemDto> Items { get; init; } = new();
}

#endregion

#region Validation

public sealed record ValidationResultDto
{
    public bool CanApprove { get; init; }
    public bool CanConfirmContent { get; init; }
    public List<ValidationCheckDto> Checks { get; init; } = new();
    public List<string> Issues { get; init; } = new();
}

public sealed record ValidationCheckDto
{
    public string Name { get; init; } = string.Empty;
    public bool Passed { get; init; }
    public string? Message { get; init; }
}

#endregion

#region Listening Review

/// <summary>Số lần sinh lại của một loại tương tác nghe ở một tuổi.</summary>
public sealed record ListeningRegenerationDto(string Type, int TargetAge, int Used, int Limit, int Remaining);

public sealed record ListeningReviewDto
{
    /// <summary>Bộ đếm sinh lại của từng loại trong kế hoạch; null ở bản xem trước công khai.</summary>
    public IReadOnlyList<ListeningRegenerationDto>? Regenerations { get; init; }
    public string? ShortfallReason { get; init; }
    public int StoryId { get; init; }
    public int VersionId { get; init; }
    /// <summary>false = truyện không có tương tác (1 đoạn, ReadingMediaOnly hoặc không do AI sinh).</summary>
    public bool Required { get; init; }
    public bool Reviewed { get; init; }
    public IReadOnlyList<ListeningPlanItemDto> Plan { get; init; } = [];
    public IReadOnlyList<ListeningInteractionReviewDto> Items { get; init; } = [];
    public IReadOnlyList<ListeningAgeSetReviewDto> AgeSets { get; init; } = [];
    public IReadOnlyList<ListeningIssueDto> Issues { get; init; } = [];
    /// <summary>Loại người duyệt đang bỏ: bé không gặp, truyện vẫn duyệt được, khôi phục lại được. Rỗng ở bản xem trước công khai.</summary>
    public IReadOnlyList<ListeningSkippedDto> Skipped { get; init; } = [];
}

/// <summary>HasContent = false: lúc bỏ loại này chưa có nội dung, khôi phục xong vẫn phải tạo.</summary>
public sealed record ListeningSkippedDto(int TargetAge, string Type, bool HasContent, bool BySystem = false);

public sealed record ListeningSkipRequestDto
{
    public int VersionId { get; init; }
    public int TargetAge { get; init; }
}

/// <summary>Xem trước tương tác lúc nghe + câu đố của truyện Creator đã công khai; null = truyện không có phần đó.</summary>
public sealed record CommunityLearningPreviewDto
{
    public int StoryId { get; init; }
    public int VersionId { get; init; }
    public ListeningReviewDto? Listening { get; init; }
    public QuizReviewDto? Quiz { get; init; }
}

public sealed record ListeningPlanItemDto
{
    public int? TargetAge { get; init; }
    public string Type { get; init; } = string.Empty;
    public int Count { get; init; }
    public IReadOnlyList<IReadOnlyList<string>> Zones { get; init; } = [];
}

public sealed record ListeningInteractionReviewDto
{
    public int Id { get; init; }
    public int? TargetAge { get; init; }
    public int? BlankIndex { get; init; }
    public string Type { get; init; } = string.Empty;
    public string AnchorBlockId { get; init; } = string.Empty;
    public int AnchorOffset { get; init; }
    /// <summary>Chỉ số cảnh (StoryScene.SceneIndex) chứa tương tác; null khi chưa gắn cảnh.</summary>
    public int? SceneIndex { get; init; }
    public string? Kind { get; init; }
    public string? Prompt { get; init; }
    public string? TargetLabel { get; init; }
    public HotspotBox? Hotspot { get; init; }
    public bool HasValidHotspot { get; init; }
    public IReadOnlyList<IReadOnlyList<int>>? AcceptedOrders { get; init; }
    public IReadOnlyList<RelationEdge>? Relations { get; init; }
    public JsonElement? Layout { get; init; }
    public string? SourceQuote { get; init; }
    public string? CharacterName { get; init; }
    public string? HiddenWord { get; init; }
    public string? Hint { get; init; }
    public string? RevealBlockId { get; init; }
    public string? Explanation { get; init; }
    public string? MatchFeedback { get; init; }
    public string? NoMatchFeedback { get; init; }
    public string? WaitFeedback { get; init; }
    public bool IsStale { get; init; }
    public IReadOnlyList<ListeningOptionReviewDto> Options { get; init; } = [];
}

public sealed record ListeningAgeSetReviewDto(int TargetAge, IReadOnlyList<ListeningInteractionReviewDto> Items);

public sealed record ListeningOptionReviewDto
{
    public int Id { get; init; }
    public int SortOrder { get; init; }
    public string Text { get; init; } = string.Empty;
    public string? Feedback { get; init; }
    public string? Counterpoint { get; init; }
    public bool IsMatch { get; init; }
    public int? CorrectOrder { get; init; }
    public string? BlockId { get; init; }
    public string? SourceQuote { get; init; }
    public string? ImageDescription { get; init; }
    public ListeningOptionRole Role { get; init; }
    /// <summary>Đọc luân phiên: người nói lượt này.</summary>
    public string? Speaker { get; init; }
    /// <summary>Bong bóng suy nghĩ: cảm xúc của bong bóng.</summary>
    public string? Emotion { get; init; }
}

public sealed record ListeningIssueDto
{
    public string Code { get; init; } = string.Empty;
    public string? Type { get; init; }
    public int? ItemIndex { get; init; }
    public string? Field { get; init; }
    /// <summary>Lý do bằng tiếng Việt để hiện cho người duyệt.</summary>
    public string? Message { get; init; }
}

/// <summary>Chỉ sửa chữ (spec 6.1). null = giữ nguyên. Trường không được sửa rơi vào ExtensionData và bị trả FIELD_NOT_EDITABLE.</summary>
public sealed record UpdateListeningInteractionRequestDto
{
    public int VersionId { get; init; }
    public int? BlankIndex { get; init; }
    public string? CharacterName { get; init; }
    public string? SourceQuote { get; init; }
    public string? Prompt { get; init; }
    public string? TargetLabel { get; init; }
    public IReadOnlyList<IReadOnlyList<int>>? AcceptedOrders { get; init; }
    public IReadOnlyList<RelationEdge>? Relations { get; init; }
    public JsonElement? Layout { get; init; }
    public string? HiddenWord { get; init; }
    public string? Hint { get; init; }
    public string? Explanation { get; init; }
    public string? MatchFeedback { get; init; }
    public string? NoMatchFeedback { get; init; }
    public string? WaitFeedback { get; init; }
    public IReadOnlyList<UpdateListeningOptionDto>? Options { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record UpdateListeningOptionDto
{
    public int? CorrectOrder { get; init; }
    public int Id { get; init; }
    public string? ImageDescription { get; init; }
    public ListeningOptionRole? Role { get; init; }
    public bool? IsMatch { get; init; }
    public string? Text { get; init; }
    public string? Feedback { get; init; }
    public string? Counterpoint { get; init; }
    public string? Speaker { get; init; }
    public string? Emotion { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

#endregion

#region Approval

public sealed record ConfirmStoryPackageRequestDto
{
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)]
    public int VersionId { get; init; }
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.StringLength(90, MinimumLength = 8)]
    public string OperationId { get; init; } = string.Empty;
    public string? NarrationMode { get; init; }
}

public sealed record ConfirmStoryPackageResponseDto(int StoryId, int VersionId, string Status, DateTime ConfirmedAt);

public sealed record ConfirmCreatorContentRequestDto
{
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)]
    public int VersionId { get; init; }
    public string? NarrationMode { get; init; }
}

public sealed record ConfirmCreatorContentResponseDto
{
    public int StoryId { get; init; }
    public int VersionId { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTime ConfirmedAt { get; init; }
}

public sealed record ApproveResponseDto
{
    public bool Success { get; init; }
    public int StoryId { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTime ApprovedAt { get; init; }
}

public sealed record RejectStoryRequestDto
{
    public string? Reason { get; init; }
}

public sealed record RejectStoryResponseDto
{
    public bool Success { get; init; }
    public int StoryId { get; init; }
    public string Status { get; init; } = string.Empty;
}

#endregion

#region AI Proposal

public sealed record AIProposalDto
{
    public string ProposalId { get; init; } = string.Empty;
    public int RequestedByUserId { get; init; }
    public int StoryId { get; init; }
    public int StoryVersionId { get; init; }
    public string ArtifactType { get; init; } = string.Empty;
    public string OperationType { get; init; } = string.Empty;
    public object? OriginalContent { get; init; }
    public object? SuggestedContent { get; init; }
    public string Status { get; init; } = "pending";
    public DateTime CreatedAt { get; init; }
    public DateTime ExpiresAt { get; init; }
}

public sealed record CreateProposalResponseDto
{
    public string ProposalId { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed record ApplyDiscardResponseDto
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

#endregion

#region Learning Artifacts Generation

public sealed record GenerateArtifactsRequestDto
{
    /// <summary>Only regenerate this built age set; null regenerates all built ages in the story band.</summary>
    public int? TargetAge { get; init; }
    public int? StoryVersionId { get; init; }
    public bool IncludeVocabulary { get; init; } = true;
    public bool IncludeQuiz { get; init; } = true;
    public bool IncludeListening { get; init; } = true;
    /// <summary>Chỉ tạo một loại tương tác nghe còn thiếu hoặc lỗi; gọi lại tới khi <see cref="ArtifactGenerationResultDto.ListeningRemaining"/> = 0.</summary>
    public bool MissingListeningOnly { get; init; }
    /// <summary>
    /// Chỉ dùng với <see cref="MissingListeningOnly"/>: các loại bỏ qua trong lần này. Có gửi (kể cả rỗng) thì loại AI làm không đạt
    /// được trả ở <see cref="ArtifactGenerationResultDto.ListeningFailed"/> thay vì lỗi 409, để người gọi làm tiếp loại sau.
    /// </summary>
    public IReadOnlyList<ListeningTypeRefDto>? SkipListening { get; init; }
}

/// <summary>Một loại tương tác nghe trong bộ của một tuổi.</summary>
public sealed record ListeningTypeRefDto
{
    public string Type { get; init; } = string.Empty;
    public int TargetAge { get; init; }
}

/// <summary>Loại tương tác nghe AI chưa làm đạt yêu cầu; không có gì được lưu cho loại này.</summary>
public sealed record ListeningFailedTypeDto
{
    public string Type { get; init; } = string.Empty;
    public int TargetAge { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed record ArtifactGenerationResultDto
{
    public int StoryId { get; init; }
    public int StoryVersionId { get; init; }
    public int VocabularyCount { get; init; }
    public int QuizCount { get; init; }
    public int ListeningCount { get; init; }
    /// <summary>Số loại tương tác nghe (theo từng tuổi) còn thiếu hoặc lỗi; null khi không dùng <see cref="GenerateArtifactsRequestDto.MissingListeningOnly"/>.</summary>
    /// <remarks>Khi có <see cref="GenerateArtifactsRequestDto.SkipListening"/>: không tính loại bị bỏ qua và loại vừa hỏng.</remarks>
    public int? ListeningRemaining { get; init; }
    public ListeningFailedTypeDto? ListeningFailed { get; init; }
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

#endregion
