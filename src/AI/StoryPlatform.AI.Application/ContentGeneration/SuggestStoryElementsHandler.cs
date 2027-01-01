using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.AI.Application.Abstractions.Prompting;
using StoryPlatform.AI.Application.Common;
using StoryPlatform.AI.Domain.Enums;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.AI.Application.ContentGeneration;

/// <summary>
/// Gợi ý nhân vật và bối cảnh cho form tạo truyện, ưu tiên nhân vật người dùng đã nêu trong ý tưởng.
/// </summary>
public sealed class SuggestStoryElementsHandler
{
    public const string CharactersField = "characters";
    public const string SettingField = "setting";
    private const int MaxDescriptionLength = 120;
    private const int MaxSettingLength = 300;

    private readonly StoryContentGenerationExecutor _executor;
    private readonly IPromptTemplateProvider _prompts;

    public SuggestStoryElementsHandler(StoryContentGenerationExecutor executor, IPromptTemplateProvider prompts) =>
        (_executor, _prompts) = (executor, prompts);

    public async Task<SuggestStoryElementsResponse> HandleAsync(SuggestStoryElementsRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var template = _prompts.GetActive(PromptType.StoryElementSuggestion, request.Language, request.AgeBand);
        var generated = await _executor.ExecuteAsync(
            PromptComposer.Compose(template, request), "story_element_suggestion", GenerationSchemas.StoryElementSuggestion,
            json => JsonSerializer.Deserialize<SuggestionPayload>(json, JsonDefaults.Options), cancellationToken,
            executionBudgetSeconds: 30, writing: new(request.Language, VietnameseTextCheck.SourceOf(request)));
        return new SuggestStoryElementsResponse
        {
            RequestId = request.RequestId,
            Characters = request.Fields.Contains(CharactersField) ? CleanCharacters(request, generated.Value.Characters) : [],
            Setting = request.Fields.Contains(SettingField) ? CleanSetting(generated.Value.Setting) : null,
            Metadata = generated.Generation.ToMetadata(template.Version) with { AttemptCount = generated.AttemptCount }
        };
    }

    internal static void Validate(SuggestStoryElementsRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RequestId)) throw new ArgumentException("requestId is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Topic) || string.IsNullOrWhiteSpace(request.Lesson))
            throw new ArgumentException("topic and lesson are required.", nameof(request));
        if (request.Fields.Count == 0 || request.Fields.Any(f => f is not (CharactersField or SettingField)))
            throw new ArgumentException("fields must be characters and/or setting.", nameof(request));
        if (request.MinimumCharacters is < 1 or > 10 || request.MaximumCharacters < request.MinimumCharacters || request.MaximumCharacters > 10)
            throw new ArgumentException("character bounds are invalid.", nameof(request));
    }

    /// <summary>
    /// Giữ nhân vật trong ý tưởng trước, bỏ tên trùng và chỉ dùng nhân vật mới để đủ số lượng tối thiểu.
    /// </summary>
    internal static IReadOnlyList<SuggestedCharacterDto> CleanCharacters(SuggestStoryElementsRequest request, IReadOnlyList<SuggestedCharacterDto>? items)
    {
        var existing = request.ExistingCharacters.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        var room = Math.Max(0, request.MaximumCharacters - existing.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = (items ?? [])
            .Select(x => new SuggestedCharacterDto((x.Name ?? string.Empty).Trim(), Truncate((x.Description ?? string.Empty).Trim(), MaxDescriptionLength)))
            .Where(x => x.Name.Length is > 0 and <= 40)
            .Where(x => !existing.Any(e => ContainsCharacterName(NameOf(e), x.Name)))
            .Where(x => seen.Add(x.Name))
            .Select(x => (Character: x, FromTopic: ContainsCharacterName(request.Topic, x.Name)))
            .Where(x => x.FromTopic || !ContainsCharacterName(request.Lesson, x.Character.Name))
            .ToArray();
        var fromTopic = candidates.Where(x => x.FromTopic).Select(x => x.Character).Take(room).ToArray();
        var needed = Math.Clamp(request.MinimumCharacters - existing.Length - fromTopic.Length, 0, room - fromTopic.Length);
        return [.. fromTopic, .. candidates.Where(x => !x.FromTopic).Take(needed).Select(x => x.Character)];
    }

    /// <summary>Ô Nhân vật ghi "tên – mô tả"; chỉ so phần tên vì mô tả có thể nhắc nhân vật khác.</summary>
    private static string NameOf(string character) =>
        character.Split([" – ", " - ", " — ", ":", ","], 2, StringSplitOptions.None)[0].Trim();

    private static bool ContainsCharacterName(string text, string name) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{M}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{M}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string? CleanSetting(string? setting)
    {
        var value = (setting ?? string.Empty).Trim();
        return value.Length == 0 ? null : Truncate(value, MaxSettingLength);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max].TrimEnd();

    private sealed record SuggestionPayload(IReadOnlyList<SuggestedCharacterDto>? Characters, string? Setting);
}
