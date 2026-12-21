using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorAuthoring.Services;

public sealed class CreatorManualListeningService(IUnitOfWork uow, ListeningInteractionGenerator generator,
    IAIStoryInputService input, ITokenQuotaService? tokenQuota = null,
    StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService? aiActivity = null)
{
    // The original listening flow did not set a reading level. The new output modes always do.
    internal static bool UsesLegacyListening(Story? story) => story is
    {
        Scope: StoryScope.Creator, Source: StorySource.Manual, OutputMode: StoryOutputMode.ReadingMediaOnly,
        ReadingLevel: null, ListeningTargetAge: not null, ExperienceMode: not "reading"
    };

    public async Task<ManualListeningStatusDto> GetStatusAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version, scope) = await LoadAsync(userId, storyId, ct);
        return await StatusAsync(story, version, scope, ct);
    }

    public async Task<ManualListeningStatusDto> GenerateAsync(int userId, int storyId,
        ListeningInteractionType type, CancellationToken ct = default)
    {
        var (story, version, scope) = await LoadAsync(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        if (story.Status != StoryStatus.Draft) throw new ConflictException("INVALID_STORY_STATUS");
        if (!ListeningInteractionPlanner.HasRoomForFullSet(scope.Blocks, scope.Plan))
            throw new ConflictException("LISTENING_PLAN_INFEASIBLE");
        if (scope.Plan.Items.All(x => x.Type != type)) throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
        if (!await HasTypeAsync(version.Id, type, scope.TargetAge, ct))
        {
            var held = await AdmitAndHoldAsync(story, ct);
            try
            {
                var result = await generator.GenerateAsync(scope, type, $"creator-manual-{storyId}-a{scope.TargetAge}", ct);
                await uow.BeginTransactionAsync(ct);
                try
                {
                    await uow.AcquireTransactionLockAsync(storyId, ct);
                    var current = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
                        x => x.Id == version.Id && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
                    if (current is null || current.Content != version.Content)
                        throw new ConflictException("STALE_STORY_VERSION");
                    await CreatorPublicationGuard.EnsureWritableAsync(uow, storyId, current.Id, ct, contentMutation: true);
                    var currentStory = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId, cancellationToken: ct);
                    if (currentStory?.Status != StoryStatus.Draft)
                        throw new ConflictException("INVALID_STORY_STATUS");
                    if (!await HasTypeAsync(version.Id, type, scope.TargetAge, ct))
                    {
                        await generator.InsertAsync(version.Id, result.Drafts, ct, targetAge: scope.TargetAge);
                        await uow.SaveChangesAsync(ct);
                    }
                    await uow.CommitTransactionAsync(ct);
                }
                catch
                {
                    await uow.RollbackTransactionAsync(CancellationToken.None);
                    throw;
                }
            }
            catch
            {
                // Lần sinh đầu của truyện bị lỗi thì trả lượt đã giữ và nhả suất AI đang chiếm.
                if (held) await ReleaseAsync(story);
                throw;
            }
        }
        return await StatusAsync(story, version, scope, ct);
    }

    /// <summary>Như bước xác nhận nội dung: nhận suất AI của tài khoản rồi giữ 1 lượt cho truyện, trong một transaction ngắn. True nếu lượt được giữ mới ở lần này.</summary>
    private async Task<bool> AdmitAndHoldAsync(Story story, CancellationToken ct)
    {
        if (tokenQuota is null && aiActivity is null) return false;
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireAccountAiActivityLockAsync(story.AuthorUserId, ct);
            await uow.AcquireTransactionLockAsync(story.Id, ct);
            if (aiActivity is not null)
            {
                await aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, ct);
                uow.Repository<Story>().Update(story);
            }
            var held = tokenQuota is not null && await tokenQuota.HoldStoryCreditOnceAsync(story.Id, ct);
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            return held;
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task ReleaseAsync(Story story)
    {
        try
        {
            await uow.BeginTransactionAsync(CancellationToken.None);
            try
            {
                await uow.AcquireAccountAiActivityLockAsync(story.AuthorUserId, CancellationToken.None);
                await uow.AcquireTransactionLockAsync(story.Id, CancellationToken.None);
                var current = await uow.Repository<Story>().FirstOrDefaultAsync(
                    x => x.Id == story.Id, cancellationToken: CancellationToken.None);
                if (current?.Status != StoryStatus.MediaProcessing)
                {
                    if (tokenQuota is not null) await tokenQuota.ReleaseStoryCreditAsync(story.Id, CancellationToken.None);
                    if (aiActivity is not null) await aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, CancellationToken.None);
                    await uow.SaveChangesAsync(CancellationToken.None);
                }
                await uow.CommitTransactionAsync(CancellationToken.None);
            }
            catch
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
        }
        catch
        {
            // Không che lỗi sinh gốc; lượt giữ dở sẽ được ReleaseStaleHolds dọn.
        }
    }

    private async Task<(Story Story, StoryVersion Version, ListeningScope Scope)> LoadAsync(
        int userId, int storyId, CancellationToken ct)
    {
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId && !x.IsDeleted,
            cancellationToken: ct) ?? throw new NotFoundException("Story", storyId);
        if (story.Scope != StoryScope.Creator || story.Source != StorySource.Manual)
            throw new NotFoundException("Story", storyId);
        await MediaStoryAccess.AuthorizeCreatorAsync(uow, story, userId, ct);
        if (!UsesLegacyListening(story) || !ListeningAgeSets.HasOwnSet(story.ListeningTargetAge))
            throw new ConflictException("MANUAL_LISTENING_NOT_ENABLED");
        var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        if (version is null || string.IsNullOrWhiteSpace(version.Content))
            throw new ConflictException("MANUAL_CONTENT_REQUIRED");
        var context = await input.ResolveCreatorSnapshotAsync(userId, story.AgeBand, story.ReadingLevel ?? 2,
            story.Language, ct);
        return (story, version, ListeningInteractionGenerator.CreateScope(version, context, story.ListeningTargetAge!.Value));
    }

    private async Task<ManualListeningStatusDto> StatusAsync(Story story, StoryVersion version,
        ListeningScope scope, CancellationToken ct)
    {
        var saved = await generator.LoadSavedAsync(version.Id, ct, targetAge: scope.TargetAge);
        var types = scope.Plan.ItemsWithSaved(saved.Select(x => x.Type).ToHashSet()).Select(x => new ManualListeningTypeDto(x.Type.ToString(),
            saved.Any(row => row.Type == x.Type))).ToArray();
        // Loại truyện không làm được thì bỏ qua; truyện ít đoạn vẫn phải viết thêm, trừ bộ đã đủ từ trước.
        var canGenerate = ListeningInteractionPlanner.HasRoomForFullSet(scope.Blocks, scope.Plan);
        var complete = (canGenerate || types.Length >= ListeningInteractionPlanner.SetSize(scope.TargetAge)) && types.All(x => x.Done) && (await generator.InspectAsync(scope, ct)).Valid;
        return new(story.Id, version.Id, scope.TargetAge, types, complete, scope.Plan.ShortfallReason) { CanGenerate = canGenerate };
    }

    private Task<bool> HasTypeAsync(int versionId, ListeningInteractionType type, int age, CancellationToken ct) =>
        uow.Repository<ListeningInteraction>().ExistsAsync(x => x.StoryVersionId == versionId &&
            x.ParentStoryPackageId == null && x.Type == type && x.TargetAge == age && !x.IsDeleted, ct);
}
