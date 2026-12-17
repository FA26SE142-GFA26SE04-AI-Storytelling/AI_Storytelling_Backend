namespace StoryPlatform.Contracts.AI.Models;

public sealed record GenerationConstraintsDto
{
    public ContentReadabilityLimits? Readability { get; init; }
    public int MinimumWords { get; init; }
    public int MinimumParagraphs { get; init; }
    public int MaximumParagraphs { get; init; }
    /// <summary>Truyện học tập có tương tác lúc nghe: bắt buộc có lời thoại của nhân vật (RolePlay/WhoSaidIt/AlternateReading).</summary>
    public bool RequiresDialogue { get; init; }
    public int MaximumWords { get; init; } = 1200;
    public IReadOnlyList<string> BlockedTopics { get; init; } = [];
    public IReadOnlyList<string> RestrictedTopics { get; init; } = [];
    public IReadOnlyList<string> AllowedTopics { get; init; } = [];
}
