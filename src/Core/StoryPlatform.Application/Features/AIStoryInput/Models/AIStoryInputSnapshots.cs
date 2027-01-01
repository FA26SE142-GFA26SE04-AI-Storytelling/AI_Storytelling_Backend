using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.Application.Features.AIStoryInput.Models;

/// <summary>
/// Creative input persisted only after the input guardrail returns Allow.
/// </summary>
public sealed record AcceptedAIStoryInputSnapshot(
    string Topic,
    string? Genre,
    string CharacterMode,
    IReadOnlyList<string> Characters,
    string SettingMode,
    string? Setting,
    string Lesson,
    string VocabularyLevel,
    string Language,
    int TargetLength)
{
    /// <summary>Lịch sử đổi nhân vật/bối cảnh ở bước dàn ý; null khi chưa đổi nên không làm thay đổi fingerprint của yêu cầu.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StoryElementEdit>? StoryElementEdits { get; init; }

    /// <summary>Các ô người dùng nhập gửi sang AI; dùng chung cho dàn ý, viết truyện và sửa lại truyện.</summary>
    public StoryParametersDto ToStoryParameters() => new()
    {
        Genre = Genre,
        CharacterMode = CharacterMode,
        Characters = Characters ?? [],
        ExcludedCharacters = RemovedCharacterNames(),
        SettingMode = SettingMode,
        Setting = Setting ?? string.Empty,
        Topic = Topic,
        Lesson = Lesson,
        RequestedLength = TargetLength
    };

    /// <summary>
    /// Tên từng có trong ô Nhân vật nhưng đã bị bỏ. Tên chỉ được viết dài/ngắn hơn ("Thỏ" thành "Thỏ Bông") không tính là đã bỏ.
    /// </summary>
    private IReadOnlyList<string> RemovedCharacterNames()
    {
        var current = (Characters ?? []).Select(CharacterName).ToArray();
        // Ô để trống là giao cho dàn ý quyết định nhân vật, không phải cấm các tên cũ (dàn ý có thể vẫn dùng họ).
        if (current.Length == 0) return [];
        return (StoryElementEdits ?? []).SelectMany(x => x.PreviousCharacters ?? []).Select(CharacterName)
            .Where(name => name.Length > 0 && !current.Any(x => ContainsName(x, name) || ContainsName(name, x)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Ô Nhân vật ghi "tên – mô tả".</summary>
    private static string CharacterName(string value) => value.Split([" – ", " - ", " — ", ":", ","], 2, StringSplitOptions.None)[0].Trim();

    internal static bool ContainsName(string text, string name) =>
        $" {text} ".Contains($" {name} ", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Một lần đổi nhân vật/bối cảnh ở bước dàn ý; chỉ khai báo phần cần đọc lại.</summary>
public sealed record StoryElementEdit(IReadOnlyList<string>? PreviousCharacters);

/// <summary>
/// Server-resolved profile and policy values used to validate the accepted input.
/// </summary>
public sealed record AIStoryInputContextSnapshot(
    int? ChildProfileId,
    string AgeBand,
    int ReadingLevel,
    string VocabularyLevel,
    string Language,
    int MaximumLength,
    string RequiredApprovalMode,
    IReadOnlyList<string> Interests,
    IReadOnlyList<string> AllowedCategoryCodes,
    IReadOnlyList<string> RestrictedCategoryCodes,
    IReadOnlyList<string> BlockedCategoryCodes,
    IReadOnlyList<string>? AllowedCategoryTerms = null,
    IReadOnlyList<string>? RestrictedCategoryTerms = null,
    IReadOnlyList<string>? BlockedCategoryTerms = null,
    decimal? ReadabilityScoreThreshold = null,
    bool ParentalGateEnabled = true,
    decimal? SafetyScoreThreshold = null,
    string? ComprehensionGoal = null,
    int ConsentPolicyVersion = 1,
    DateTime? ConsentRecordedAt = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? AudienceScope = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? CreatorUserId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? EventId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? FamilyChildProfileIds { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? FamilyProfileFingerprints { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StoryPlatform.Contracts.AI.Models.LearningGenerationProfile? LearningProfile { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool QuickGeneration { get; init; }
}
