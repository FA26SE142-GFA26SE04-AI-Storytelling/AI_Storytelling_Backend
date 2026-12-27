using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Application.Features.MediaGeneration.Interfaces;

public interface IMediaContextBuilder
{
    string Build(MediaContextBuildRequest request);
}

public interface IStoryBlockParser
{
    IReadOnlyList<StoryTextBlock> Parse(string content);
}

public interface ISceneSegmentationProvider
{
    Task<IReadOnlyList<SceneSelection>> SegmentAsync(SceneSegmentationRequest request, CancellationToken cancellationToken = default);
}

public interface ISceneCoverageValidator
{
    IReadOnlyList<ValidatedScene> ValidateAndAssemble(
        string canonicalContent,
        IReadOnlyList<StoryTextBlock> blocks,
        IReadOnlyList<SceneSelection> selections);
}

public interface ISceneSpecificationBuilder
{
    SceneSpecification Build(int storyVersionId, int storySceneId, int sceneIndex, string sceneText,
        string? visualDescription, ProviderMediaContext mediaContext);
}

public interface IIllustrationBeatPlanner
{
    Task<IReadOnlyList<IllustrationBeatSelection>> PlanAsync(
        IllustrationBeatPlanRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Bản chỉ đạo giọng kể cho một đoạn do đạo diễn AI đề xuất; chỉ mô tả cách kể, chưa được kiểm tra.</summary>
public sealed record NarrationPlan(
    string? Emotion, string? Pace, string? Pauses, IReadOnlyList<string>? Emphasis, string? DialogueTone);

public sealed record NarrationDirectorRequest(string SegmentText, string SceneText, bool IsFirstScene, bool IsLastScene);

/// <summary>Đạo diễn giọng kể (thử nghiệm): đề xuất cách kể một đoạn. Null = không có đề xuất, dùng luật tất định.</summary>
public interface INarrationDirector
{
    Task<NarrationPlan?> DirectAsync(NarrationDirectorRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Phần truyện đưa cho tác giả AI: cảnh hiện tại và các cảnh trước nó (không bao giờ có cảnh sau).</summary>
public sealed record StorytellingSceneBrief(int SceneIndex, string SceneText, IReadOnlyList<string> PriorScenesText, bool HasProactiveCue, string SceneTextBeforeInvite = "",
    IReadOnlyList<string>? ExistingQuestions = null);
public sealed record AuthoredQuestion(IReadOnlyList<string> Phrasings, string Answer);
public sealed record AuthoredCharacter(string Name, IReadOnlyList<string> Aliases, string Intro);
public sealed record AuthoredSceneResponses(string? Invite, string? Recap, string? Explain,
    IReadOnlyList<AuthoredQuestion> Questions, IReadOnlyList<AuthoredCharacter> NewCharacters);

/// <summary>Soạn sẵn lời mời / tóm tắt / giải thích / hỏi–đáp / nhân vật cho một cảnh để người tạo duyệt. Null = không có kết quả, dùng câu mẫu.</summary>
public interface IStorytellingResponseAuthor
{
    Task<AuthoredSceneResponses?> AuthorAsync(StorytellingSceneBrief brief, CancellationToken ct = default);
}

public interface IImageGenerationProvider
{
    Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default);
}

public interface ITtsProvider
{
    /// <summary>Non-secret identity of voice/format settings. Null disables reuse across packages.</summary>
    string? ConfigurationFingerprint => null;
    bool SupportsNarrationDirection => false;
    Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default);
    Task<GeneratedMedia> GenerateAsync(string exactSceneText, string? narrationDirection, CancellationToken cancellationToken = default) =>
        narrationDirection is null
            ? GenerateAsync(exactSceneText, cancellationToken)
            : throw new NotSupportedException("TTS_NARRATION_DIRECTION_UNAVAILABLE");
}

/// <summary>Một chữ nghe được trong audio, kèm mốc bắt đầu/kết thúc (giây).</summary>
public sealed record TimedWord(string Text, double StartSeconds, double EndSeconds);

/// <summary>Nghe lại audio đã tạo và trả mốc từng chữ nghe được. Không đổi văn bản truyện.</summary>
public interface IAudioWordAligner
{
    Task<IReadOnlyList<TimedWord>> RecognizeWordsAsync(byte[] audio, CancellationToken cancellationToken = default);
}

public interface IMediaAlignmentEvaluator
{
    Task<MediaEvaluationResult> EvaluateAsync(
        SceneSpecification specification, GeneratedMedia illustration, CancellationToken cancellationToken = default);
}

public sealed record LocatedObject(double X, double Y, double W, double H, double Confidence);

/// <summary>Không hỏi được Google (lỗi mạng, HTTP, chưa cấu hình): chưa có câu trả lời nên không tính là một lần trượt.</summary>
public sealed class PictureLocatorUnavailableException(string code, Exception? inner = null) : Exception(code, inner);

public interface IPictureObjectLocator
{
    /// <summary>
    /// null khi nhà cung cấp đã trả lời mà không có khung dùng được.
    /// Ném <see cref="PictureLocatorUnavailableException"/> khi không có câu trả lời.
    /// </summary>
    Task<LocatedObject?> LocateAsync(GeneratedMedia picture, string objectLabel, CancellationToken ct = default);
}

public interface IMediaSafetyEvaluator
{
    Task<MediaEvaluationResult> EvaluateAsync(
        SceneSpecification specification, GeneratedMedia illustration, CancellationToken cancellationToken = default);
}

public interface IMediaGenerationService
{
    Task<FindingImageOptionsDto> GetFindingImageOptionsAsync(int userId, int storyId, int findingId, CancellationToken ct = default);
    Task RegenerateIllustrationForFindingAsync(int userId, int storyId, int findingId, FindingImageRegenerationRequest input, CancellationToken ct = default);
    Task<CreatorMediaCommandResult> SelectCreatorMediaAsync(int userId, int storyId, int targetId, bool image,
        CreatorMediaCommand command, CreatorMediaUploadCommand? upload, GeneratedMedia? file, CancellationToken ct = default);
    Task<MediaGenerationProgress> GetProgressAsync(int userId, int storyId, CancellationToken cancellationToken = default);
    Task<StoryMediaPackage> GetPackageAsync(int userId, int storyId, CancellationToken cancellationToken = default);
    /// <summary>Ảnh và âm thanh tương tác lúc nghe của bản hiện tại, kèm link có hạn. Chỉ người tạo truyện xem được.</summary>
    Task<ListeningMediaPreview> GetListeningMediaAsync(int userId, int storyId, CancellationToken cancellationToken = default);
    Task<StoryMediaPackage> GetPublishedCreatorPackageAsync(int storyId, CancellationToken cancellationToken = default);
    Task<MediaGenerationProgress> RetryAsync(int userId, int storyId, CancellationToken cancellationToken = default);
    Task<MediaGenerationProgress> SkipListeningInteractionAsync(int userId, int storyId, int interactionId, CancellationToken cancellationToken = default);
    /// <summary>Giọng đọc thử một phần của bản thảo đang duyệt, cùng giọng với bước tranh và giọng đọc. Không tạo media cho bé.</summary>
    Task<DraftNarrationAudio> GetDraftNarrationAsync(int userId, int storyId, DraftNarrationRequest request, CancellationToken ct = default);
    Task RegenerateIllustrationBeatAsync(int userId, int storyId, int beatId, RegenerateMediaRequest request, CancellationToken cancellationToken = default);
    Task RegenerateSegmentAudioAsync(int userId, int storyId, int segmentId, RegenerateMediaRequest request, CancellationToken cancellationToken = default);
    Task<MediaGenerationProgress> ConfirmAsync(int userId, int storyId, ConfirmMediaPackageRequest request, CancellationToken cancellationToken = default);
    Task<MediaGenerationProgress> KeepCurrentAsync(int userId, int storyId, int candidateAssetId, KeepCurrentMediaRequest request, CancellationToken cancellationToken = default);
}

public interface IMediaReadinessService
{
    Task<MediaReadinessResult> CheckAsync(int storyVersionId, int? expectedSceneCount,
        CancellationToken cancellationToken = default);
}

public interface IMediaGenerationJobProcessor
{
    Task<MediaJobProcessResult> ProcessNextAsync(CancellationToken cancellationToken = default);
    Task<MediaJobProcessResult> ProcessBranchNextAsync(StoryPlatform.Domain.Enums.MediaType type, CancellationToken cancellationToken = default);
    /// <summary>Lúc rảnh: tạo bù một audio câu hướng dẫn cho truyện có media từ trước. True nếu đã làm một câu.</summary>
    Task<bool> BackfillListeningInstructionAudioAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    /// <summary>Lúc rảnh: tạo bù một đoạn giọng đọc (câu hỏi, đáp án, phản hồi) cho câu đố sau truyện. True nếu đã làm một đoạn.</summary>
    Task<bool> BackfillQuizAudioAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    /// <summary>Lúc rảnh: tạo giọng đọc lời nhắn cho bé của một truyện đã sẵn sàng. True nếu đã làm một truyện.</summary>
    Task<bool> BackfillLessonAudioAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    /// <summary>Lúc rảnh: định vị bù khung đồ vật trong tranh cho tương tác Tìm chi tiết / Đúng sai chưa có khung. True nếu đã làm một truyện.</summary>
    Task<bool> BackfillListeningHotspotsAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    /// <summary>Lúc rảnh: nghe lại audio Gemini cũ bằng STT để bù mốc từng chữ (chỉ khi đã bật căn mốc). True nếu đã xử lý một audio.</summary>
    Task<bool> BackfillWordTimingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
}

public interface IMediaGenerationJobFailureFinalizer
{
    Task MarkFailedAsync(int jobId, string expectedConcurrencyToken, string errorCode,
        CancellationToken cancellationToken = default);
}
