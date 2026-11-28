using System.Text.Json;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>Fact references are one-based within the ordered Fact options.</summary>
public sealed record PuzzleLayout(IReadOnlyList<int> UsedFacts)
{
    public bool IsValid(int factCount) => factCount is >= 3 and <= 4 && UsedFacts is { Count: >= 2 } &&
        UsedFacts.Count <= factCount && UsedFacts.Distinct().Count() == UsedFacts.Count && UsedFacts.All(x => x >= 1 && x <= factCount);

    public static PuzzleLayout? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PuzzleLayout>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
    }
}
