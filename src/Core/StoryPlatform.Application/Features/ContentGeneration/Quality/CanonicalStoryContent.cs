using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.Application.Features.ContentGeneration.Quality;

/// <summary>The exact text saved in StoryVersion.Content and checked during review.</summary>
public static class CanonicalStoryContent
{
    public static string Render(StoryContentDto story) => string.Join("\n\n", story.StorySections.OrderBy(item => item.Order)
        .Select(item => string.IsNullOrWhiteSpace(item.Heading) ? item.Content.Trim() : $"{item.Heading.Trim()}\n{item.Content.Trim()}"));

    /// <summary>Drops section headings from AI output so the saved story is continuous narration; Render would otherwise prepend them as title lines.</summary>
    public static StoryContentDto WithoutHeadings(StoryContentDto story) => story with
    {
        StorySections = story.StorySections.Select(item => item with { Heading = string.Empty }).ToList()
    };
}
