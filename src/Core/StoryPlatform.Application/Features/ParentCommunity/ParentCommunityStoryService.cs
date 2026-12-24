using System.Security.Cryptography;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorAssistance.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentCommunity;

public sealed class ParentCommunityStoryService(
    IUnitOfWork uow, CreatorAuthoringOptions options, IAuditLogWriter audit, IPublicStorySubmissionService submissions,
    IStoryCoverResolver? covers = null)
    : IParentCommunityStoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<CommunityShareDto> CreateAsync(int userId, CreateCommunityShareRequest request, CancellationToken ct = default)
    {
        if (request.SourceStoryId <= 0) throw new BadRequestException("Mã truyện gốc không hợp lệ.");
        var operationId = Required(request.OperationId, 100, "OperationId");
        var description = Required(request.Description, 1000, "Mô tả");
        var sourceDeclaration = Required(request.SourceDeclaration, 2000, "Khai báo nguồn");
        var rightsDeclaration = Required(request.RightsDeclaration, 2000, "Khai báo quyền sử dụng");
        EnsureNoContactInfo(description);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { kind = "community-share", request.SourceStoryId, description, sourceDeclaration, rightsDeclaration }, JsonOptions)));

        await uow.BeginTransactionAsync(ct);
        try
        {
            // Khóa tài khoản trước, truyện gốc sau: hai lệnh song song phải xếp hàng rồi mới kiểm bản đã có.
            await uow.AcquireTransactionLockAsync(-userId, ct);
            await uow.AcquireTransactionLockAsync(request.SourceStoryId, ct);
            await RequireParentAsync(userId, ct);

            var stories = uow.Repository<Story>();
            var prior = await stories.FirstOrDefaultAsync(
                x => x.AuthorUserId == userId && x.CreateOperationId == operationId, cancellationToken: ct);
            if (prior is not null)
            {
                if (prior.CreateRequestHash != hash) throw new ConflictException("OperationId đã được dùng cho yêu cầu khác.");
                var replay = (await MapAsync([prior], ct))[0];
                await uow.CommitTransactionAsync(ct);
                return replay;
            }

            var (source, version) = await RequireSourceAsync(userId, request.SourceStoryId, ct);
            await EnsureNotSharedAsync(userId, source.Id, ct);

            var share = new Story
            {
                Scope = StoryScope.Creator,
                Source = StorySource.Manual,
                SourceStoryId = source.Id,
                ChildProfileId = null,
                AuthorUserId = userId,
                Title = version.Title,
                Description = description,
                Content = version.Content,
                Genre = source.Genre,
                Language = source.Language,
                AgeBand = source.AgeBand,
                TargetAge = source.TargetAge,
                ReadingLevel = source.ReadingLevel,
                ExperienceMode = "reading",
                OutputMode = StoryOutputMode.ReadingMediaOnly,
                Status = StoryStatus.Draft,
                IsPublished = false,
                AuthoringLastVersionNo = 1,
                CreateOperationId = operationId,
                CreateRequestHash = hash
            };
            await stories.AddAsync(share, ct);
            await uow.SaveChangesAsync(ct);
            await uow.Repository<StoryVersion>().AddAsync(new StoryVersion
            {
                StoryId = share.Id,
                VersionNo = 1,
                IsCurrent = true,
                EditType = VersionEditType.HumanEdited,
                EditorUserId = userId,
                Title = version.Title,
                Content = version.Content,
                AudienceRevision = share.AudienceRevision,
                AuthoringMetadata = new StoryVersionAuthoringMetadata
                {
                    StoryId = share.Id,
                    AuthoringOrigin = "Write",
                    AssistanceProvenanceJson = JsonSerializer.Serialize(new AssistanceProvenance(1, [], null, null), JsonOptions),
                    SourceDeclaration = sourceDeclaration,
                    RightsDeclaration = rightsDeclaration
                }
            }, ct);
            await uow.SaveChangesAsync(ct);

            var result = (await MapAsync([share], ct))[0];
            share.CreateResponseJson = JsonSerializer.Serialize(result, JsonOptions);
            stories.Update(share);
            await audit.LogAsync(userId, "ParentCommunityShareCreated", nameof(Story), share.Id, null,
                new { storyId = share.Id, sourceStoryId = source.Id }, ct);
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    public async Task<PagedResult<CommunityShareDto>> ListAsync(
        int userId, int? sourceStoryId, int pageIndex, int pageSize, CancellationToken ct = default)
    {
        await RequireParentAsync(userId, ct);
        if (pageIndex < 1 || pageSize is < 1 or > 100) throw new BadRequestException("Phân trang không hợp lệ.");
        var (items, total) = await uow.Repository<Story>().GetPagedAsync(pageIndex, pageSize,
            x => x.AuthorUserId == userId && x.Scope == StoryScope.Creator && x.WorkspaceRemovedAt == null
                 && (sourceStoryId == null || x.SourceStoryId == sourceStoryId),
            q => q.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id), cancellationToken: ct);
        return new PagedResult<CommunityShareDto>(await MapAsync(items, ct), total, pageIndex, pageSize);
    }

    public Task<PublicStorySubmissionResultDto> SubmitAsync(
        int userId, int storyId, SubmitCommunityShareRequest request, CancellationToken ct = default) =>
        submissions.SubmitForParentAsync(userId, new SubmitPublicStoryRequestDto
        {
            StoryId = storyId, StoryVersionId = request.StoryVersionId, ContentCategoryIds = request.ContentCategoryIds ?? []
        }, new ParentPublishConsent(request.ConsentToPublish, request.AcknowledgePersonalInfo), ct);

    /// <summary>
    /// Sửa phần giới thiệu khi bản chia sẻ chưa công khai và không có yêu cầu đang mở. Giới thiệu nằm trên truyện nên sửa được
    /// cả sau khi rút yêu cầu; moderator luôn đọc bản hiện tại và lần gửi sau vẫn quét lại thông tin riêng.
    /// </summary>
    public async Task<CommunityShareDto> UpdateDescriptionAsync(
        int userId, int storyId, UpdateCommunityShareDescriptionRequest request, CancellationToken ct = default)
    {
        var description = Required(request.Description, 1000, "Mô tả");
        EnsureNoContactInfo(description);
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            await RequireParentAsync(userId, ct);
            var story = await uow.Repository<Story>().FirstOrDefaultAsync(
                x => x.Id == storyId && x.AuthorUserId == userId && x.Scope == StoryScope.Creator, cancellationToken: ct)
                ?? throw new NotFoundException("Story", storyId);
            await CreatorPublicationGuard.EnsureWritableAsync(uow, storyId, null, ct, allowSubmittedVersion: true);
            story.Description = description;
            uow.Repository<Story>().Update(story);
            await audit.LogAsync(userId, "ParentCommunityShareDescriptionUpdated", nameof(Story), storyId, null, new { storyId }, ct);
            await uow.SaveChangesAsync(ct);
            var result = (await MapAsync([story], ct))[0];
            await uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    public async Task<PersonalInfoReportDto> GetPersonalInfoAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await RequireParentAsync(userId, ct);
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(
            x => x.Id == storyId && x.AuthorUserId == userId && x.Scope == StoryScope.Creator
                 && x.TrashedAt == null && x.WorkspaceRemovedAt == null, cancellationToken: ct)
            ?? throw new NotFoundException("Story", storyId);
        var version = await CurrentVersionAsync(storyId, ct) ?? throw new NotFoundException("Current story version");
        return await CommunitySharePrivacy.ScanAsync(uow, story, version, ct);
    }

    private async Task<(Story Story, StoryVersion Version)> RequireSourceAsync(int userId, int sourceId, CancellationToken ct)
    {
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(
            x => x.Id == sourceId && x.AuthorUserId == userId && x.Scope == StoryScope.Parent, cancellationToken: ct);
        if (story is null || story.TrashedAt != null || (story.ChildProfileId is not null
                && !await ChildOwnership.IsOwnerAsync(uow, story.ChildProfileId, userId, ct)))
            throw new NotFoundException("Story", sourceId);

        var version = await CurrentVersionAsync(sourceId, ct);
        if (story.ArchivedAt != null || story.Status == StoryStatus.Rejected
            || (story.Status != StoryStatus.Ready && !ParentStoryContext.IsEditorStory(story))
            || version is null || string.IsNullOrWhiteSpace(version.Title) || string.IsNullOrWhiteSpace(version.Content)
            || version.Content.Length > options.MaximumContentCharacters)
            throw new ConflictException("Truyện chưa hoàn thành hoặc không còn dùng được nên chưa thể chia sẻ.",
                "COMMUNITY_SHARE_SOURCE_NOT_READY");
        return (story, version);
    }

    private async Task EnsureNotSharedAsync(int userId, int sourceId, CancellationToken ct)
    {
        var existing = await uow.Repository<Story>().FindAsync(
            x => x.SourceStoryId == sourceId && x.AuthorUserId == userId && x.Scope == StoryScope.Creator, cancellationToken: ct);
        if (existing.Any(StoryModerationPolicy.IsRemovedAndLocked))
            throw new ConflictException("Bản chia sẻ của truyện này đã bị gỡ và khóa nên không thể chia sẻ lại.", "COMMUNITY_SHARE_LOCKED");
        if (existing.Any(x => x.WorkspaceRemovedAt == null))
            throw new ConflictException("Truyện này đã có bản chia sẻ.", "COMMUNITY_SHARE_EXISTS");
    }

    private Task<StoryVersion?> CurrentVersionAsync(int storyId, CancellationToken ct) =>
        uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent, cancellationToken: ct);

    private async Task RequireParentAsync(int userId, CancellationToken ct)
    {
        var user = await uow.Repository<UserAccount>().GetByIdAsync(userId, ct);
        if (!CommunityAuthorAccess.IsActiveAuthor(user, DateTime.UtcNow) || user.Role != UserRole.User)
            throw new ForbiddenException("Chỉ tài khoản phụ huynh đang hoạt động mới chia sẻ được truyện của gia đình.");
    }

    private async Task<List<CommunityShareDto>> MapAsync(IReadOnlyList<Story> stories, CancellationToken ct)
    {
        if (stories.Count == 0) return [];
        var ids = stories.Select(x => x.Id).ToList();
        var versions = (await uow.Repository<StoryVersion>().FindAsync(x => ids.Contains(x.StoryId) && x.IsCurrent, cancellationToken: ct))
            .ToDictionary(x => x.StoryId);
        var items = (await uow.Repository<ModerationItem>().FindAsync(x => x.StoryId != null && ids.Contains(x.StoryId.Value)
                && (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.ContentReport
                    || x.ItemType == ModerationItemType.PublicStoryRemoval), cancellationToken: ct))
            .ToLookup(x => x.StoryId!.Value);
        var sceneCovers = stories.Select(x => x.CoverImageUrl).Where(StoryCover.IsSceneRef).ToList();
        var resolve = covers is not null && sceneCovers.Count > 0 ? await covers.ResolveAsync(sceneCovers, ct) : null;

        return stories.Select(story =>
        {
            var locked = StoryModerationPolicy.IsRemovedAndLocked(story);
            var open = items[story.Id].Where(x => x.ItemType == ModerationItemType.PublicStoryReview
                    && x.Status is ModerationItemStatus.Pending or ModerationItemStatus.Claimed)
                .MaxBy(x => x.Id);
            var removalPending = items[story.Id].Any(x => x.ItemType == ModerationItemType.PublicStoryRemoval
                    && x.Status is ModerationItemStatus.Pending or ModerationItemStatus.Claimed);
            var latest = items[story.Id].Where(x => x.ItemType != ModerationItemType.PublicStoryRemoval && x.DecidedAt != null && x.Status is ModerationItemStatus.Approved
                    or ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected or ModerationItemStatus.Archived)
                .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
            return new CommunityShareDto(story.Id, story.SourceStoryId, story.Title ?? string.Empty,
                resolve is not null && StoryCover.IsSceneRef(story.CoverImageUrl) ? resolve(story.CoverImageUrl) : story.CoverImageUrl,
                story.Status.ToString(),
                (versions.GetValueOrDefault(story.Id)?.Moderation.ReviewStatus ?? VersionReviewStatus.None).ToString(),
                story.IsPublished && !locked, locked, story.TrashedAt != null, open?.Id,
                latest is null or { Status: ModerationItemStatus.Approved } ? null : latest.DecisionReason, story.CreatedAt, removalPending);
        }).ToList();
    }

    private static void EnsureNoContactInfo(string description)
    {
        if (PersonalInfoScanner.ContainsContactInfo(description))
            throw new ConflictException(CommunitySharePrivacy.BlockedMessage, CommunitySharePrivacy.BlockedCode);
    }

    private static string Required(string? value, int maxLength, string label)
    {
        value = value?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Length > maxLength)
            throw new BadRequestException($"{label} cần từ 1 đến {maxLength} ký tự.");
        return value;
    }
}
