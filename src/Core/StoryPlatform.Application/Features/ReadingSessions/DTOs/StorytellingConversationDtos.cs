namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Cờ bật hội thoại cùng người kể trong phiên đọc của trẻ. Mặc định tắt; chỉ bật ở môi trường thử nghiệm
/// (AI__StorytellingConversation__Enabled=true) cho tới khi Gate 0 được nghiệm thu.
/// </summary>
public sealed class StorytellingConversationOptions
{
    public const string SectionName = "AI:StorytellingConversation";
    public const string DisabledMessage = "Tính năng trò chuyện cùng người kể chưa được bật.";

    public bool Enabled { get; set; }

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
    public byte[] Audio { get; init; } = [];
    public string? ContentType { get; init; }
}

public sealed record StorytellingResumePointDto(int SceneId, int SegmentId, int PlaybackTimeMs);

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
    IReadOnlyList<string>? CitedFactIds = null);
