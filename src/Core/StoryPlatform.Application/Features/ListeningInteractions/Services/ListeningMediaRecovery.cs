using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

internal static class ListeningMediaRecovery
{
    private const string Prefix = "media-listening:";
    private const string WaitingCode = "MEDIA_WAITING_FOR_LISTENING";
    internal const string IncompleteCode = "LISTENING_PACKAGE_INCOMPLETE";

    internal static bool IsRecoveryJob(StoryGenerationJob job) =>
        job.Operation == GenerationJobOperation.GenerateListeningInteraction
        && job.OperationKey?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    internal static async Task<bool> QueueAsync(IUnitOfWork uow, Story story, StoryVersion version,
        StoryGenerationJob media, int userId, DateTime now, CancellationToken ct)
    {
        if (story.Source != StorySource.Ai || story.OutputMode != StoryOutputMode.Learning)
            return false;

        if (await HasActiveJobAsync(uow, story.Id, version.Id, ct))
            return true;

        var saved = await LoadInteractionsAsync(uow, version.Id, ct);
        if (NextMissing(story, version, saved, await ListeningSkips.LoadAsync(uow, version.Id, ct)) is null)
            return false;

        // Use the accepted request that originally generated the artifact package.
        var origin = (await uow.Repository<StoryGenerationJob>().FindAsync(x => x.StoryId == story.Id
            && x.StoryVersionId == version.Id && x.ParentStoryPackageId == null && !x.IsDeleted
            && x.GenerationRequestId != null
            && (x.Operation == GenerationJobOperation.GenerateQuiz || x.Operation == GenerationJobOperation.GenerateVocabulary),
            cancellationToken: ct)).OrderByDescending(x => x.Id).FirstOrDefault();
        var requestId = origin?.GenerationRequestId ?? media.GenerationRequestId;
        if (requestId is null || !await uow.Repository<StoryGenerationRequest>().ExistsAsync(
            x => x.Id == requestId && x.StoryId == story.Id && x.Status == GenerationInputStatus.InputAccepted && !x.IsDeleted, ct))
            throw new ConflictException("LISTENING_CONTEXT_MISSING");

        await QueueNextAsync(uow, story, version, saved, requestId.Value, origin?.PromptCatalogVersionId,
            userId, now, ct);
        var jobs = uow.Repository<StoryGenerationJob>();
        jobs.Update(media);
        media.ErrorCode = WaitingCode;
        media.ConcurrencyToken = Guid.NewGuid().ToString("N");
        jobs.Update(media);
        return true;
    }

    internal static Task<bool> HasActiveJobAsync(IUnitOfWork uow, int storyId, int versionId, CancellationToken ct) =>
        uow.Repository<StoryGenerationJob>().ExistsAsync(x => x.StoryId == storyId && x.StoryVersionId == versionId
            && x.Operation == GenerationJobOperation.GenerateListeningInteraction && !x.IsDeleted
            && (x.Status == GenerationJobStatus.Pending || x.Status == GenerationJobStatus.Processing), ct);

    // Called under the same story lock as the listening worker's durable completion.
    internal static async Task ContinueAsync(IUnitOfWork uow, StoryGenerationJob completed, StoryVersion version,
        DateTime now, CancellationToken ct)
    {
        var story = await uow.Repository<Story>().GetByIdAsync(completed.StoryId, ct);
        if (story is not { Status: StoryStatus.MediaProcessing } || story.IsDeleted)
            return;

        var jobs = uow.Repository<StoryGenerationJob>();
        var media = await jobs.FirstOrDefaultAsync(x => x.StoryId == story.Id && x.StoryVersionId == version.Id
            && x.Operation == GenerationJobOperation.GenerateMediaPackage && x.ParentStoryPackageId == null && !x.IsDeleted
            && x.Status == GenerationJobStatus.Failed && x.ErrorCode == WaitingCode, cancellationToken: ct);
        if (media is null)
            return;

        var saved = await LoadInteractionsAsync(uow, version.Id, ct);
        if (await QueueNextAsync(uow, story, version, saved, completed.GenerationRequestId!.Value,
            completed.PromptCatalogVersionId, completed.RequestedByUserId ?? story.AuthorUserId, now, ct))
            return;

        // The old branches predate the new interactions. The media coordinator reopens
        // them so they can add interaction assets, and each branch reuses ready story assets.
        var branches = await jobs.FindAsync(x => x.ParentJobId == media.Id && !x.IsDeleted
            && (x.Operation == GenerationJobOperation.GenerateIllustration || x.Operation == GenerationJobOperation.GenerateTts),
            cancellationToken: ct);
        foreach (var branch in branches)
        {
            jobs.Update(branch);
            branch.Status = GenerationJobStatus.Cancelled;
            branch.LeaseExpiresAt = null;
            branch.ConcurrencyToken = Guid.NewGuid().ToString("N");
            jobs.Update(branch);
        }
        jobs.Update(media);
        media.Status = GenerationJobStatus.Pending;
        media.Stage = JobStage.MediaPending;
        media.MediaContextId = null;
        media.ErrorCode = media.FallbackMessage = null;
        media.LeaseExpiresAt = media.CompletedAt = media.NextAttemptAt = null;
        media.AttemptNo = 0;
        media.StartedAt = now;
        media.ConcurrencyToken = Guid.NewGuid().ToString("N");
        jobs.Update(media);
    }

    internal static bool IsWaiting(StoryGenerationJob job) =>
        job.Status == GenerationJobStatus.Failed && job.ErrorCode == WaitingCode;

    private static Task<IReadOnlyList<ListeningInteraction>> LoadInteractionsAsync(IUnitOfWork uow, int versionId, CancellationToken ct) =>
        uow.Repository<ListeningInteraction>().FindAsync(x => x.StoryVersionId == versionId
            && x.ParentStoryPackageId == null && x.TargetAge != null && !x.IsDeleted, cancellationToken: ct);

    internal static async Task<(int Age, ListeningInteractionType Type)?> NextMissingAsync(IUnitOfWork uow, Story story,
        StoryVersion version, CancellationToken ct) =>
        NextMissing(story, version, await LoadInteractionsAsync(uow, version.Id, ct), await ListeningSkips.LoadAsync(uow, version.Id, ct));

    private static (int Age, ListeningInteractionType Type)? NextMissing(Story story, StoryVersion version,
        IReadOnlyList<ListeningInteraction> saved, IReadOnlySet<(int Age, ListeningInteractionType Type)> skipped)
    {
        foreach (var plan in ListeningAgeSets.RequiredPlans(story, version.Content))
        foreach (var item in plan.Items)
            if (!ListeningAgeSets.HasType(saved, plan.TargetAge, item.Type) && !skipped.Contains((plan.TargetAge, item.Type)))
                return (plan.TargetAge, item.Type);
        return null;
    }

    private static async Task<bool> QueueNextAsync(IUnitOfWork uow, Story story, StoryVersion version,
        IReadOnlyList<ListeningInteraction> saved, int requestId, int? catalogId, int userId, DateTime now, CancellationToken ct)
    {
        if (NextMissing(story, version, saved, await ListeningSkips.LoadAsync(uow, version.Id, ct)) is not { } missing)
            return false;

        var key = $"{Prefix}{story.Id}:{version.Id}:a{missing.Age}:{missing.Type}";
        var jobs = uow.Repository<StoryGenerationJob>();
        var existing = await jobs.FirstOrDefaultAsync(x => x.StoryId == story.Id && x.OperationKey == key
            && x.Operation == GenerationJobOperation.GenerateListeningInteraction && !x.IsDeleted, cancellationToken: ct);
        if (existing is { Status: GenerationJobStatus.Pending or GenerationJobStatus.Processing })
            return true;
        var job = existing ?? new StoryGenerationJob
        {
            StoryId = story.Id, StoryVersionId = version.Id, BaseStoryVersionId = version.Id,
            Operation = GenerationJobOperation.GenerateListeningInteraction, OperationKey = key,
            ListeningInteractionType = missing.Type, MaxAttempts = 3
        };
        if (existing is not null) jobs.Update(job);
        job.GenerationRequestId = requestId;
        job.PromptCatalogVersionId = catalogId;
        job.RequestedByUserId = userId;
        job.GenerationMetadataJson = JsonSerializer.Serialize(new ListeningJobState { TargetAge = missing.Age }, JsonSerializerOptions.Web);
        job.Status = GenerationJobStatus.Pending;
        job.Stage = JobStage.ContentArtifactPending;
        job.AttemptNo = 0;
        job.StartedAt = now;
        job.ErrorCode = job.FallbackMessage = null;
        job.LeaseExpiresAt = job.CompletedAt = job.NextAttemptAt = null;
        job.ConcurrencyToken = Guid.NewGuid().ToString("N");
        if (existing is null) await jobs.AddAsync(job, ct);
        else jobs.Update(job);
        return true;
    }
}
