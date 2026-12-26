namespace StoryPlatform.Application.Features.MediaGeneration.Models;

public sealed record StoryTextBlock(string BlockId, int StartOffset, int EndOffset, string Text);

public sealed record SceneSelection(int SceneIndex, IReadOnlyList<string> BlockIds, string? Focus = null);

public sealed record IllustrationBeatSelection(int BeatOrder, int StartOffset, int EndOffset, string VisualFocus);

public sealed record IllustrationBeatPlanRequest(string SceneText, string? SceneVisualDescription, ProviderMediaContext MediaContext, int MaxBeats = 3);

public sealed record ValidatedScene(
    int SceneIndex, int TextRangeStart, int TextRangeEnd, string SceneText, string? VisualDescription);

public sealed record MediaContextBuildRequest(
    int StoryVersionId,
    string Title,
    string Content,
    string? Lesson,
    string? OutlineOpening,
    string? OutlineDevelopment,
    string? OutlineEnding,
    string? AcceptedInputJson,
    string? ContextSnapshotJson,
    string? CharacterGuide = null,
    string? StyleGuide = null,
    /// <summary>Ô Nhân vật đã duyệt (tên – mô tả); tên và mô tả của tác giả là chuẩn khi vẽ.</summary>
    IReadOnlyList<string>? AuthorCharacters = null,
    /// <summary>Ô Bối cảnh đã duyệt; nền tranh theo bối cảnh này.</summary>
    string? AuthorSetting = null);

public sealed record SceneSegmentationRequest(
    string StoryContent, IReadOnlyList<StoryTextBlock> Blocks, ProviderMediaContext MediaContext);

public sealed record SceneSpecification(
    int StoryVersionId,
    int StorySceneId,
    int SceneIndex,
    string SceneText,
    string? VisualDescription,
    ProviderMediaContext MediaContext,
    IReadOnlyList<string> MustShow,
    IReadOnlyList<string> MustNotContradict,
    string? PromptFeedback = null,
    string? BeatText = null,
    string? BeatVisualFocus = null,
    bool IsCharacterPortrait = false,
    // Ảnh thẻ nhỏ của tương tác (gồm cả chân dung), không phải tranh truyện.
    bool IsListeningImage = false)
{
    /// <summary>Các ảnh cần vẽ chung trên một tấm lưới vuông (4 hoặc 9 ô). Null là vẽ một ảnh như bình thường.</summary>
    public IReadOnlyList<SceneSpecification>? Panels { get; init; }

    /// <summary>Không gom vào tấm chung; dùng cho lượt cuối vì lượt đó không còn được kiểm tra khớp nội dung.</summary>
    public bool DrawAlone { get; init; }

    /// <summary>
    /// Returns a new SceneSpecification with prompt feedback appended for failure-aware regeneration.
    /// Pass null to indicate first attempt (no feedback).
    /// </summary>
    public SceneSpecification WithFeedback(string? feedback) =>
        new(StoryVersionId, StorySceneId, SceneIndex, SceneText, VisualDescription,
            MediaContext, MustShow, MustNotContradict, feedback, BeatText, BeatVisualFocus, IsCharacterPortrait, IsListeningImage);

    public SceneSpecification ForBeat(string beatText, string visualFocus) =>
        new(StoryVersionId, StorySceneId, SceneIndex, SceneText, VisualDescription,
            MediaContext, new[] { visualFocus }, MustNotContradict, null, beatText, visualFocus);

    // Ảnh lựa chọn Đoán tranh dùng bối cảnh scene và mô tả hình của option.
    public SceneSpecification ForListeningOption(string imageDescription) =>
        new(StoryVersionId, StorySceneId, SceneIndex, SceneText, VisualDescription,
            MediaContext, new[] { imageDescription }, MustNotContradict, null, imageDescription, imageDescription, IsListeningImage: true);

    // Ảnh đáp án là một nhân vật (Ai đã nói, Sơ đồ quan hệ, Chữ cái): chỉ vẽ đúng nhân vật đó, không dùng nội dung cảnh
    // để ảnh không lẫn nhân vật khác; ngoại hình và phong cách vẫn theo MediaContext của truyện.
    public SceneSpecification ForCharacterPortrait(string imageDescription) =>
        new(StoryVersionId, StorySceneId, SceneIndex, imageDescription, null,
            MediaContext, new[] { imageDescription }, MustNotContradict, null, null, null, IsCharacterPortrait: true, IsListeningImage: true);
}

public static class GeneratedImageMetadata
{
    /// <summary>Ảnh có khóa này phải được kiểm tra khớp nội dung dù loại ảnh đó bình thường chỉ kiểm tra an toàn.</summary>
    public const string MatchCheck = "matchCheck";
}

public enum MediaEvaluationDecision { Pass = 1, Fail = 2, Uncertain = 3 }

public sealed record MediaEvaluationResult(MediaEvaluationDecision Decision, string? Reason = null)
{
    public bool Passed => Decision == MediaEvaluationDecision.Pass;
}

public sealed record MediaGenerationProgress(
    int StoryId,
    int? ApprovedStoryVersionId,
    string StoryStatus,
    string JobStatus,
    int SceneCount,
    int ReadyIllustrations,
    int ReadyAudio,
    bool IsReady,
    string? ErrorCode,
    int RequiredIllustrations = 0,
    IReadOnlyList<int>? MissingIllustrationBeatIds = null,
    IReadOnlyList<int>? MissingAudioSegmentIds = null,
    IReadOnlyList<int>? ManualReviewAssetIds = null,
    IReadOnlyList<int>? ScenesWithoutValidBeats = null)
{
    public MediaBranchProgress Images { get; init; } = new("Preparing", 0, 0, null, null);
    public MediaBranchProgress Audio { get; init; } = new("Preparing", 0, 0, null, null);
    public int PackageRevision { get; init; }
    public bool IsGenerated { get; init; }
    public bool IsAwaitingConfirmation { get; init; }
    public bool IsConfirmed { get; init; }
    public int? ConfirmedByUserId { get; init; }
    public DateTime? ConfirmedAt { get; init; }
    public IReadOnlyList<MediaGenerationIssue> Issues { get; init; } = [];
    public IReadOnlyList<ListeningMediaIssue> ListeningIssues { get; init; } = [];
    /// <summary>Ảnh và âm thanh của tương tác lúc nghe; không nằm trong số tranh / giọng đọc của truyện nhưng gói vẫn phải chờ.</summary>
    public ListeningMediaProgress Listening { get; init; } = new(0, 0, 0, 0);
    /// <summary>Tuổi còn thiếu bộ tương tác nghe riêng; gói media không thể hoàn tất cho tới khi có đủ.</summary>
    public IReadOnlyList<int> MissingListeningAges { get; init; } = [];
    public string? FailureMessage { get; init; }
    public string MediaMode { get; init; } = "auto";
    public string NarrationMode { get; init; } = "standard";
    /// <summary>Số ảnh / số lần audio đã sinh lại và giới hạn của truyện; frontend khoá nút khi Remaining = 0.</summary>
    public StoryPlatform.Application.Features.PlanBenefits.DTOs.RegenerationCounterDto? ImageRegeneration { get; init; }
    public StoryPlatform.Application.Features.PlanBenefits.DTOs.RegenerationCounterDto? AudioRegeneration { get; init; }
    public bool IsAwaitingSelection { get; init; }
    public bool StorytellingAvailable { get; init; }
}

/// <summary>Current package diagnostics only; no provider response, prompt or storage URL.</summary>
public sealed record MediaGenerationIssue(int SceneId, int SceneIndex, int AssetId, string Type,
    int TargetId, int ItemNumber, string Status, string ErrorCode, int AttemptCount, DateTime? NextRetryAt);

public sealed record ListeningMediaIssue(int InteractionId, string InteractionType, int? SceneIndex,
    int AssetId, int? OptionId, string? AudioPartKey, string Status, string ErrorCode, string Message)
{
    /// <summary>Người tạo bỏ được tương tác này để hoàn tất gói (mỗi tuổi phải còn ít nhất một tương tác).</summary>
    public bool CanSkip { get; init; }
}

public sealed record ListeningMediaProgress(int RequiredImages, int ReadyImages, int RequiredAudio, int ReadyAudio);

/// <summary>Ảnh và âm thanh của các tương tác lúc nghe, để người tạo xem và nghe thử trước khi xác nhận gói.</summary>
public sealed record ListeningMediaPreview(int StoryId, int StoryVersionId, IReadOnlyList<ListeningMediaItem> Items);

public sealed record ListeningMediaItem(int InteractionId, string Type, int? TargetAge, int? SceneIndex, string? Prompt,
    IReadOnlyList<ListeningImageItem> Images, IReadOnlyList<ListeningAudioItem> Audio);

public sealed record ListeningImageItem(int OptionId, string Text, string Status, string? Url);

/// <param name="Text">Câu được đọc trong đoạn âm thanh.</param>
public sealed record ListeningAudioItem(int? OptionId, string PartKey, string Text, string Status, string? Url);

public sealed record MediaReadinessResult(
    bool IsReady,
    int SceneCount,
    int RequiredIllustrations,
    int ReadyIllustrations,
    int ReadyAudio,
    IReadOnlyList<int> ScenesWithoutValidBeats,
    IReadOnlyList<int> MissingIllustrationBeatIds,
    IReadOnlyList<int> MissingAudioSegmentIds,
    IReadOnlyList<int> ManualReviewAssetIds)
{
    public IReadOnlyList<string> MissingListeningMedia { get; init; } = [];
}

public sealed record IllustrationBeatMediaItem(
    int BeatId, int BeatOrder, int StartOffset, int EndOffset, string VisualFocus,
    int? AssetId, string Status, string? Url)
{ public string Source { get; init; } = "AiGenerated"; }

public sealed record SceneMediaItem(int SceneId, int SceneIndex, IReadOnlyList<IllustrationBeatMediaItem> Illustrations)
{
    public string Text { get; init; } = string.Empty;
    public IReadOnlyList<AudioMediaItem> Audio { get; init; } = [];
}

public sealed record AudioMediaItem(int SegmentId, int SegmentOrder, string Text, int? AssetId,
    string Status, string? Url, string? WordTimings)
{
    public string Source { get; init; } = "AiGenerated";
    public bool CanPreviewNarration { get; init; }
    public bool IsNarrationPreview { get; init; }
    public string? NarrationDirectionSource { get; init; }
}

public sealed record VocabularyAudioMediaItem(int VocabularyId, string Term, int? AssetId, string Status, string? Url);

public sealed record StoryMediaPackage(int StoryId, int StoryVersionId, IReadOnlyList<SceneMediaItem> Scenes)
{
    public string MediaMode { get; init; } = "auto";
    public string NarrationMode { get; init; } = "standard";
    public bool IsAwaitingSelection { get; init; }
    public IReadOnlyList<MediaReplacementItem> Replacements { get; init; } = [];
    public IReadOnlyList<VocabularyAudioMediaItem> Vocabulary { get; init; } = [];
    public bool CanPrepareStorytelling { get; init; }
    public bool IsReady { get; init; }
    public int PackageRevision { get; init; }
    public bool IsGenerated { get; init; }
    public bool IsAwaitingConfirmation { get; init; }
    public bool IsConfirmed { get; init; }
    public int? ConfirmedByUserId { get; init; }
    public DateTime? ConfirmedAt { get; init; }
}

public sealed record MediaJobProcessResult(
    bool JobFound,
    bool Success,
    bool IsPermanentFailure,
    string? ErrorCode = null)
{
    public DateTime? NextPollAtUtc { get; init; }
    public static MediaJobProcessResult NoJob { get; } = new(false, true, false);
    public static MediaJobProcessResult Completed { get; } = new(true, true, false);
    public static MediaJobProcessResult Failed(bool permanent, string errorCode) =>
        new(true, false, permanent, errorCode);
}

public sealed record ConfirmMediaPackageRequest(
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int StoryVersionId,
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int PackageRevision);

public sealed record FindingImageOptionsDto(
    bool Eligible, string? BlockedReason, int AttemptsUsed, int AttemptsMax,
    int? StoryVersionId, int? PackageRevision, bool? Confirmed, IReadOnlyList<FindingImageOptionItem> Items);

public sealed record FindingImageOptionItem(int BeatId, int BeatOrder, string VisualFocus, int AssetId);

public sealed record FindingImageRegenerationRequest(
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int BeatId,
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int StoryVersionId,
    [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)] int PackageRevision,
    [System.ComponentModel.DataAnnotations.Required] bool? ExpectedConfirmed,
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.StringLength(100)] string OperationId = "");

/// <summary>Một phần của bản thảo để nghe thử khi duyệt: 0 là tiêu đề, 1..n là từng đoạn văn, n + 1 là bài học cho bé.</summary>
public sealed record DraftNarrationRequest(
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int StoryVersionId,
    [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)] int PartIndex);

/// <summary><c>WordTimings</c>: JSON mốc từng chữ <c>[{word,start,end}]</c> tính bằng giây; null nếu chưa căn được.</summary>
public sealed record DraftNarrationAudio(int StoryVersionId, int PartIndex, string AudioUrl, string? WordTimings = null);

public sealed record RegenerateMediaRequest(
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int StoryVersionId,
    [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)] int PackageRevision,
    [System.ComponentModel.DataAnnotations.Required] bool? ExpectedConfirmed,
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.StringLength(100)] string OperationId = "",
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool NarrationPreview = false);

public sealed record KeepCurrentMediaRequest(
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.StringLength(100)] string OperationId,
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int StoryVersionId,
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int PackageRevision);

public sealed record MediaBranchProgress(string Status, int RequiredCount, int ReadyCount, string? ErrorCode, DateTime? NextRetryAt)
{
    public int QueuedCount { get; init; }
    public int RunningCount { get; init; }
    public int FailedCount { get; init; }
    /// <summary>Số ảnh đang chờ vì nhà cung cấp quá tải, chờ từ lúc nào và lúc nào thì thôi tự thử.</summary>
    public int WaitingCount { get; init; }
    public DateTime? WaitingSince { get; init; }
    public DateTime? StopsWaitingAt { get; init; }
}
public sealed record MediaReplacementItem(int CandidateAssetId, int PreviousAssetId, string Type, int TargetId, string Status);
