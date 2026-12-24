using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.Stories.Interfaces;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ManualAuthoring.Services;

public partial class ManualAuthoringService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IUnitOfWork _uow;
    private readonly CreatorAuthoringOptions _options;
    private readonly IImportPreviewProtector _previews;
    private readonly IManualAuthoringPolicy _policy;
    private readonly IStoryCoverResolver? _covers;
    private readonly StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService _aiActivity;

    public ManualAuthoringService(IUnitOfWork uow, CreatorAuthoringOptions options,
        IImportPreviewProtector previews, IManualAuthoringPolicy policy, IStoryCoverResolver? covers = null,
        StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService? aiActivity = null)
    {
        _uow = uow;
        _options = options;
        _previews = previews;
        _policy = policy;
        _covers = covers;
        _aiActivity = aiActivity ?? new StoryPlatform.Application.Features.AiActivity.Services.AccountAiActivityService(uow);
    }

    public Task<CreatorDraftDto> CreateDraftAsync(int userId, CreateCreatorDraftRequest request, CancellationToken ct = default) =>
        CreateDraftWithContextAsync(userId, request, null, ct);

    public Task<CreatorDraftDto> CreateDraftWithContextAsync(int userId, CreateCreatorDraftRequest request, ManualDraftContext? context, CancellationToken ct = default) =>
        CommandAsync(userId, 0, "create-manual", request.OperationId, context is null ? request : new { request, context }, async _ =>
        {
            // Phụ huynh chỉ có truyện Scope Creator qua luồng chia sẻ, không tạo thẳng bản nháp Creator.
            if (_policy.Scope == StoryScope.Creator && !await _uow.Repository<UserAccount>().ExistsAsync(
                    x => x.Id == userId && x.Role == UserRole.ContentCreator, ct))
                throw new ForbiddenException("Chỉ nhà sáng tạo nội dung được tạo bản nháp này.");
            var language = Limited(request.Language, 10, "Ngôn ngữ");
            string ageBand;
            if (request.Age is int age)
            {
                if (age is < 6 or > 10)
                    throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
                var expectedBand = age <= 8 ? "6-8" : "9-10";
                if (!string.IsNullOrWhiteSpace(request.AgeBand) &&
                    !string.Equals(request.AgeBand.Trim(), expectedBand, StringComparison.Ordinal))
                    throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
                ageBand = expectedBand;
            }
            else
            {
                ageBand = Limited(request.AgeBand, 20, "Nhóm tuổi");
            }
            if (!_options.SupportedLanguages.Contains(language, StringComparer.Ordinal) ||
                !_options.SupportedAgeBands.Contains(ageBand, StringComparer.Ordinal))
                throw new BadRequestException("Ngôn ngữ hoặc nhóm tuổi không được hỗ trợ.");
            if (request.ExperienceMode is not ("reading" or "listening" or "combined"))
                throw new BadRequestException("Chế độ trải nghiệm không hợp lệ.");
            var isCreator = _policy.Scope == StoryScope.Creator;
            var hasExplicitOutputMode = isCreator && !string.IsNullOrWhiteSpace(request.OutputMode);
            var legacyListening = isCreator && !hasExplicitOutputMode && request.ExperienceMode != "reading";
            var outputMode = hasExplicitOutputMode
                ? StoryOutputModeContract.Parse(request.OutputMode)
                : StoryOutputMode.ReadingMediaOnly;
            if (request.ReadingLevel is int requestedLevel && requestedLevel is < 1 or > 5)
                throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
            if ((outputMode == StoryOutputMode.Learning || legacyListening) && request.Age is null)
                throw new BadRequestException("MANUAL_AGE_REQUIRED");
            var readingLevel = request.ReadingLevel ?? (request.Age is int resolvedAge
                ? Math.Clamp(resolvedAge - 5, 1, 5)
                : (ageBand == "9-10" ? 4 : 2));
            int? validatedSourceStoryId = null;
            if (request.SourceStoryId.HasValue)
            {
                if (!isCreator)
                    throw new BadRequestException("SOURCE_STORY_INVALID");
                await _uow.AcquireTransactionLockAsync(request.SourceStoryId.Value, ct);
                var sourceStory = await StoryPlatform.Application.Features.Moderation.StoryIdeaReusePolicy
                    .ValidateSourceStoryAsync(_uow, userId, request.SourceStoryId.Value, ct);
                validatedSourceStoryId = sourceStory.Id;
            }
            var story = new Story
            {
                Scope = _policy.Scope,
                Source = StorySource.Manual,
                SourceStoryId = validatedSourceStoryId,
                CreateOperationId = request.OperationId,
                ChildProfileId = null,
                AuthorUserId = userId,
                Title = Limited(request.Title, 200, "Tên truyện"),
                Description = Limited(request.Description, 1000, "Mô tả"),
                Genre = Limited(request.Genre, 50, "Thể loại"),
                Language = language,
                AgeBand = ageBand,
                ListeningTargetAge = hasExplicitOutputMode || legacyListening ? request.Age : null,
                TargetAge = _policy.Scope == StoryScope.Creator ? request.Age : null,
                ReadingLevel = hasExplicitOutputMode ? readingLevel : null,
                ExperienceMode = request.ExperienceMode,
                OutputMode = outputMode,
                Status = StoryStatus.Draft,
                IsPublished = false
            };
            await _policy.InitializeAsync(userId, story, context, ct);
            await _uow.Repository<Story>().AddAsync(story, ct);
            await _uow.SaveChangesAsync(ct);
            await AuditAsync(userId, "creator_manual_draft_created", nameof(Story), story.Id, null, new { story.Scope }, ct);
            return await ToDraftAsync(story, ct);
        }, ct);

    public async Task<PagedResult<CreatorDraftDto>> GetMineAsync(int userId, int pageIndex, int pageSize, CancellationToken ct = default)
    {
        await RequireCreatorAsync(userId, ct);
        if (pageIndex < 1 || pageSize is < 1 or > 100) throw new BadRequestException("Phân trang không hợp lệ.");
        var rows = await _uow.Repository<Story>().GetPagedAsync(pageIndex, pageSize,
            _policy.VisibleStories(userId),
            q => q.OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt), cancellationToken: ct);
        foreach (var row in rows.Items)
        {
            await _policy.AuthorizeAsync(userId, row, ct);
        }
        var drafts = await ToDraftsAsync(rows.Items, ct);
        return new PagedResult<CreatorDraftDto>(drafts, rows.TotalCount, pageIndex, pageSize);
    }

    public async Task<CreatorDraftDto> GetDraftAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await RequireCreatorAsync(userId, ct);
        return await ToDraftAsync(await RequireStoryAsync(userId, storyId, ct), ct);
    }

    /// <summary>
    /// Creator đặt/đổi tuổi cụ thể của truyện mình đã tạo. Chỉ được thu hẹp trong nhóm tuổi hiện tại (đối tượng đã được duyệt),
    /// không đổi nhóm tuổi nên không cần duyệt lại; bị chặn khi truyện đã có bộ nghe riêng theo tuổi.
    /// </summary>
    public async Task<CreatorDraftDto> UpdateTargetAgeAsync(int userId, int storyId, UpdateCreatorTargetAgeRequest request, CancellationToken ct = default)
    {
        if (_policy.Scope != StoryScope.Creator) throw new BadRequestException("CREATOR_ONLY");
        await RequireCreatorAsync(userId, ct);
        var story = await RequireStoryAsync(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        if (story.IsPublished || story.Status == StoryStatus.Rejected)
            throw new ConflictException("CREATOR_PUBLICATION_LOCKED", "CREATOR_PUBLICATION_LOCKED");
        var inBand = story.AgeBand == "6-8" ? request.Age is >= 6 and <= 8 : story.AgeBand == "9-10" && request.Age is >= 9 and <= 10;
        if (!inBand) throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
        if (story.ListeningTargetAge.HasValue && story.ListeningTargetAge != request.Age)
            throw new ConflictException("TARGET_AGE_LOCKED", "TARGET_AGE_LOCKED");
        if (story.TargetAge != request.Age)
        {
            story.TargetAge = request.Age;
            _uow.Repository<Story>().Update(story);
            await _uow.SaveChangesAsync(ct);
        }
        return await ToDraftAsync(story, ct);
    }

    public Task<CreatorContentSavedDto> SaveContentAsync(int userId, int storyId, SaveCreatorContentRequest request, CancellationToken ct = default) =>
        CommandAsync(userId, storyId, "save-manual", request.OperationId, request, async story =>
        {
            await CheckSourceAsync(story!, request, ct);
            var assistance = await ValidateAssistanceAsync(userId, story!, request, ct);
            return await AddVersionAsync(userId, story!, new StoryVersion
            {
                Title = Limited(request.Title, 200, "Tên truyện"),
                Content = Content(request.Content, false),
                EditType = VersionEditType.HumanEdited,
                AuthoringMetadata = new StoryVersionAuthoringMetadata
                {
                    AuthoringOrigin = "Write",
                    AssistanceProvenanceJson = assistance,
                    SourceDeclaration = Limited(request.SourceDeclaration, 2000, "Nguồn"),
                    RightsDeclaration = Limited(request.RightsDeclaration, 2000, "Quyền sử dụng")
                }
            }, "creator_manual_content_saved", ct);
        }, ct);

    public async Task<IReadOnlyList<CreatorVersionDto>> GetVersionsAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await RequireCreatorAsync(userId, ct);
        await RequireStoryAsync(userId, storyId, ct);
        var versions = await _uow.Repository<StoryVersion>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct);
        var numbers = await VersionNumbersAsync(storyId, ct);
        return PublicVersionNumbers.OnePerNumber(versions, numbers).Select(x => ToVersion(x, numbers)).ToList();
    }

    public async Task<CreatorVersionDto> GetVersionAsync(int userId, int storyId, int versionId, CancellationToken ct = default)
    {
        await RequireCreatorAsync(userId, ct);
        await RequireStoryAsync(userId, storyId, ct);
        var version = await RequireVersionAsync(storyId, versionId, ct);
        return ToVersion(version, await VersionNumbersAsync(storyId, ct));
    }

    public Task<CreatorContentSavedDto> RestoreVersionAsync(int userId, int storyId, RestoreCreatorVersionRequest request, CancellationToken ct = default) =>
        CommandAsync(userId, storyId, "restore", request.OperationId, request, async story =>
        {
            await CheckSourceAsync(story!, request, ct);
            var source = await RequireVersionAsync(storyId, request.SourceVersionId, ct);
            return await AddVersionAsync(userId, story!, new StoryVersion
            {
                Title = source.Title,
                Content = source.Content,
                EditType = VersionEditType.HumanEdited,
                RestoredFromVersionId = source.Id,
                AuthoringMetadata = new StoryVersionAuthoringMetadata
                {
                    AuthoringOrigin = "Restore",
                    SourceDeclaration = source.AuthoringMetadata.SourceDeclaration,
                    AssistanceProvenanceJson = RestoreAssistance(source),
                    RightsDeclaration = source.AuthoringMetadata.RightsDeclaration,
                    ImportFileName = source.AuthoringMetadata.ImportFileName,
                    ImportSourceHash = source.AuthoringMetadata.ImportSourceHash
                }
            }, "creator_content_restored", ct);
        }, ct);

    private async Task<CreatorContentSavedDto> AddVersionAsync(int userId, Story story, StoryVersion version, string action, CancellationToken ct)
    {
        var current = await CurrentVersionAsync(story.Id, ct);
        version.StoryId = story.Id;
        version.BaseVersionId = current?.Id;
        version.AuthoringMetadata.AssistanceProvenanceJson ??= JsonSerializer.Serialize(
            new StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceProvenance(1, [], current?.Id, version.RestoredFromVersionId), JsonOptions);
        if (version.AuthoringMetadata.AssistanceProvenanceJson is not null)
        {
            var provenance = JsonSerializer.Deserialize<StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceProvenance>(version.AuthoringMetadata.AssistanceProvenanceJson, JsonOptions)!;
            version.AuthoringMetadata.AssistanceProvenanceJson = JsonSerializer.Serialize(provenance with { BaseVersionId = current?.Id }, JsonOptions);
        }
        var allVersions = await _uow.Repository<StoryVersion>().FindAsync(x => x.StoryId == story.Id, cancellationToken: ct);
        story.AuthoringLastVersionNo = Math.Max(story.AuthoringLastVersionNo, allVersions.Select(x => x.VersionNo).DefaultIfEmpty().Max());
        version.VersionNo = ++story.AuthoringLastVersionNo;
        version.AudienceRevision = story.AudienceRevision;
        version.EditorUserId = userId;
        version.IsCurrent = true;
        if (current is not null)
        {
            current.IsCurrent = false;
            _uow.Repository<StoryVersion>().Update(current);
            // Flush the old current flag before INSERT to satisfy the immediate unique index.
            await _uow.SaveChangesAsync(ct);
        }
        await _uow.Repository<StoryVersion>().AddAsync(version, ct);
        await _uow.SaveChangesAsync(ct);
        var restored = version.RestoredFromVersionId is { } restoredId ? await RequireVersionAsync(story.Id, restoredId, ct) : null;
        await ManualLearningCarryOver.CopyAsync(_uow, story, [restored, current], version, ct);
        story.Title = version.Title;
        story.Content = version.Content;
        if (story.Scope == StoryScope.Creator || StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story))
        {
            story.Status = StoryStatus.Draft;
            story.CoverImageUrl = null;
            // Retire failed work for the old version so Phase 5 cannot keep selecting it ahead of V2.
            var failedMedia = await _uow.Repository<StoryGenerationJob>().FindAsync(x => x.StoryId == story.Id &&
                x.Operation == GenerationJobOperation.GenerateMediaPackage && x.Status == GenerationJobStatus.Failed, cancellationToken: ct);
            foreach (var job in failedMedia)
            {
                job.Status = GenerationJobStatus.Cancelled;
                job.ErrorCode = "MANUAL_VERSION_SUPERSEDED";
                job.LeaseExpiresAt = null;
                job.CompletedAt = DateTime.UtcNow;
                _uow.Repository<StoryGenerationJob>().Update(job);
                job.ConcurrencyToken = Guid.NewGuid().ToString("N");
            }
        }
        story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
        story.UpdatedAt = DateTime.UtcNow;
        _uow.Repository<Story>().Update(story);
        await _uow.SaveChangesAsync(ct);
        await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, ct);
        await AuditAsync(userId, action, nameof(Story), story.Id,
            new { selectedVersionId = current?.Id }, new { selectedVersionId = version.Id, origin = version.AuthoringMetadata.AuthoringOrigin }, ct);
        return new CreatorContentSavedDto(await ToDraftAsync(story, ct), ToVersion(version, await VersionNumbersAsync(story.Id, ct)));
    }

    private async Task<T> CommandAsync<T>(int userId, int storyId, string kind, string operationId, object request,
        Func<Story?, Task<T>> action, CancellationToken ct)
    {
        if (userId <= 0 || storyId < 0 || (storyId == 0 && kind != "create-manual"))
            throw new BadRequestException("Mã định danh không hợp lệ.");
        if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 100)
            throw new BadRequestException("OperationId cần từ 1 đến 100 ký tự.");
        var hash = Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { kind, storyId, request }, JsonOptions)));
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAccountAiActivityLockAsync(userId, ct);
            await _uow.AcquireTransactionLockAsync(-userId, ct);
            if (storyId > 0) await _uow.AcquireTransactionLockAsync(storyId, ct);
            await RequireCreatorAsync(userId, ct);
            Story? story = null;
            string? receipt = null, priorHash = null;
            if (storyId == 0)
            {
                var created = await _uow.Repository<Story>().FirstOrDefaultAsync(x => x.AuthorUserId == userId && x.CreateOperationId == operationId, cancellationToken: ct);
                if (created is not null) await _policy.AuthorizeAsync(userId, created, ct);
                receipt = created?.CreateResponseJson;
                priorHash = created?.CreateRequestHash;
            }
            else
            {
                story = await RequireStoryAsync(userId, storyId, ct);
                if (_policy.Scope == StoryScope.Parent && await _uow.Repository<ParentStoryOperation>().ExistsAsync(
                    x => x.StoryId == storyId && x.ActorUserId == userId && x.OperationId == operationId, ct))
                    throw new ConflictException("OPERATION_ID_REUSED");
                var previous = await _uow.Repository<StoryAuthoringOperation>().FirstOrDefaultAsync(x => x.StoryId == storyId &&
                    x.OperationId == operationId && !x.IsDeleted, cancellationToken: ct);
                receipt = previous?.OperationResponseJson;
                priorHash = previous?.RequestHash;
            }
            if (priorHash is not null)
            {
                if (priorHash != hash) throw new ConflictException("OperationId đã được dùng cho yêu cầu khác.");
                var replay = JsonSerializer.Deserialize<T>(receipt ?? throw new InvalidOperationException("Missing operation receipt"), JsonOptions)
                    ?? throw new InvalidOperationException("Invalid operation receipt");
                await _uow.CommitTransactionAsync(ct);
                return replay;
            }
            if (story is not null) await _policy.EnsureWritableAsync(story, ct);
            var result = await action(story);
            var response = JsonSerializer.Serialize(result, JsonOptions);
            if (result is CreatorDraftDto draft)
            {
                var created = await _uow.Repository<Story>().GetByIdAsync(draft.StoryId, ct) ?? throw new InvalidOperationException();
                created.CreateOperationId = operationId;
                created.CreateRequestHash = hash;
                created.CreateResponseJson = response;
                // Already saved, so its generated ID is now permanent.
                _uow.Repository<Story>().Update(created);
            }
            else if (result is CreatorContentSavedDto saved)
            {
                await _uow.Repository<StoryAuthoringOperation>().AddAsync(new StoryAuthoringOperation
                {
                    StoryId = storyId,
                    StoryVersionId = saved.Version.VersionId,
                    ActorUserId = userId,
                    Kind = kind,
                    OperationId = operationId,
                    RequestHash = hash,
                    OperationResponseJson = response
                }, ct);
            }
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await _uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    private async Task RequireCreatorAsync(int userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (userId <= 0 || !await _uow.Repository<UserAccount>().ExistsAsync(x => x.Id == userId && !x.IsDeleted &&
            x.Status == AccountStatus.Active &&
            (!x.LockedUntil.HasValue || x.LockedUntil <= now), ct))
            throw new ForbiddenException("Tài khoản không hoạt động hoặc đang bị khóa.");
    }

    // Truyện riêng của phụ huynh không công khai nên vẫn đánh số theo từng lần lưu.
    private async Task<IReadOnlyDictionary<int, int>> VersionNumbersAsync(int storyId, CancellationToken ct) =>
        _policy.Scope == StoryScope.Creator
            ? await PublicVersionNumbers.LoadAsync(_uow, [storyId], ct)
            : new Dictionary<int, int>();

    private async Task<Story> RequireStoryAsync(int userId, int storyId, CancellationToken ct)
    {
        var story = await _uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story is null || story.IsDeleted || story.Scope != _policy.Scope || story.AuthorUserId != userId)
            throw new NotFoundException("Story", storyId);
        await _policy.AuthorizeAsync(userId, story, ct);
        return story;
    }
    private async Task<StoryVersion> RequireVersionAsync(int storyId, int versionId, CancellationToken ct) =>
        await _uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == versionId && x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException("StoryVersion", versionId);
    private Task<StoryVersion?> CurrentVersionAsync(int storyId, CancellationToken ct) =>
        _uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
    private async Task CheckSourceAsync(Story story, CreatorVersionCommand request, CancellationToken ct)
    {
        CheckRevision(story, request.RevisionToken);
        if (request.BaseVersionId != (await CurrentVersionAsync(story.Id, ct))?.Id)
            throw new ConflictException("Phiên bản nguồn đã thay đổi.");
    }
    private static void CheckRevision(Story story, string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token != story.AuthoringRevisionToken)
            throw new ConflictException("Bản nháp đã thay đổi.");
    }
    private string Content(string? content, bool requireNonEmpty)
    {
        content ??= string.Empty;
        if (content.Length > _options.MaximumContentCharacters)
            throw new BadRequestException("Nội dung vượt giới hạn cho phép.");
        if (requireNonEmpty && string.IsNullOrWhiteSpace(content)) throw new BadRequestException("Nội dung nhập không được để trống.");
        return content;
    }

    private static string Limited(string? value, int length, string label)
    {
        value ??= string.Empty;
        if (value.Length > length) throw new BadRequestException($"{label} vượt {length} ký tự.");
        return value.Trim();
    }

    private Task<AuditLog> AuditAsync(int userId, string action, string type, int entityId, object? before, object after, CancellationToken ct) =>
        _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorUserId = userId,
            Action = _policy.Scope == StoryScope.Parent ? action.Replace("creator_", "parent_", StringComparison.Ordinal) : action,
            EntityType = type,
            EntityId = entityId,
            BeforeState = before is null ? null : JsonSerializer.Serialize(before, JsonOptions),
            AfterState = JsonSerializer.Serialize(after, JsonOptions),
            OccurredAt = DateTime.UtcNow
        }, ct);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private async Task<CreatorDraftDto> ToDraftAsync(Story x, CancellationToken ct) =>
        (await ToDraftsAsync([x], ct))[0];

    private Task<List<CreatorDraftDto>> ToDraftsAsync(IReadOnlyList<Story> stories, CancellationToken ct) =>
        MapDraftsAsync(_uow, _covers, stories, ct);

    internal static async Task<List<CreatorDraftDto>> MapDraftsAsync(
        IUnitOfWork uow,
        StoryPlatform.Application.Features.Stories.Interfaces.IStoryCoverResolver? covers,
        IReadOnlyList<Story> stories,
        CancellationToken ct)
    {
        if (stories.Count == 0) return [];
        var storyIds = stories.Select(s => s.Id).Distinct().ToList();
        var versions = await uow.Repository<StoryVersion>().FindAsync(
            v => storyIds.Contains(v.StoryId) && !v.IsDeleted,
            cancellationToken: ct);
        var numbers = await PublicVersionNumbers.LoadAsync(uow, storyIds, ct);
        var byStory = versions.GroupBy(v => v.StoryId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var creatorStories = stories.Where(s => s.Scope == StoryScope.Creator).ToList();
        var creatorIds = creatorStories.Select(s => s.Id).ToList();
        var openItems = creatorIds.Count == 0 ? new List<ModerationItem>() :
            (await uow.Repository<ModerationItem>().FindAsync(m => m.StoryId.HasValue && creatorIds.Contains(m.StoryId.Value)
                && !m.IsDeleted && (m.ItemType == ModerationItemType.PublicStoryReview || m.ItemType == ModerationItemType.PublicStoryRemoval)
                && (m.Status == ModerationItemStatus.Pending || m.Status == ModerationItemStatus.Claimed), cancellationToken: ct)).ToList();
        var operationRepo = uow.Repository<ParentStoryOperation>();
        var deliveredByStory = operationRepo is null
            ? new Dictionary<int, int>()
            : (await operationRepo.FindAsync(
                    o => storyIds.Contains(o.StoryId) && o.Kind == "FamilyConfirmation" && !o.IsDeleted && o.RevokedAt == null,
                    cancellationToken: ct))
                .GroupBy(o => o.StoryId)
                .ToDictionary(g => g.Key, g => g.Select(o => o.ChildProfileId).Distinct().Count());
        var trashEligibility = creatorStories.Count == 0
            ? new Dictionary<int, StoryPlatform.Application.Features.CreatorAuthoring.Services.CreatorTrashEligibilityResult>()
            : await StoryPlatform.Application.Features.CreatorAuthoring.Services.CreatorStoryTrashPolicy.EvaluateBatchAsync(uow, creatorStories, ct);
        var sceneCovers = stories.Select(s => s.CoverImageUrl).Where(StoryCover.IsSceneRef).ToList();
        var resolveCover = covers is not null && sceneCovers.Count > 0
            ? await covers.ResolveAsync(sceneCovers, ct)
            : null;
        var aiCreatorIds = stories.Where(s => s.Scope == StoryScope.Creator && s.Source == StorySource.Ai).Select(s => s.Id).ToList();
        var savedInputStoryIds = new HashSet<int>();
        var requestRepo = uow.Repository<StoryGenerationRequest>();
        if (aiCreatorIds.Count > 0 && requestRepo is not null)
        {
            var requests = await requestRepo.FindAsync(
                r => aiCreatorIds.Contains(r.StoryId) && !r.IsDeleted
                     && r.Status == GenerationInputStatus.InputAccepted && r.AcceptedInputJson != null,
                cancellationToken: ct);
            foreach (var r in requests)
            {
                if (HasAcceptedTopic(r.AcceptedInputJson)) savedInputStoryIds.Add(r.StoryId);
            }
        }

        return stories.Select(x =>
        {
            byStory.TryGetValue(x.Id, out var storyVersions);
            var current = storyVersions?
                .Where(v => v.IsCurrent)
                .OrderByDescending(v => v.VersionNo)
                .FirstOrDefault();
            var latest = storyVersions?.OrderByDescending(v => v.VersionNo).FirstOrDefault();
            var lastVersionNo = x.Scope == StoryScope.Creator
                ? (latest is null ? 0 : numbers.GetValueOrDefault(latest.Id, latest.VersionNo))
                : x.AuthoringLastVersionNo;
            var cover = resolveCover is not null && StoryCover.IsSceneRef(x.CoverImageUrl)
                ? resolveCover(x.CoverImageUrl)
                : x.CoverImageUrl;
            var open = openItems.Where(m => m.StoryId == x.Id).OrderByDescending(m => m.Id).FirstOrDefault();
            var isCreator = x.Scope == StoryScope.Creator;
            var isLocked = isCreator && StoryPlatform.Application.Features.Moderation.StoryModerationPolicy.IsRemovedAndLocked(x);
            var outcome = x.ModerationOutcome != StoryModerationOutcome.None
                ? x.ModerationOutcome.ToString()
                : (isLocked ? StoryModerationOutcome.RemoveAndLock.ToString() : "None");
            var canMoveToTrash = isCreator && trashEligibility.TryGetValue(x.Id, out var trashEval) && trashEval.Eligible;
            return new CreatorDraftDto(
                x.Id, x.AuthorUserId, x.Title ?? string.Empty, x.Description ?? string.Empty,
                x.Language, x.AgeBand, x.Genre ?? string.Empty, x.ExperienceMode, x.AudienceRevision,
                x.AuthoringRevisionToken, current?.Id, lastVersionNo,
                x.CreatedAt, x.UpdatedAt, x.Source.ToString(), x.Status.ToString(), cover,
                x.IsPublished && !isLocked, current?.Moderation.ReviewStatus.ToString())
            {
                Age = x.TargetAge ?? x.ListeningTargetAge,
                ReadingLevel = x.ReadingLevel,
                OutputMode = StoryOutputModeContract.Format(x.OutputMode),
                OpenItemId = open?.Id, OpenItemType = open?.ItemType.ToString(), OpenItemStatus = open?.Status.ToString(),
                ModerationOutcome = outcome,
                TargetVersionId = x.ModerationTargetVersionId,
                IsLocked = isLocked,
                IsArchived = x.ArchivedAt != null,
                ViolatedParts = StoryPlatform.Application.Features.Moderation.StoryModerationParts.Parse(x.ViolatedPartsJson),
                HasSavedInput = savedInputStoryIds.Contains(x.Id),
                CanReuseIdea = savedInputStoryIds.Contains(x.Id) &&
                    StoryPlatform.Application.Features.Moderation.StoryIdeaReusePolicy.HasReuseApproval(x),
                CanMoveToTrash = canMoveToTrash,
                DeliveredChildCount = deliveredByStory.GetValueOrDefault(x.Id),
                TrashedAt = x.TrashedAt,
                RestoreDeadlineAt = x.RestoreDeadlineAt
            };
        }).ToList();
    }

    private static bool HasAcceptedTopic(string? acceptedInputJson)
    {
        if (string.IsNullOrWhiteSpace(acceptedInputJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(acceptedInputJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("topic", out var topic)
                && topic.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(topic.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }
    private static CreatorVersionDto ToVersion(StoryVersion x, IReadOnlyDictionary<int, int> numbers) => new(x.Id, x.StoryId, numbers.GetValueOrDefault(x.Id, x.VersionNo),
        x.BaseVersionId, x.RestoredFromVersionId, x.EditorUserId ?? 0, x.Title, x.Content ?? string.Empty,
        x.AuthoringMetadata.AuthoringOrigin ?? "Write", x.AuthoringMetadata.SourceDeclaration, x.AuthoringMetadata.RightsDeclaration, x.AuthoringMetadata.ImportFileName, x.AuthoringMetadata.ImportSourceHash,
        x.AudienceRevision, x.CreatedAt, x.AuthoringMetadata.AssistanceProvenanceJson is null ? null :
            JsonSerializer.Deserialize<StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceProvenance>(x.AuthoringMetadata.AssistanceProvenanceJson, JsonOptions));
}
