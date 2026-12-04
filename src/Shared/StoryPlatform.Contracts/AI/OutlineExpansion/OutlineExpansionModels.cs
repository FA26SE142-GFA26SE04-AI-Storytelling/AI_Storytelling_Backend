using StoryPlatform.Contracts.AI.CreatorAssistance;

namespace StoryPlatform.Contracts.AI.OutlineExpansion;

public sealed record OutlineLine(string Key, string Label, string Value);
public sealed record OutlineSection(string SupportGroup, string Title, OutlineLine[] Lines);
public sealed record OutlineInput(string? TemplateId, string? CatalogVersion, OutlineSection[] Sections);

public sealed record OutlineExpansionAiRequest(
    string Language, string AgeBand, int? TargetAge, string Purpose,
    EditorSnapshot Snapshot, int CursorIndex, OutlineInput Outline, string SectionKey,
    string? Goal, AssistanceConstraints Constraints, AssistanceChildPolicy? ChildPolicy,
    int MaximumSectionCharacters = 1500, int RemainingWordBudget = int.MaxValue);

public sealed record OutlineExpansionAiResult(string ResultType, string Text, string[] CoveredLineKeys,
    string[] Warnings, string[] Assumptions, string Provider, string Model, string PromptVersion);
