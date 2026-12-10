using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

/// <summary>
/// Toàn bộ kiểm của bài đọc tĩnh truyện một bé (quyền đọc, người cấp, gói chuẩn bị, context/consent của bé,
/// GrayZone, gói media đã xác nhận và đủ). Phiên đọc dùng đúng cửa này khi mở để không lỏng hơn bài đọc tĩnh.
/// </summary>
public interface IParentManualReadingAuthority
{
    Task AuthorizeAsync(int childId, int grantId, CancellationToken ct);
}

public sealed class ParentManualGrantReader(IUnitOfWork uow, IChildProfileAccessGuard guard, ParentManualAuthoringPolicy policy)
{
    public async Task<ParentStoryOperation> AuthorizeGrantAsync(
        int childId, ParentStoryOperation grant, Story story, CancellationToken ct)
    {
        if (grant.IsDeleted || grant.Kind != "FamilyConfirmation" || grant.RevokedAt.HasValue || grant.ParentStoryPackageId.HasValue)
            throw new NotFoundException("Family confirmation", grant.Id);
        if (grant.ChildProfileId != childId)
            throw new NotFoundException("Family confirmation", grant.Id);
        if (!string.IsNullOrWhiteSpace(grant.ResultJson))
        {
            var decision = JsonSerializer.Deserialize<ParentFamilyConfirmationDto>(grant.ResultJson, ParentPackageContext.Json);
            if (decision is not null && (decision.ChildProfileId != childId || decision.StoryId != grant.StoryId))
                throw new NotFoundException("Family confirmation", grant.Id);
        }
        if (story.IsDeleted || story.ArchivedAt.HasValue)
            throw new NotFoundException("Story", story.Id);

        await policy.AuthorizeAsync(grant.ActorUserId, story, ct);
        await guard.EnsureOwnerAsync(childId, grant.ActorUserId, ct);
        var issuer = await uow.Repository<UserAccount>().GetByIdAsync(grant.ActorUserId, ct);
        if (issuer is null || issuer.IsDeleted || issuer.Status != AccountStatus.Active || issuer.LockedUntil > DateTime.UtcNow)
            throw new ForbiddenException("GRANT_ISSUER_INACTIVE");
        return grant;
    }

    public async Task<ParentStoryOperation?> FindActiveAsync(
        int childId, int storyId, int storyVersionId, CancellationToken ct)
    {
        var grants = await uow.Repository<ParentStoryOperation>().FindAsync(
            x => x.ChildProfileId == childId
                 && x.StoryId == storyId
                 && x.StoryVersionId == storyVersionId
                 && x.Kind == "FamilyConfirmation"
                 && x.ParentStoryPackageId == null
                 && x.RevokedAt == null
                 && !x.IsDeleted,
            cancellationToken: ct);
        return grants.OrderByDescending(x => x.Id).FirstOrDefault();
    }

    public async Task<ParentStoryOperation?> FindLatestActiveForStoryAsync(
        int childId, int storyId, CancellationToken ct)
    {
        var grants = await uow.Repository<ParentStoryOperation>().FindAsync(
            x => x.ChildProfileId == childId
                 && x.StoryId == storyId
                 && x.Kind == "FamilyConfirmation"
                 && x.ParentStoryPackageId == null
                 && x.RevokedAt == null
                 && !x.IsDeleted,
            cancellationToken: ct);
        return grants.OrderByDescending(x => x.Id).FirstOrDefault();
    }

    public async Task<ParentStoryOperation> AuthorizeForReadingAsync(
        int childId, ParentStoryOperation grant, Story story, StoryVersion version, CancellationToken ct)
    {
        try
        {
            await AuthorizeGrantAsync(childId, grant, story, ct);
        }
        catch (NotFoundException)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }

        if (story.ChildProfileId != childId || story.ArchivedAt.HasValue || version.IsDeleted || version.StoryId != story.Id)
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);

        await GrayZoneGate.EnsureCanContinueAsync(uow, story, version, ct);

        var hasScenes = await uow.Repository<StoryScene>().ExistsAsync(
            x => x.StoryVersionId == version.Id && !x.IsDeleted, ct);
        if (!hasScenes)
            throw new ConflictException("FAMILY_STORY_TEXT_ONLY", "FAMILY_STORY_TEXT_ONLY");

        if (!MediaPackageConfirmation.IsConfirmed(version))
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);

        return grant;
    }

    internal static async Task EnsureParentStoryGrantAsync(IUnitOfWork uow, ReadingSession session, CancellationToken ct)
    {
        if (session.ParentStoryPackageId.HasValue) return;

        var story = await uow.Repository<Story>().GetByIdAsync(session.StoryId, ct);
        if (story is null || !ParentStoryContext.IsEditorStory(story)) return;

        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var version = await uow.Repository<StoryVersion>().GetByIdAsync(versionId, ct);
        if (version is null || version.IsDeleted || version.StoryId != story.Id || story.ArchivedAt.HasValue)
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);

        var guard = new ChildProfileAccessGuard(uow);
        var reader = new ParentManualGrantReader(uow, guard, new ParentManualAuthoringPolicy(uow, guard));
        var grant = await reader.FindActiveAsync(session.ChildProfileId, session.StoryId, versionId, ct)
                    ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);

        try
        {
            await reader.AuthorizeGrantAsync(session.ChildProfileId, grant, story, ct);
        }
        catch (NotFoundException)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }

        await GrayZoneGate.EnsureCanContinueAsync(uow, story, version, ct);
        if (!MediaPackageConfirmation.IsConfirmed(version))
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        await EnsureChildContextUnchangedAsync(uow, guard, story, version, ct);
    }

    /// <summary>Consent/context của bé phải còn đúng như lúc phụ huynh tạo media; thiếu hoặc đã đổi thì dừng phiên.</summary>
    private static async Task EnsureChildContextUnchangedAsync(
        IUnitOfWork uow, IChildProfileAccessGuard guard, Story story, StoryVersion version, CancellationToken ct)
    {
        var contexts = await uow.Repository<MediaContext>().FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
        var context = contexts.OrderByDescending(x => x.Revision).FirstOrDefault()
                      ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        try
        {
            using var json = JsonDocument.Parse(context.ContextJson);
            var accepted = json.RootElement.GetProperty("storyFacts").GetProperty("acceptedContext").GetRawText();
            await new ParentAssistanceAccessPolicy(uow, guard).ValidateContextAsync(story, accepted, ct);
        }
        catch (Exception ex) when (ex is AppException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }
    }
}
