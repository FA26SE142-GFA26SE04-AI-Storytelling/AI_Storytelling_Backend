using System.Linq.Expressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ManualAuthoring.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed class ParentManualAuthoringPolicy(IUnitOfWork uow, IChildProfileAccessGuard guard) : IManualAuthoringPolicy
{
    public StoryScope Scope => StoryScope.Parent;
    public static readonly string[] Purposes = ["free", "family_memory", "understanding", "message"];

    public Expression<Func<Story, bool>> VisibleStories(int userId)
    {
        var requests = uow.Repository<StoryGenerationRequest>().Query();
        // Keep authorization inside the database predicate, before COUNT and pagination.
        return story => story.Scope == StoryScope.Parent && story.Source == StorySource.Manual &&
            story.CreateOperationId != null && story.CreateOperationId != "" &&
            !requests.Any(request => request.StoryId == story.Id) && story.AuthorUserId == userId && !story.IsDeleted;
    }

    public async Task<ChildProfile> RequireChildAsync(int user, int childId, CancellationToken ct)
    {
        if (childId <= 0) throw new BadRequestException("CHILD_REQUIRED");
        await guard.EnsureOwnerAsync(childId, user, ct);
        var child = await uow.Repository<ChildProfile>().FirstOrDefaultAsync(x => x.Id == childId, cancellationToken: ct)
            ?? throw new NotFoundException("ChildProfile", childId);
        if (child.IsDeleted || child.Status != ChildProfileStatus.Active) throw new ConflictException("CHILD_NOT_ACTIVE");
        return child;
    }

    public async Task InitializeAsync(int userId, Story story, ManualDraftContext? context, CancellationToken ct)
    {
        if (context is null) throw new BadRequestException("CHILD_REQUIRED");
        var child = context.ChildProfileId is int childId ? await RequireChildAsync(userId, childId, ct) : null;
        ValidatePurpose(context.Purpose);
        story.ChildProfileId = child?.Id;
        story.WritingPurpose = context.Purpose ?? "free";
        if (string.IsNullOrWhiteSpace(story.Title)) story.Title = "Truyện của gia đình";
        if (child is null) return;
        story.TargetAge = child.Age;
        var age = child.AgeBand == AgeBand.Age_9_10 ? "9-10" : "6-8";
        if (story.Language != child.Language || story.AgeBand != age)
            throw new BadRequestException("CHILD_CONTEXT_MISMATCH");
    }

    public async Task AuthorizeAsync(int userId, Story story, CancellationToken ct)
    {
        if (!StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story) || story.AuthorUserId != userId || story.IsDeleted)
            throw new NotFoundException("Story", story.Id);
        if (await uow.Repository<StoryGenerationRequest>().ExistsAsync(x => x.StoryId == story.Id, ct))
            throw new ConflictException("AUTHORING_PIPELINE_CONFLICT");
        // Editing authority belongs to the author. Recipient access is checked at package/grant boundaries.
    }

    public Task ValidateAssistanceContextAsync(Story story, string? context, CancellationToken ct) =>
        new ParentAssistanceAccessPolicy(uow, guard).ValidateContextAsync(story, context, ct);

    public Task<bool> IsLockedAsync(int storyId, CancellationToken ct) =>
        uow.Repository<ParentStoryOperation>().ExistsAsync(x => x.StoryId == storyId &&
            x.Kind == "FamilyConfirmation" && !x.IsDeleted && x.RevokedAt == null, ct);

    public async Task EnsureWritableAsync(Story story, CancellationToken ct)
    {
        if (await IsLockedAsync(story.Id, ct)) throw new ConflictException("PARENT_STORY_FINALIZED");
        if (await ParentStoryPackageService.IsContentFinalizedAsync(uow, story.Id, ct))
            throw new ConflictException("PARENT_CONTENT_REOPEN_REQUIRED");
        if (await uow.Repository<StoryGenerationJob>().ExistsAsync(x => x.StoryId == story.Id &&
            x.Operation == GenerationJobOperation.GenerateMediaPackage &&
            (x.Status == GenerationJobStatus.Pending || x.Status == GenerationJobStatus.Processing), ct))
            throw new ConflictException("MEDIA_JOB_ACTIVE");
    }

    public static void ValidatePurpose(string? purpose)
    {
        if (purpose is not null && !Purposes.Contains(purpose)) throw new BadRequestException("WRITING_PURPOSE_INVALID");
    }
}
