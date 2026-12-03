using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Quy tắc kiểm tra và xác thực quyền dùng lại ý tưởng đầu vào (Saved Input) cho Creator.
/// </summary>
public static class StoryIdeaReusePolicy
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static bool HasReuseApproval(Story story) =>
        story.Scope == StoryScope.Creator && story.Source == StorySource.Ai &&
        !story.IsDeleted && story.TrashedAt == null && story.WorkspaceRemovedAt == null &&
        StoryModerationPolicy.IsRemovedAndLocked(story) && story.IdeaReuseAllowed;

    public static async Task<bool> IsIdeaReusePermittedAsync(
        IUnitOfWork uow, Story sourceStory, CancellationToken ct)
    {
        if (!HasReuseApproval(sourceStory))
        {
            return false;
        }

        if (sourceStory.LatestIdeaReuseReviewId.HasValue)
        {
            var reviewRepo = uow.Repository<StoryIdeaReuseReview>();
            if (reviewRepo is not null)
            {
                var review = await reviewRepo.GetByIdAsync(sourceStory.LatestIdeaReuseReviewId.Value, ct);
                if (review is not null && (!review.IsAllowed || review.IsDeleted || review.StoryId != sourceStory.Id))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static async Task<bool> HasSavedInputAsync(IUnitOfWork uow, int storyId, CancellationToken ct)
    {
        var repo = uow.Repository<StoryGenerationRequest>();
        if (repo is null) return false;
        var requests = await repo.FindAsync(
            x => x.StoryId == storyId && !x.IsDeleted
                 && x.Status == GenerationInputStatus.InputAccepted && x.AcceptedInputJson != null,
            cancellationToken: ct);
        return requests.Any(r => TryParseSavedInput(r.AcceptedInputJson) is not null);
    }

    public static CreatorSavedStoryInputDto? TryParseSavedInput(string? acceptedInputJson)
    {
        if (string.IsNullOrWhiteSpace(acceptedInputJson)) return null;
        try
        {
            var snapshot = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(acceptedInputJson, JsonOptions);
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Topic)) return null;
            return new CreatorSavedStoryInputDto(
                snapshot.Topic,
                snapshot.Lesson ?? string.Empty,
                snapshot.Genre,
                snapshot.Characters ?? [],
                snapshot.Setting);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<Story> ValidateSourceStoryAsync(
        IUnitOfWork uow, int userId, int sourceStoryId, CancellationToken ct)
    {
        var sourceStory = await uow.Repository<Story>().GetByIdAsync(sourceStoryId, ct);
        if (sourceStory is null || sourceStory.IsDeleted || sourceStory.TrashedAt != null || sourceStory.WorkspaceRemovedAt != null
            || sourceStory.Scope != StoryScope.Creator || sourceStory.AuthorUserId != userId)
        {
            throw new NotFoundException("Story", sourceStoryId);
        }

        if (sourceStory.Source != StorySource.Ai)
        {
            throw new BadRequestException("SOURCE_STORY_INVALID");
        }

        if (!await HasSavedInputAsync(uow, sourceStory.Id, ct))
        {
            throw new ConflictException("SAVED_INPUT_MISSING", "SAVED_INPUT_MISSING");
        }

        if (!await IsIdeaReusePermittedAsync(uow, sourceStory, ct))
        {
            throw new ForbiddenException("IDEA_REUSE_NOT_PERMITTED", "IDEA_REUSE_NOT_PERMITTED");
        }

        return sourceStory;
    }
}
