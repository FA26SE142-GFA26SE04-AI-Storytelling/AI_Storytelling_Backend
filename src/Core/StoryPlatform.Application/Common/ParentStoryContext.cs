using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using System.Text.Json;

namespace StoryPlatform.Application.Common;

public static class ParentStoryContext
{
    public static bool IsEditorStory(Story story) =>
        story.Scope == StoryScope.Parent && story.Source == StorySource.Manual &&
        !string.IsNullOrWhiteSpace(story.CreateOperationId);

    public static bool IsFamilyAiStory(Story story) =>
        story is { Scope: StoryScope.Parent, Source: StorySource.Ai, ChildProfileId: null, FamilyAudienceChildIdsJson: not null };

    public static bool UsesFamilyPackages(Story story) => IsEditorStory(story) || IsFamilyAiStory(story);

    public static int[] FamilyAudienceChildIds(Story story) => IsFamilyAiStory(story)
        ? JsonSerializer.Deserialize<int[]>(story.FamilyAudienceChildIdsJson!) ?? [] : [];

    /// <summary>Các bé mà bản truyện phải hợp: cả nhóm với truyện AI chung, một bé với truyện của riêng bé.</summary>
    public static int[] AudienceChildIds(Story story) => IsFamilyAiStory(story)
        ? FamilyAudienceChildIds(story) : story.ChildProfileId is int childId ? [childId] : [];

    public static int RequireChildId(Story story)
    {
        if (IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        if (story.Scope != StoryScope.Parent) throw new NotFoundException("Story", story.Id);
        if (story.ChildProfileId is not > 0) throw new ConflictException("PARENT_STORY_CHILD_REQUIRED");
        return story.ChildProfileId.Value;
    }
}
