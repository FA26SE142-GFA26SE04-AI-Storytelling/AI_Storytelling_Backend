using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Bé được dùng micro cho lượt nào khi nói với người kể (EP-07, ST-BR-15).
/// HandsFree (thử nghiệm, phụ huynh tự bật): như WindowAndPushToTalk, thêm app tự phát hiện bé nói chen lúc đang kể;
/// phát hiện chạy trên máy, chỉ đoạn bé nói được gửi lên như lượt bé tự hỏi.
/// </summary>
public enum StorytellingVoiceInputMode
{
    Off,
    WindowOnly,
    PushToTalk,
    WindowAndPushToTalk,
    HandsFree
}

/// <summary>
/// Cài đặt kể chuyện do phụ huynh đặt, lưu ở cột jsonb <c>SafetyPolicy.StorytellingSettings</c>.
/// Null, JSON hỏng hoặc giá trị lạ đều về mặc định; thêm on/off mới chỉ cần thêm tham số có mặc định.
/// </summary>
public sealed record StorytellingSettings(
    bool ConversationEnabled = true,
    StorytellingVoiceInputMode VoiceInputMode = StorytellingVoiceInputMode.WindowAndPushToTalk,
    bool BedtimeMode = false,
    int? AiIntentConsentVersion = null)
{
    public static readonly StorytellingSettings Default = new();

    public static StorytellingSettings Parse(string? json)
    {
        if (StorytellingJson.ReadObject(json) is not { } root) return Default;
        return new StorytellingSettings(
            StorytellingJson.ReadBool(root, "conversationEnabled") ?? Default.ConversationEnabled,
            root.TryGetProperty("voiceInputMode", out var mode) && mode.ValueKind == JsonValueKind.String
                && Enum.TryParse<StorytellingVoiceInputMode>(mode.GetString(), false, out var parsed)
                && Enum.IsDefined(parsed)
                ? parsed
                : Default.VoiceInputMode,
            StorytellingJson.ReadBool(root, "bedtimeMode") ?? Default.BedtimeMode,
            root.TryGetProperty("aiIntentConsentVersion", out var consentVersion)
                && consentVersion.ValueKind == JsonValueKind.Number && consentVersion.TryGetInt32(out var version)
                ? version : null);
    }

    /// <summary>Null khi bằng mặc định để dữ liệu cũ và mới giống nhau.</summary>
    public string? ToJson() => this == Default ? null : JsonSerializer.Serialize(this, StorytellingJson.Options);

    /// <summary>Lượt trả lời lời mời cần quyền "sau lời mời"; lượt bé tự hỏi cần quyền "bấm để nói".</summary>
    public bool AllowsVoice(string normalizedInitiator) => normalizedInitiator == StorytellingInitiators.Storyteller
        ? VoiceInputMode is StorytellingVoiceInputMode.WindowOnly or StorytellingVoiceInputMode.WindowAndPushToTalk
            or StorytellingVoiceInputMode.HandsFree
        : VoiceInputMode is StorytellingVoiceInputMode.PushToTalk or StorytellingVoiceInputMode.WindowAndPushToTalk
            or StorytellingVoiceInputMode.HandsFree;
}

/// <summary>
/// Sở thích lâu dài do bé chọn, lưu ở cột jsonb <c>ChildProfile.StorytellingPreferences</c>.
/// Chỉ lưu đúng lựa chọn; không dùng để suy diễn năng lực của bé (ST-BR-16).
/// </summary>
public sealed record StorytellingPreferences(double? PlaybackRate = null, bool ConversationMuted = false)
{
    public const double MinRate = 0.8;
    public const double MaxRate = 1.2;
    public const double BedtimeRate = 0.9;
    private const double RateStep = 0.05;

    public static StorytellingPreferences Parse(string? json)
    {
        if (StorytellingJson.ReadObject(json) is not { } root) return new StorytellingPreferences();
        double? rate = root.TryGetProperty("playbackRate", out var value) && value.ValueKind == JsonValueKind.Number
            && TryNormalizeRate(value.GetDouble(), out var normalized)
            ? normalized
            : null;
        return new StorytellingPreferences(rate, StorytellingJson.ReadBool(root, "conversationMuted") ?? false);
    }

    public string? ToJson() => this == new StorytellingPreferences()
        ? null
        : JsonSerializer.Serialize(this, StorytellingJson.Options);

    /// <summary>Nhận tốc độ trong 0,8–1,2 và làm tròn về bội số 0,05.</summary>
    public static bool TryNormalizeRate(double value, out double rate)
    {
        rate = 0;
        if (double.IsNaN(value) || value < MinRate - 1e-9 || value > MaxRate + 1e-9) return false;
        rate = Math.Round(Math.Round(value / RateStep) * RateStep, 2);
        return true;
    }

    /// <summary>Bedtime: mặc định 0,9x và không nhanh hơn 1x.</summary>
    public double EffectiveRate(bool bedtime) => bedtime
        ? Math.Min(PlaybackRate ?? BedtimeRate, 1.0)
        : PlaybackRate ?? 1.0;
}

internal static class StorytellingJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static JsonElement? ReadObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool? ReadBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}
