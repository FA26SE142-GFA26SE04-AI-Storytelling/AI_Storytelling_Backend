using System.Linq.Expressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public partial class RoadmapLibraryService : IRoadmapLibraryService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;
    private readonly IChildRoadmapEligibility _eligibility;
    private readonly IChildRoadmapInserter _inserter;
    private readonly IChildRoadmapAdvancer _advancer;
    private readonly IChildRoadmapNotifier _notifier;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IPlanBenefitService? _planBenefits;

    /// <param name="planBenefits">Mức Miễn phí không sao chép được bộ truyện mẫu (Luồng 2, 2h); null thì không chặn.</param>
    public RoadmapLibraryService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard guard,
        IChildRoadmapEligibility eligibility,
        IChildRoadmapInserter inserter,
        IChildRoadmapAdvancer advancer,
        IChildRoadmapNotifier notifier,
        IAuditLogWriter auditLogWriter,
        IPlanBenefitService? planBenefits = null)
    {
        _planBenefits = planBenefits;
        _unitOfWork = unitOfWork;
        _guard = guard;
        _eligibility = eligibility;
        _inserter = inserter;
        _advancer = advancer;
        _notifier = notifier;
        _auditLogWriter = auditLogWriter;
    }

    public async Task<PagedResult<RoadmapLibraryItemDto>> ListAsync(
        int actorUserId, RoadmapLibraryQueryDto query, CancellationToken cancellationToken = default)
    {
        await RequireParentAsync(actorUserId, cancellationToken);

        var ageBand = RoadmapAge.Parse(query.AgeBand);
        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var filterByAge = ageBand.HasValue;
        var ageValue = ageBand ?? AgeBand.Age_6_8;
        var filterByLevel = query.ReadingLevel.HasValue;
        var level = query.ReadingLevel ?? 0;
        var filterByCategory = query.ContentCategoryId.HasValue;
        var categoryId = query.ContentCategoryId ?? 0;

        if (query.TargetAge is < RoadmapSkillCatalog.MinAge or > RoadmapSkillCatalog.MaxAge)
        {
            throw new BadRequestException("Tuổi phải từ 6 đến 10.");
        }

        var filterByTarget = query.TargetAge.HasValue;
        var targetValue = query.TargetAge ?? 0;
        var domainValue = default(SkillDomain);
        var filterByDomain = !string.IsNullOrWhiteSpace(query.Domain);
        if (filterByDomain && !RoadmapSkillCatalog.TryParseDomain(query.Domain, out domainValue))
        {
            throw new BadRequestException("Lĩnh vực không hợp lệ.");
        }

        var skillCode = query.SkillCode?.Trim() ?? string.Empty;
        var filterBySkill = skillCode.Length > 0;
        if (filterBySkill && RoadmapSkillCatalog.Find(skillCode) is null)
        {
            throw new BadRequestException("Kỹ năng không hợp lệ.");
        }

        var skillRoadmapIds = filterBySkill
            ? (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                    skill => skill.SkillCode == skillCode && !skill.IsDeleted, cancellationToken: cancellationToken))
                .Select(skill => skill.ReadingRoadmapId).ToList()
            : new List<int>();

        var categoryRoadmapIds = filterByCategory
            ? (await _unitOfWork.Repository<ReadingRoadmapCategory>().FindAsync(
                    link => link.ContentCategoryId == categoryId && !link.IsDeleted, cancellationToken: cancellationToken))
                .Select(link => link.ReadingRoadmapId).ToList()
            : new List<int>();

        Expression<Func<ReadingRoadmap, bool>> filter = roadmap =>
            !roadmap.IsDeleted
            && roadmap.Status == RoadmapTemplateStatus.Published
            && roadmap.ArchivedAt == null
            && (!filterByAge || roadmap.AgeBand == ageValue)
            && (!filterByLevel || (roadmap.ReadingLevelMin <= level && roadmap.ReadingLevelMax >= level))
            && (!filterByCategory || categoryRoadmapIds.Contains(roadmap.Id))
            && (!filterByTarget || roadmap.TargetAge == targetValue)
            && (!filterByDomain || roadmap.Domain == domainValue)
            && (!filterBySkill || skillRoadmapIds.Contains(roadmap.Id));

        var (roadmaps, total) = await _unitOfWork.Repository<ReadingRoadmap>().GetPagedAsync(
            pageIndex, pageSize, filter,
            orderBy: source => source.OrderByDescending(roadmap => roadmap.PublishedAt)
                .ThenByDescending(roadmap => roadmap.Id),
            cancellationToken: cancellationToken);

        var roadmapIds = roadmaps.Select(roadmap => roadmap.Id).ToList();
        var items = await _unitOfWork.Repository<ReadingRoadmapItem>().FindAsync(
            item => roadmapIds.Contains(item.ReadingRoadmapId), cancellationToken: cancellationToken);
        var retired = await RoadmapNeedsUpdate.RetiredStoriesByRoadmapAsync(_unitOfWork, items, cancellationToken);
        var categories = await RoadmapCategories.LoadAsync(_unitOfWork, roadmapIds, cancellationToken);

        var skillRows = await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            skill => roadmapIds.Contains(skill.ReadingRoadmapId) && !skill.IsDeleted,
            cancellationToken: cancellationToken);

        var rows = roadmaps.Select(roadmap => ToItem(
            roadmap,
            items.Where(item => item.ReadingRoadmapId == roadmap.Id).ToList(),
            skillRows.Where(skill => skill.ReadingRoadmapId == roadmap.Id).Select(skill => skill.SkillCode),
            retired.ContainsKey(roadmap.Id),
            categories)).ToList();
        return new PagedResult<RoadmapLibraryItemDto>(rows, total, pageIndex, pageSize);
    }

    public async Task<RoadmapLibraryDetailDto> GetAsync(
        int actorUserId, int roadmapId, CancellationToken cancellationToken = default)
    {
        await RequireParentAsync(actorUserId, cancellationToken);
        var roadmap = await LoadPublishedRoadmapAsync(roadmapId, cancellationToken);
        var items = (await _unitOfWork.Repository<ReadingRoadmapItem>().FindAsync(
                item => item.ReadingRoadmapId == roadmapId, cancellationToken: cancellationToken))
            .OrderBy(item => item.Position).ToList();
        var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
        var stories = await _unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var byId = stories.ToDictionary(story => story.Id);
        var categories = await RoadmapCategories.LoadAsync(_unitOfWork, new[] { roadmapId }, cancellationToken);

        var stepDtos = items.Select(item =>
        {
            byId.TryGetValue(item.StoryId, out var story);
            return new RoadmapLibraryStoryDto
            {
                StoryId = item.StoryId,
                Position = item.Position,
                Days = item.Days,
                Title = story?.Title,
                AgeBand = story?.AgeBand ?? string.Empty,
                ReadingLevel = story?.ReadingLevel,
                IsAvailable = RoadmapNeedsUpdate.IsReadableNow(story),
                Phase = item.Phase?.ToString(),
                FocusInteractionType = item.FocusInteractionType?.ToString()
            };
        }).ToList();

        var skillCodes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => skill.ReadingRoadmapId == roadmapId && !skill.IsDeleted,
                cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode).ToList();
        var detail = new RoadmapLibraryDetailDto { Stories = stepDtos };
        // needsUpdate chỉ bật khi truyện mất hẳn; truyện tạm chưa đọc được chỉ có IsAvailable = false.
        var needsUpdate = items.Any(item => RoadmapNeedsUpdate.IsRetired(byId.GetValueOrDefault(item.StoryId)));
        Fill(detail, roadmap, items, skillCodes, needsUpdate, categories);
        return detail;
    }

    private async Task<ReadingRoadmap> LoadPublishedRoadmapAsync(
        int roadmapId, CancellationToken cancellationToken)
    {
        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>().GetByIdAsync(roadmapId, cancellationToken);
        if (roadmap == null
            || roadmap.IsDeleted
            || roadmap.Status != RoadmapTemplateStatus.Published
            || roadmap.ArchivedAt != null)
        {
            throw new NotFoundException("Bộ truyện mẫu", roadmapId);
        }

        return roadmap;
    }

    private async Task<UserAccount> RequireParentAsync(int userId, CancellationToken cancellationToken)
    {
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken);
        if (user == null || user.IsDeleted || user.Status != AccountStatus.Active || user.Role != UserRole.User)
        {
            throw new ForbiddenException("Chỉ phụ huynh đang hoạt động mới dùng được Kho bộ truyện mẫu.");
        }

        return user;
    }

    private static RoadmapLibraryItemDto ToItem(
        ReadingRoadmap roadmap,
        IReadOnlyCollection<ReadingRoadmapItem> roadmapItems,
        IEnumerable<string> skillCodes,
        bool needsUpdate,
        Dictionary<int, List<RoadmapCategoryDto>> categories)
    {
        var dto = new RoadmapLibraryItemDto();
        Fill(dto, roadmap, roadmapItems, skillCodes, needsUpdate, categories);
        return dto;
    }

    private static void Fill(
        RoadmapLibraryItemDto dto,
        ReadingRoadmap roadmap,
        IReadOnlyCollection<ReadingRoadmapItem> roadmapItems,
        IEnumerable<string> skillCodes,
        bool needsUpdate,
        Dictionary<int, List<RoadmapCategoryDto>> categories)
    {
        var storyCount = roadmapItems.Count;
        dto.TargetAge = roadmap.TargetAge;
        dto.Domain = RoadmapSkillDtos.DomainOrNull(roadmap.Domain);
        dto.Skills = RoadmapSkillDtos.ForCodes(skillCodes);
        dto.OutcomeGoal = roadmap.OutcomeGoal;
        dto.TotalDays = roadmapItems.Sum(item => item.Days ?? roadmap.DefaultDaysPerStory);
        dto.Id = roadmap.Id;
        dto.Name = roadmap.Name;
        dto.Description = roadmap.Description;
        dto.AgeBand = RoadmapAge.ToText(roadmap.AgeBand);
        dto.Categories = categories.GetValueOrDefault(roadmap.Id) ?? new List<RoadmapCategoryDto>();
        dto.ReadingLevelMin = roadmap.ReadingLevelMin;
        dto.ReadingLevelMax = roadmap.ReadingLevelMax;
        dto.DefaultDaysPerStory = roadmap.DefaultDaysPerStory;
        dto.StoryCount = storyCount;
        dto.NeedsUpdate = needsUpdate;
        dto.PublishedAt = roadmap.PublishedAt;
    }
}
