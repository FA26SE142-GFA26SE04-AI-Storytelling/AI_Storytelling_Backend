using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Cờ bật hội thoại cùng người kể trong phiên đọc của trẻ. Mặc định tắt; chỉ bật ở môi trường thử nghiệm
/// (AI__StorytellingConversation__Enabled=true) cho tới khi Gate 0 được nghiệm thu.
/// </summary>
public sealed class StorytellingConversationOptions
{
    public const string SectionName = "AI:StorytellingConversation";
    public const string DisabledMessage = "Tính năng trò chuyện cùng người kể chưa được bật.";

    /// <summary>Màn đọc nhận mã này thì ẩn Tale và kể tiếp, không báo lỗi cho bé.</summary>
    public const string DisabledCode = "STORYTELLING_UNAVAILABLE";

    public static ForbiddenException Disabled() => new(DisabledMessage, DisabledCode);

    public bool Enabled { get; set; }

    /// <summary>
    /// AI là chính: mọi câu hỏi về truyện do AI hiểu và trả lời trước, truyện không cần gói hội thoại soạn sẵn. Hệ thống tự đặt
    /// khi AI trực tiếp được phép chạy (<c>LiveGenerativeAiEnabled</c>), không đọc từ cấu hình để không bật nhầm ở bản cho trẻ em.
    /// </summary>
    public bool AiFirst { get; set; }

    /// <summary>
    /// Gói dùng cho phiên đọc. Gói gia đình chỉ có hội thoại khi phụ huynh đã chọn giọng đọc và hội thoại.
    /// Ưu tiên bản đã xác nhận được gói gia đình ghi nhận; AI trực tiếp có thể dùng bản 0 không có câu soạn sẵn.
    /// </summary>
    public StorytellingPackageState? PackageFor(
        StorytellingPackageState? approved, ParentStoryPackage? familyPackage, int storyId, int storyVersionId)
    {
        if (familyPackage is not null &&
            ParentStoryPackageService.Components(familyPackage) is not { Narration: true, Conversation: true })
            return null;

        if (approved is not null && ChildListeningCatalog.ManifestOf(familyPackage)?.AllowsConversation(approved.PackageRevision) != false)
            return approved;

        return AiFirst
            ? new StorytellingPackageState(StorytellingAudioCatalog.SchemaVersion, storyId, storyVersionId,
                PackageRevision: 0, IsConfirmed: false, ConfirmedByUserId: null, ConfirmedAt: null, Items: [], Facts: [])
            : null;
    }

    /// <summary>Tiếng gọi màn đọc bảo bé nói ở chế độ rảnh tay; máy chủ chọn theo bộ nghe đang dùng.</summary>
    public string WakePhrase { get; set; } = StorytellingWakeWord.NamePhrase;

    /// <summary>Tổng ngân sách thời gian (ms) cho một lượt hỏi đáp căn cứ dữ kiện (STT + Gemini + kiểm tra + TTS).</summary>
    public int GroundedTurnTimeoutMs { get; set; } = 17500;

    /// <summary>Giới hạn thời gian (ms) cho bước Gemini soạn lời đáp căn cứ.</summary>
    public int GroundedComposeTimeoutMs { get; set; } = 5000;

    /// <summary>Giới hạn thời gian (ms) cho bước verifier kiểm tra độc lập.</summary>
    public int GroundedVerifyTimeoutMs { get; set; } = 3500;

    /// <summary>Giới hạn thời gian (ms) cho bước tổng hợp TTS câu trả lời đã duyệt.</summary>
    public int GroundedTtsTimeoutMs { get; set; } = 13000;
}

public static class StorytellingInitiators
{
    public const string Child = "CHILD";
    public const string Storyteller = "STORYTELLER";

    public static bool IsValid(string? value) =>
        string.Equals(value, Child, StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, Storyteller, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string value) =>
        string.Equals(value, Storyteller, StringComparison.OrdinalIgnoreCase) ? Storyteller : Child;
}

public static class StorytellingIntents
{
    public const string Repeat = "REPEAT";
    public const string SlowDown = "SLOW_DOWN";
    public const string SpeedUp = "SPEED_UP";
    public const string Pause = "PAUSE";
    public const string Resume = "RESUME";
    public const string Stop = "STOP";

    public const string Explain = "EXPLAIN";
    public const string Recap = "RECAP";
    public const string WordMeaning = "WORD_MEANING";
    public const string CharacterInfo = "CHARACTER_INFO";

    public const string Agree = "AGREE";
    public const string Decline = "DECLINE";
    public const string Afraid = "AFRAID";
    public const string Participate = "PARTICIPATE";
    public const string Skip = "SKIP";

    public const string FutureSpoiler = "FUTURE_SPOILER";
    public const string Unknown = "UNKNOWN";
    /// <summary>Người kể đã nghe bé gọi tên và đang chờ câu hỏi; không phải ý định bé chọn được.</summary>
    public const string Listen = "LISTEN";
    /// <summary>Câu đáp định sẵn (<see cref="StorytellingFixedReplies"/>): an toàn, nhu cầu, cảm xúc, chào hỏi, ngoài truyện.</summary>
    public const string FixedReply = "FIXED_REPLY";
    /// <summary>Hỏi một đoạn kể gì: "nội dung đoạn 3 là gì".</summary>
    public const string SectionContent = "SECTION_CONTENT";
    public const string StoryContent = "STORY_CONTENT";
    public const string StoryTitle = "STORY_TITLE";
    public const string StoryProgress = "STORY_PROGRESS";
    public const string StoryCharacters = "STORY_CHARACTERS";

    private static readonly IReadOnlyDictionary<string, string> ClientSelectable =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Repeat] = Repeat,
            [SlowDown] = SlowDown,
            [SpeedUp] = SpeedUp,
            [Pause] = Pause,
            [Resume] = Resume,
            [Stop] = Stop,
            [Explain] = Explain,
            [Recap] = Recap,
            [WordMeaning] = WordMeaning,
            [CharacterInfo] = CharacterInfo,
            [Agree] = Agree,
            [Decline] = Decline,
            [Afraid] = Afraid,
            [Participate] = Participate,
            [Skip] = Skip
        };

    public static bool TryNormalizeClientIntent(string? value, out string normalized)
    {
        if (!string.IsNullOrWhiteSpace(value) && ClientSelectable.TryGetValue(value.Trim(), out var match))
        {
            normalized = match;
            return true;
        }

        normalized = Unknown;
        return false;
    }

    public static bool IsClientSelectable(string? value) => TryNormalizeClientIntent(value, out _);
}

public static class StorytellingActions
{
    public const string PlayApprovedResponse = "PLAY_APPROVED_RESPONSE";
    public const string ReplaySegment = "REPLAY_SEGMENT";
    public const string SetPlaybackRate = "SET_PLAYBACK_RATE";
    public const string Pause = "PAUSE";
    public const string Resume = "RESUME";
    public const string Stop = "STOP";
    public const string Continue = "CONTINUE";
    public const string Fallback = "FALLBACK";
}

/// <summary>Sở thích kể chuyện lâu dài của bé (EP-07).</summary>
public sealed record StorytellingPreferencesDto(double? PlaybackRate, bool ConversationMuted);

/// <summary>Trường null = giữ nguyên.</summary>
public sealed class UpdateStorytellingPreferencesRequestDto
{
    public double? PlaybackRate { get; set; }
    public bool? ConversationMuted { get; set; }
}

public sealed class StorytellingInteractRequestDto
{
    public string ClientEventId { get; set; } = string.Empty;
    public string TurnId { get; set; } = string.Empty;
    public string Initiator { get; set; } = StorytellingInitiators.Child;
    public string? CueId { get; set; }
    public int? PackageRevision { get; set; }
    public string? Intent { get; set; }
    public string? TargetText { get; set; }
    public int SceneId { get; set; }
    public int SegmentId { get; set; }
    public int PlaybackTimeMs { get; set; }
    /// <summary>Phần chữ của đoạn đang kể (0–1) bé đã nghe liền mạch từ đầu đoạn; kéo thanh phát không tính. Null = chưa rõ.</summary>
    public double? HeardTextRatio { get; set; }
    public double? CurrentPlaybackRate { get; set; }
}

public sealed class StorytellingVoiceInteractRequest
{
    public long? StartedAtTimestamp { get; init; }
    public string ClientEventId { get; set; } = string.Empty;
    public string TurnId { get; set; } = string.Empty;
    public string Initiator { get; set; } = StorytellingInitiators.Child;
    public string? CueId { get; set; }
    public int? PackageRevision { get; set; }
    public int SceneId { get; set; }
    public int SegmentId { get; set; }
    public int PlaybackTimeMs { get; set; }
    /// <summary>Phần chữ của đoạn đang kể (0–1) bé đã nghe liền mạch từ đầu đoạn; kéo thanh phát không tính. Null = chưa rõ.</summary>
    public double? HeardTextRatio { get; set; }
    public double? CurrentPlaybackRate { get; set; }
    /// <summary>Lượt rảnh tay đã được xác nhận là gọi "Tale ơi": bỏ phần gọi tên trước khi hiểu câu hỏi.</summary>
    public bool CalledByName { get; set; }
    /// <summary>Số trang bé thấy của từng cảnh (cảnh nhiều tranh có nhiều trang), để hiểu "đoạn 3" đúng số trên màn. Null = mỗi cảnh một trang.</summary>
    public IReadOnlyList<int>? PagesPerScene { get; set; }
    /// <summary>Số trang đang hiện trên màn ("Trang 3/7"), để trả lời bé hỏi còn mấy trang.</summary>
    public int? CurrentPage { get; set; }
    public byte[] Audio { get; init; } = [];
    public string? ContentType { get; init; }
}

/// <summary>
/// Kết quả nghe tên gọi. <paramref name="HasQuestion"/>: bé hỏi luôn trong cùng câu, màn đọc gửi tiếp đoạn đó thành lượt hỏi.
/// Câu nhắc chỉ có khi gói hội thoại đã duyệt có mục này. <paramref name="Unsure"/>: nghe giống tiếng gọi nhưng không chắc,
/// màn đọc hỏi lại bé.
/// </summary>
public sealed record StorytellingWakeCheckDto(
    bool Addressed, bool HasQuestion, string? PromptText, string? PromptAudioUrl, bool Unsure = false);

public sealed class StorytellingRetellRequest
{
    public byte[] Audio { get; init; } = [];
    public string? ContentType { get; init; }
    /// <summary>Các đoạn bé đã kể ở lần ghi trước trong cùng màn, để kể tiếp không phải kể lại từ đầu.</summary>
    public IReadOnlyList<int> ToldSceneIds { get; init; } = [];
}

/// <param name="Level">Mức nhớ truyện (<see cref="StorytellingRetellLevels"/>); null khi chưa nghe rõ hoặc bé kể chuyện cần người lớn giúp.</param>
/// <param name="ReplyKey">Câu định sẵn có bản thu ở màn đọc; khi có thì AudioUrl trống.</param>
public sealed record StorytellingRetellDto(
    string? Level, string Text, string? AudioUrl, string? ReplyKey, IReadOnlyList<int> ToldSceneIds, int SceneCount);

public sealed record StorytellingResumePointDto(int SceneId, int SegmentId, int PlaybackTimeMs);

/// <param name="HeardText">Câu hỏi Tale nghe được, chỉ để hiện trên màn của lượt đó; không lưu.</param>
/// <param name="ListenAgain">Nói xong lời đáp thì nghe bé thêm một lần, chưa kể tiếp.</param>
public sealed record StorytellingInteractResponseDto(
    string TurnId,
    string ResolvedIntent,
    string Action,
    string? ResponseText,
    string? ResponseAudioUrl,
    double? PlaybackRate,
    bool IsFallback,
    bool Duplicate,
    StorytellingResumePointDto Resume,
    string? ApprovedItemId = null,
    bool IsApprovedResponse = false,
    string? AnswerSource = null,
    IReadOnlyList<string>? CitedFactIds = null,
    IReadOnlyList<int>? ReplayPages = null,
    string? ReplyKey = null,
    bool ListenAgain = false,
    string? HeardText = null);
