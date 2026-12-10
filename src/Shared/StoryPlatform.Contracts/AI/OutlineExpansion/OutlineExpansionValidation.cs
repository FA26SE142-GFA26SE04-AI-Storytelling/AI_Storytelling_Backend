using System.Text.RegularExpressions;

namespace StoryPlatform.Contracts.AI.OutlineExpansion;

public static class OutlineExpansionValidation
{
    public static readonly string[] Groups = ["starting_point", "opening", "events", "emotion", "dialogue", "transition", "ending"];
    private static readonly Regex KeyPattern = new("^[a-z_]+$", RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly string[] LeakMarkers = ["as an ai", "language model", "system prompt", "AUTHOR_DATA", "OUTLINE_DATA", "bạn là trợ lý"];

    private static ArgumentException Bad(string code) => new(code);

    public static OutlineInput Outline(OutlineInput input)
    {
        if (input?.Sections is not { Length: > 0 and <= 8 }) throw Bad("OUTLINE_INVALID");
        var groups = new HashSet<string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var sections = new List<OutlineSection>();
        var total = 0;
        var lines = 0;
        foreach (var section in input.Sections)
        {
            if (section is null || !Groups.Contains(section.SupportGroup) || !groups.Add(section.SupportGroup) || section.Lines is null)
                throw Bad("OUTLINE_INVALID");
            var kept = new List<OutlineLine>();
            foreach (var line in section.Lines)
            {
                if (line is null || string.IsNullOrWhiteSpace(line.Value)) continue;
                if (line.Key is null || !KeyPattern.IsMatch(line.Key) || !keys.Add(line.Key) ||
                    line.Value.Length > 500 || (line.Label ?? "").Length > 200)
                    throw Bad("OUTLINE_INVALID");
                total += line.Value.Length + (line.Label ?? "").Length;
                lines++;
                kept.Add(new(line.Key, (line.Label ?? "").Trim(), line.Value.Trim()));
            }
            if (kept.Count > 0) sections.Add(new(section.SupportGroup, (section.Title ?? "").Trim(), kept.ToArray()));
        }
        if (sections.Count == 0 || lines > 30 || total > 6000) throw Bad("OUTLINE_INVALID");
        return new(input.TemplateId, input.CatalogVersion, sections.ToArray());
    }

    public static void Result(OutlineExpansionAiResult result, OutlineSection section, int maxChars)
    {
        if (result is null || section?.Lines is null || result.ResultType != "SectionDraft" ||
            string.IsNullOrWhiteSpace(result.Text) || result.Text.Length > maxChars ||
            result.Text.Contains("{{", StringComparison.Ordinal) || Email.IsMatch(result.Text) ||
            LeakMarkers.Any(marker => result.Text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            throw Bad("AI_OUTPUT_INVALID");
        var expected = section.Lines.Select(line => line.Key).ToHashSet(StringComparer.Ordinal);
        var covered = (result.CoveredLineKeys ?? []).ToHashSet(StringComparer.Ordinal);
        if (!expected.SetEquals(covered) || (result.Warnings?.Length ?? 0) > 10 ||
            (result.Assumptions?.Length ?? 0) > 10 ||
            (result.Warnings ?? []).Concat(result.Assumptions ?? []).Any(value => value is null || value.Length > 2000))
            throw Bad("AI_OUTPUT_INVALID");
    }
}
