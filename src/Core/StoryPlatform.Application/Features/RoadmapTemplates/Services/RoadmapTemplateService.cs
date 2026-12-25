using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Stories.Interfaces;
using Microsoft.Extensions.Logging;

namespace StoryPlatform.Application.Features.RoadmapTemplates.Services;

public partial class RoadmapTemplateService : IRoadmapTemplateService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRoadmapSubmissionChecker _checker;
    private readonly IModerationQueueService _queueService;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IAccessPolicy _accessPolicy;
    private readonly INotificationService? _notificationService;
    private readonly INotificationRealtimePublisher? _notificationPublisher;
    private readonly ILogger<RoadmapTemplateService>? _logger;
    private readonly IRealtimeActivityPublisher? _activityPublisher;
    private readonly IStoryCoverResolver? _covers;
    private readonly ISystemSettingsProvider _settings;
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];

    public RoadmapTemplateService(
        IUnitOfWork unitOfWork,
        IRoadmapSubmissionChecker checker,
        IModerationQueueService queueService,
        IAuditLogWriter auditLogWriter,
        IAccessPolicy? accessPolicy = null,
        INotificationService? notificationService = null,
        INotificationRealtimePublisher? notificationPublisher = null,
        ILogger<RoadmapTemplateService>? logger = null,
        IRealtimeActivityPublisher? activityPublisher = null,
        IStoryCoverResolver? covers = null,
        ISystemSettingsProvider? settings = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _checker = checker;
        _queueService = queueService;
        _covers = covers;
        _settings = settings ?? new SystemSettingsProvider(unitOfWork);
        _auditLogWriter = auditLogWriter;
        _notificationService = notificationService;
        _notificationPublisher = notificationPublisher;
        _logger = logger;
        _activityPublisher = activityPublisher;
    }

    private sealed record ValidatedInput(
        string Name,
        string? Description,
        AgeBand AgeBand,
        IReadOnlyList<int> CategoryIds,
        int ReadingLevelMin,
        int ReadingLevelMax,
        int DefaultDaysPerStory,
        int TargetAge,
        SkillDomain Domain,
        IReadOnlyList<string> SkillCodes,
        string? OutcomeGoal);

    public async Task<RoadmapDetailDto> CreateAsync(
        int actorUserId, SaveRoadmapRequestDto request, CancellationToken cancellationToken = default)
    {
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);
        var input = await ValidateAsync(request, cancellationToken);
        var roadmap = new ReadingRoadmap
        {
            Name = input.Name,
            Description = input.Description,
            AgeBand = input.AgeBand,
            ReadingLevelMin = input.ReadingLevelMin,
            ReadingLevelMax = input.ReadingLevelMax,
            DefaultDaysPerStory = input.DefaultDaysPerStory,
            TargetAge = input.TargetAge,
            Domain = input.Domain,
            OutcomeGoal = input.OutcomeGoal,
            Status = RoadmapTemplateStatus.Draft,
            CreatedByUserId = actor.Id
        };
        await _unitOfWork.Repository<ReadingRoadmap>().AddAsync(roadmap, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await ReplaceSkillsAsync(roadmap.Id, input.SkillCodes, cancellationToken);
        await ReplaceCategoriesAsync(roadmap.Id, input.CategoryIds, cancellationToken);
        await _auditLogWriter.LogAsync(
            actor.Id, "RoadmapTemplateCreated", nameof(ReadingRoadmap), roadmap.Id,
            beforeState: null,
            afterState: new
            {
                name = roadmap.Name,
                ageBand = roadmap.AgeBand.ToString(),
                categoryIds = input.CategoryIds,
                targetAge = roadmap.TargetAge,
                domain = roadmap.Domain?.ToString(),
                skills = input.SkillCodes
            },
            cancellationToken: cancellationToken);
        return await BuildDetailAsync(roadmap, actor, cancellationToken);
    }

    public async Task<RoadmapDetailDto> UpdateAsync(
        int actorUserId,
        int roadmapId,
        SaveRoadmapRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);
        var roadmap = await LoadOwnedDraftAsync(actor, roadmapId, cancellationToken);
        var input = await ValidateAsync(request, cancellationToken);
        var before = new
        {
            name = roadmap.Name,
            ageBand = roadmap.AgeBand.ToString(),
            categoryIds = await LoadCategoryIdsAsync(roadmap.Id, cancellationToken),
            readingLevelMin = roadmap.ReadingLevelMin,
            readingLevelMax = roadmap.ReadingLevelMax,
            targetAge = roadmap.TargetAge,
            domain = roadmap.Domain?.ToString(),
            skills = await LoadSkillCodesAsync(roadmap.Id, cancellationToken)
        };

        roadmap.Name = input.Name;
        roadmap.Description = input.Description;
        roadmap.AgeBand = input.AgeBand;
        roadmap.ReadingLevelMin = input.ReadingLevelMin;
        roadmap.ReadingLevelMax = input.ReadingLevelMax;
        roadmap.DefaultDaysPerStory = input.DefaultDaysPerStory;
        roadmap.TargetAge = input.TargetAge;
        roadmap.Domain = input.Domain;
        roadmap.OutcomeGoal = input.OutcomeGoal;
        _unitOfWork.Repository<ReadingRoadmap>().Update(roadmap);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await ReplaceSkillsAsync(roadmap.Id, input.SkillCodes, cancellationToken);
        await ReplaceCategoriesAsync(roadmap.Id, input.CategoryIds, cancellationToken);
        await _auditLogWriter.LogAsync(
            actor.Id, "RoadmapTemplateUpdated", nameof(ReadingRoadmap), roadmap.Id,
            beforeState: before,
            afterState: new
            {
                name = roadmap.Name,
                ageBand = roadmap.AgeBand.ToString(),
                categoryIds = input.CategoryIds,
                readingLevelMin = roadmap.ReadingLevelMin,
                readingLevelMax = roadmap.ReadingLevelMax,
                targetAge = roadmap.TargetAge,
                domain = roadmap.Domain?.ToString(),
                skills = input.SkillCodes
            },
            cancellationToken: cancellationToken);
        return await BuildDetailAsync(roadmap, actor, cancellationToken);
    }

    public async Task<RoadmapDetailDto> GetAsync(
        int actorUserId, int roadmapId, CancellationToken cancellationToken = default)
    {
        var actor = await RequireStaffAsync(actorUserId, cancellationToken);
        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>().GetByIdAsync(roadmapId, cancellationToken);
        if (roadmap == null || roadmap.IsDeleted)
        {
            throw new NotFoundException("Bộ truyện mẫu", roadmapId);
        }

        return await BuildDetailAsync(roadmap, actor, cancellationToken);
    }

    private async Task<ReadingRoadmap> LoadOwnedDraftAsync(
        UserAccount actor, int roadmapId, CancellationToken cancellationToken)
    {
        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>().GetByIdAsync(roadmapId, cancellationToken);
        if (roadmap == null || roadmap.IsDeleted)
        {
            throw new NotFoundException("Bộ truyện mẫu", roadmapId);
        }

        if (roadmap.CreatedByUserId != actor.Id)
        {
            throw new ForbiddenException("Chỉ người tạo mới sửa được bộ này.");
        }

        if (roadmap.Status != RoadmapTemplateStatus.Draft)
        {
            throw new ConflictException("Chỉ sửa được bộ ở trạng thái Nháp.");
        }

        return roadmap;
    }

    private async Task<RoadmapDetailDto> BuildDetailAsync(
        ReadingRoadmap roadmap, UserAccount actor, CancellationToken cancellationToken)
    {
        var roadmapId = roadmap.Id;
        var items = (await _unitOfWork.Repository<ReadingRoadmapItem>().FindAsync(
                item => item.ReadingRoadmapId == roadmapId, cancellationToken: cancellationToken))
            .OrderBy(item => item.Position).ToList();
        var checks = await _checker.EvaluateAsync(roadmap, items, cancellationToken);
        var categories = (await RoadmapCategories.LoadAsync(
            _unitOfWork, new[] { roadmap.Id }, cancellationToken)).GetValueOrDefault(roadmap.Id) ?? new List<RoadmapCategoryDto>();
        var creator = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(roadmap.CreatedByUserId, cancellationToken);
        var retired = roadmap.Status == RoadmapTemplateStatus.Published
            ? await RoadmapNeedsUpdate.RetiredStoriesByRoadmapAsync(_unitOfWork, items, cancellationToken)
            : new Dictionary<int, List<int>>();

        return new RoadmapDetailDto
        {
            Id = roadmap.Id,
            Name = roadmap.Name,
            Description = roadmap.Description,
            AgeBand = RoadmapAge.ToText(roadmap.AgeBand),
            Categories = categories,
            ReadingLevelMin = roadmap.ReadingLevelMin,
            ReadingLevelMax = roadmap.ReadingLevelMax,
            DefaultDaysPerStory = roadmap.DefaultDaysPerStory,
            TargetAge = roadmap.TargetAge,
            Domain = RoadmapSkillDtos.DomainOrNull(roadmap.Domain),
            OutcomeGoal = roadmap.OutcomeGoal,
            Skills = RoadmapSkillDtos.ForCodes(await LoadSkillCodesAsync(roadmap.Id, cancellationToken)),
            Status = roadmap.Status.ToString(),
            CreatedByUserId = roadmap.CreatedByUserId,
            CreatedByName = creator == null ? null : DisplayName(creator),
            IsMine = roadmap.CreatedByUserId == actor.Id,
            SubmittedAt = roadmap.SubmittedAt,
            PublishedAt = roadmap.PublishedAt,
            ClonedFromId = roadmap.ClonedFromId,
            Stories = await RoadmapStoryLoader.LoadAsync(_unitOfWork, items, roadmap.TargetAge, cancellationToken, _covers),
            Checks = checks.Select(RoadmapCheckMapping.ToDto).ToList(),
            CanSubmit = roadmap.Status == RoadmapTemplateStatus.Draft && RoadmapCheckMapping.AllBlockingPassed(checks),
            LastReview = await LoadLastReviewAsync(roadmap, actor, cancellationToken),
            NeedsUpdate = retired.ContainsKey(roadmap.Id),
            RetiredStoryIds = retired.TryGetValue(roadmap.Id, out var retiredIds)
                ? retiredIds
                : new List<int>()
        };
    }

    private async Task<RoadmapLastReviewDto?> LoadLastReviewAsync(
        ReadingRoadmap roadmap, UserAccount actor, CancellationToken cancellationToken)
    {
        if (roadmap.Status != RoadmapTemplateStatus.Draft || roadmap.CreatedByUserId != actor.Id)
        {
            return null;
        }

        var roadmapId = roadmap.Id;
        var reviewItems = await _unitOfWork.Repository<ModerationItem>().FindAsync(
            item => item.ItemType == ModerationItemType.RoadmapTemplateReview
                    && item.ReadingRoadmapId == roadmapId,
            cancellationToken: cancellationToken);
        var latest = reviewItems.OrderByDescending(item => item.Id).FirstOrDefault();
        if (latest == null
            || latest.Status is not (ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected))
        {
            return null;
        }

        var feedback = RoadmapReviewState.ReadFeedback(latest.Feedback);
        if (feedback == null)
        {
            return null;
        }

        var reviewer = latest.DecidedByUserId.HasValue
            ? await _unitOfWork.Repository<UserAccount>()
                .GetByIdAsync(latest.DecidedByUserId.Value, cancellationToken)
            : null;
        return new RoadmapLastReviewDto
        {
            Decision = feedback.Decision,
            ReviewerName = reviewer == null ? null : DisplayName(reviewer),
            GeneralNote = feedback.GeneralNote,
            Reason = feedback.Reason,
            Parts = feedback.Parts,
            DecidedAt = latest.DecidedAt
        };
    }

    private async Task<ValidatedInput> ValidateAsync(
        SaveRoadmapRequestDto request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > RoadmapTemplatePolicy.MaxNameLength)
        {
            throw new BadRequestException(
                $"Tên bộ bắt buộc và tối đa {RoadmapTemplatePolicy.MaxNameLength} ký tự.");
        }

        var description = request.Description?.Trim();
        if (string.IsNullOrEmpty(description))
        {
            description = null;
        }
        else if (description.Length > RoadmapTemplatePolicy.MaxDescriptionLength)
        {
            throw new BadRequestException($"Mô tả tối đa {RoadmapTemplatePolicy.MaxDescriptionLength} ký tự.");
        }

        if (request.TargetAge is not int age
            || age < RoadmapSkillCatalog.MinAge || age > RoadmapSkillCatalog.MaxAge)
        {
            throw new BadRequestException("Phải chọn tuổi mục tiêu từ 6 đến 10.");
        }

        var ageBand = RoadmapSkillCatalog.BandFor(age);
        var sentBand = RoadmapAge.Parse(request.AgeBand);
        if (sentBand.HasValue && sentBand.Value != ageBand)
        {
            throw new BadRequestException("Độ tuổi không khớp tuổi mục tiêu.");
        }

        var categoryIds = (request.CategoryIds ?? new List<int>()).Distinct().ToList();
        var maxCategories = await _settings.GetIntAsync(SystemSettingKeys.RoadmapMaxCategories, cancellationToken);
        if (categoryIds.Count == 0 || categoryIds.Count > maxCategories)
        {
            throw new BadRequestException($"Phải chọn từ 1 đến {maxCategories} chủ đề.");
        }

        var chosen = await _unitOfWork.Repository<ContentCategory>().FindAsync(
            candidate => categoryIds.Contains(candidate.Id), cancellationToken: cancellationToken);
        if (categoryIds.Any(id => !chosen.Any(candidate => candidate.Id == id && !candidate.IsDeleted && candidate.IsActive)))
        {
            throw new BadRequestException("Có chủ đề không tồn tại hoặc không còn hoạt động.");
        }

        if (request.ReadingLevelMin < RoadmapTemplatePolicy.MinReadingLevel
            || request.ReadingLevelMax > RoadmapTemplatePolicy.MaxReadingLevel
            || request.ReadingLevelMin > request.ReadingLevelMax)
        {
            throw new BadRequestException(
                $"Khoảng reading level phải thỏa {RoadmapTemplatePolicy.MinReadingLevel} ≤ nhỏ nhất ≤ lớn nhất ≤ "
                + $"{RoadmapTemplatePolicy.MaxReadingLevel}.");
        }

        if (request.DefaultDaysPerStory < RoadmapTemplatePolicy.MinDays
            || request.DefaultDaysPerStory > RoadmapTemplatePolicy.MaxDays)
        {
            throw new BadRequestException(
                $"Số ngày mặc định mỗi truyện từ {RoadmapTemplatePolicy.MinDays} đến "
                + $"{RoadmapTemplatePolicy.MaxDays}.");
        }

        if (!RoadmapSkillCatalog.TryParseDomain(request.Domain, out var domain)
            || !RoadmapSkillCatalog.DomainsForAge(age).Contains(domain))
        {
            throw new BadRequestException($"Lĩnh vực không có kỹ năng cho bé {age} tuổi.");
        }

        var codes = (request.SkillCodes ?? new List<string>())
            .Select(code => code?.Trim() ?? string.Empty)
            .Where(code => code.Length > 0).Distinct().ToList();
        if (codes.Count == 0)
        {
            throw new BadRequestException("Phải chọn ít nhất một kỹ năng mục tiêu.");
        }

        var wrong = codes
            .Where(code => RoadmapSkillCatalog.Find(code) is not { } skill || skill.Age != age || skill.Domain != domain)
            .ToList();
        if (wrong.Count > 0)
        {
            throw new BadRequestException(
                $"Kỹ năng không thuộc tuổi {age} và lĩnh vực {domain}: {string.Join(", ", wrong)}.");
        }

        var outcome = string.IsNullOrWhiteSpace(request.OutcomeGoal) ? null : request.OutcomeGoal.Trim();
        if (outcome?.Length > RoadmapTemplatePolicy.MaxOutcomeGoalLength)
        {
            throw new BadRequestException(
                $"Mục tiêu đầu ra tối đa {RoadmapTemplatePolicy.MaxOutcomeGoalLength} ký tự.");
        }

        return new ValidatedInput(
            name, description, ageBand, categoryIds, request.ReadingLevelMin,
            request.ReadingLevelMax, request.DefaultDaysPerStory, age, domain, codes, outcome);
    }

    private async Task ReplaceSkillsAsync(int roadmapId, IReadOnlyList<string> codes, CancellationToken ct)
    {
        var repository = _unitOfWork.Repository<ReadingRoadmapSkill>();
        var existing = await repository.FindAsync(skill => skill.ReadingRoadmapId == roadmapId, cancellationToken: ct);
        if (existing.Count > 0)
        {
            repository.DeleteRange(existing);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        await repository.AddRangeAsync(
            codes.Select(code => new ReadingRoadmapSkill { ReadingRoadmapId = roadmapId, SkillCode = code }), ct);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task ReplaceCategoriesAsync(int roadmapId, IReadOnlyList<int> categoryIds, CancellationToken ct)
    {
        var repository = _unitOfWork.Repository<ReadingRoadmapCategory>();
        var existing = await repository.FindAsync(link => link.ReadingRoadmapId == roadmapId, cancellationToken: ct);
        if (existing.Count > 0)
        {
            repository.DeleteRange(existing);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        await repository.AddRangeAsync(
            categoryIds.Select(id => new ReadingRoadmapCategory { ReadingRoadmapId = roadmapId, ContentCategoryId = id }), ct);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task<List<int>> LoadCategoryIdsAsync(int roadmapId, CancellationToken ct) =>
        (await _unitOfWork.Repository<ReadingRoadmapCategory>().FindAsync(
            link => link.ReadingRoadmapId == roadmapId && !link.IsDeleted, cancellationToken: ct))
        .OrderBy(link => link.Id).Select(link => link.ContentCategoryId).ToList();

    private async Task<List<string>> LoadSkillCodesAsync(int roadmapId, CancellationToken ct) =>
        (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            skill => skill.ReadingRoadmapId == roadmapId && !skill.IsDeleted, cancellationToken: ct))
        .Select(skill => skill.SkillCode).ToList();

    public async Task<RoadmapSkillCatalogDto> GetSkillsAsync(
        int actorUserId, int age, CancellationToken cancellationToken = default)
    {
        await RequireStaffAsync(actorUserId, cancellationToken);
        if (age < RoadmapSkillCatalog.MinAge || age > RoadmapSkillCatalog.MaxAge)
        {
            throw new BadRequestException("Tuổi phải từ 6 đến 10.");
        }

        return RoadmapSkillDtos.Catalog(age);
    }

    /// <summary>Soạn bộ truyện mẫu: Moderator; Administrator chỉ khi không còn Moderator hoạt động (Luồng 5).</summary>
    private Task<UserAccount> RequireModeratorAsync(int userId, CancellationToken cancellationToken) =>
        _accessPolicy.EnsureAsync(
            userId, Permissions.Review.RoadmapTemplateAuthor,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới thao tác được với bộ truyện mẫu.",
            cancellationToken: cancellationToken);

    private Task<UserAccount> RequireStaffAsync(int userId, CancellationToken cancellationToken) =>
        _accessPolicy.EnsureAsync(
            userId, Permissions.Review.RoadmapTemplateView, mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên hoặc quản trị viên đang hoạt động mới xem được bộ truyện mẫu.",
            cancellationToken: cancellationToken);

    private static string DisplayName(UserAccount user) =>
        string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName;
}
