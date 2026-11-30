using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;

/// <summary>IsWarning = chỉ cảnh báo, không chặn gửi duyệt.</summary>
public sealed record RoadmapCheck(
    string Code, bool Passed, string Message, int? RelatedRoadmapId = null, bool IsWarning = false);

public static class RoadmapCheckCodes
{
    public const string NotEmpty = "not_empty";
    public const string StoriesReady = "stories_ready";
    public const string AgeMatch = "age_match";
    public const string LevelInRange = "level_in_range";
    public const string NoDuplicateStories = "no_duplicate_stories";
    public const string ComboUnique = "combo_unique";
    public const string SkillsValid = "skills_valid";
    public const string PhasesComplete = "phases_complete";
    public const string FocusReady = "focus_ready";
    public const string SkillsCovered = "skills_covered";
    public const string EnoughEvidence = "enough_evidence";
}

public interface IRoadmapSubmissionChecker
{
    Task<List<RoadmapCheck>> EvaluateAsync(
        ReadingRoadmap roadmap,
        IReadOnlyList<ReadingRoadmapItem> items,
        CancellationToken cancellationToken = default);
}
