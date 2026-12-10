namespace StoryPlatform.Infrastructure.AI;

public sealed class OpenAiOptions
{
    public const string SectionName = "AI:OpenAI";
    public string? ApiKey { get; set; }
    /// <summary>Tên model do người vận hành chọn; để trống thì không gọi OpenAI.</summary>
    public string IntentModel { get; set; } = string.Empty;
    /// <summary>Chỉ gửi khi model hỗ trợ tham số reasoning_effort (ví dụ "none"); null thì bỏ qua.</summary>
    public string? ReasoningEffort { get; set; }
    public bool ZeroDataRetentionConfirmed { get; set; }
}
