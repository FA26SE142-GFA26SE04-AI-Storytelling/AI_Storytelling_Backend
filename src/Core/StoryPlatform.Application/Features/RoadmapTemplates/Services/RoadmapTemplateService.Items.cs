using System.Linq.Expressions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates.Services;

public partial class RoadmapTemplateService
{
    private sealed record ParsedItemInput(
        int StoryId, bool Valid, RoadmapPhase? Phase, ListeningInteractionType? Focus);

    /// <summary>Phase / focus được phép bỏ trống (bản nháp); có giá trị thì phải đúng tên enum.</summary>
    private static ParsedItemInput ParseItemInput(RoadmapItemInputDto input)
    {
        RoadmapPhase? phase = null;
        ListeningInteractionType? focus = null;
        var valid = true;
        if (!string.IsNullOrWhiteSpace(input.Phase))
        {
            if (Enum.TryParse<RoadmapPhase>(input.Phase.Trim(), true, out var parsedPhase)
                && Enum.IsDefined(parsedPhase) && !int.TryParse(input.Phase, out _))
                phase = parsedPhase;
            else valid = false;
        }

        if (!string.IsNullOrWhiteSpace(input.FocusInteractionType))
        {
            if (Enum.TryParse<ListeningInteractionType>(input.FocusInteractionType.Trim(), true, out var parsedFocus)
                && Enum.IsDefined(parsedFocus) && !int.TryParse(input.FocusInteractionType, out _))
                focus = parsedFocus;
            else valid = false;
        }

        return new ParsedItemInput(input.StoryId, valid, phase, focus);
    }

    public async Task<PagedResult<CandidateStoryDto>> ListCandidatesAsync(
        int actorUserId, CandidateQueryDto query, CancellationToken cancellationToken = default)
    {
        await RequireStaffAsync(actorUserId, cancellationToken);
        var ageBand = RoadmapAge.Parse(query.AgeBand);
        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        if (query.TargetAge is int requestedAge)
        {
            if (requestedAge < RoadmapSkillCatalog.MinAge || requestedAge > RoadmapSkillCatalog.MaxAge)
            {
                throw new BadRequestException("Tuổi phải từ 6 đến 10.");
            }

            ageBand = RoadmapSkillCatalog.BandFor(requestedAge);
        }

        ListeningInteractionType? wantedType = null;
        if (!string.IsNullOrWhiteSpace(query.InteractionType))
        {
            if (query.TargetAge is null)
            {
                throw new BadRequestException("Phải chọn tuổi mục tiêu để lọc theo loại tương tác.");
            }

            if (!Enum.TryParse<ListeningInteractionType>(query.InteractionType.Trim(), true, out var parsedType)
                || !Enum.IsDefined(parsedType) || int.TryParse(query.InteractionType, out _))
            {
                throw new BadRequestException("Loại tương tác không hợp lệ.");
            }

            wantedType = parsedType;
        }

        var filterByType = wantedType.HasValue;
        var typeStoryIds = filterByType
            ? await RoadmapInteractionReadiness.StoryIdsWithTypeAsync(
                _unitOfWork, query.TargetAge!.Value, wantedType!.Value, cancellationToken)
            : new List<int>();

        var filterByCategory = query.ContentCategoryId.HasValue;
        var categoryStoryIds = new List<int>();
        if (filterByCategory)
        {
            var categoryId = query.ContentCategoryId!.Value;
            var categoryLinks = await _unitOfWork.Repository<StoryCategory>().FindAsync(
                link => link.ContentCategoryId == categoryId, cancellationToken: cancellationToken);
            categoryStoryIds = categoryLinks.Select(link => link.StoryId).Distinct().ToList();
        }

        var filterByAge = ageBand.HasValue;
        var ageText = ageBand.HasValue ? RoadmapAge.ToText(ageBand.Value) : string.Empty;
        var filterMin = query.ReadingLevelMin.HasValue;
        var levelMin = query.ReadingLevelMin ?? 0;
        var filterMax = query.ReadingLevelMax.HasValue;
        var levelMax = query.ReadingLevelMax ?? 0;
        Expression<Func<Story, bool>> filter = story =>
            !story.IsDeleted
            && story.Scope == StoryScope.Creator
            && story.IsPublished
            && story.Status == StoryStatus.Ready
            && story.ArchivedAt == null
            && (!filterByAge || story.AgeBand == ageText)
            && (!filterMin || story.ReadingLevel >= levelMin)
            && (!filterMax || story.ReadingLevel <= levelMax)
            && (!filterByCategory || categoryStoryIds.Contains(story.Id))
            && (!filterByType || typeStoryIds.Contains(story.Id));

        var (stories, total) = await _unitOfWork.Repository<Story>().GetPagedAsync(
            pageIndex, pageSize, filter,
            orderBy: source => source.OrderByDescending(story => story.PublishedAt)
                .ThenByDescending(story => story.Id),
            cancellationToken: cancellationToken);

        var storyIds = stories.Select(story => story.Id).ToList();
        var links = await _unitOfWork.Repository<StoryCategory>().FindAsync(
            link => storyIds.Contains(link.StoryId), cancellationToken: cancellationToken);
        var categoryIds = links.Select(link => link.ContentCategoryId).Distinct().ToList();
        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(
            category => categoryIds.Contains(category.Id), cancellationToken: cancellationToken);
        var labelById = categories.ToDictionary(
            category => category.Id,
            category => new RoadmapCategoryDto
            {
                Id = category.Id,
                Code = category.Code,
                DisplayName = category.DisplayName,
                Group = category.Group.ToString()
            });

        var ready = query.TargetAge is int readyAge
            ? await RoadmapInteractionReadiness.LoadAsync(_unitOfWork, storyIds, readyAge, cancellationToken)
            : null;

        var cover = _covers is null
            ? value => value
            : await _covers.ResolveAsync(stories.Select(story => story.CoverImageUrl), cancellationToken);
        var items = stories.Select(story => new CandidateStoryDto
        {
            StoryId = story.Id,
            CoverImageUrl = cover(story.CoverImageUrl),
            Title = story.Title,
            AgeBand = story.AgeBand,
            ReadingLevel = story.ReadingLevel,
            PublishedAt = story.PublishedAt,
            ReadyInteractionTypes = ready == null
                ? new List<string>()
                : ready[story.Id].Select(type => type.ToString()).Order().ToList(),
            Labels = links.Where(link => link.StoryId == story.Id)
                .Select(link => labelById.GetValueOrDefault(link.ContentCategoryId))
                .Where(label => label != null).Select(label => label!)
                .OrderBy(label => label.Code).ToList()
        }).ToList();

        return new PagedResult<CandidateStoryDto>(items, total, pageIndex, pageSize);
    }

    public async Task<RoadmapDetailDto> SetItemsAsync(
        int actorUserId,
        int roadmapId,
        SetRoadmapItemsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);
        var roadmap = await LoadOwnedDraftAsync(actor, roadmapId, cancellationToken);
        var inputs = request.Items ?? throw new BadRequestException("Danh sách truyện không hợp lệ.");

        var duplicated = inputs.GroupBy(input => input.StoryId).Where(group => group.Count() > 1)
            .Select(group => group.Key).OrderBy(id => id).ToList();
        if (duplicated.Count > 0)
        {
            throw new BadRequestException($"Mỗi truyện chỉ được chọn một lần: {string.Join(", ", duplicated)}.");
        }

        var badDays = inputs.Where(input => input.Days.HasValue
                                            && (input.Days < RoadmapTemplatePolicy.MinDays
                                                || input.Days > RoadmapTemplatePolicy.MaxDays))
            .Select(input => input.StoryId).ToList();
        if (badDays.Count > 0)
        {
            throw new BadRequestException(
                $"Số ngày của truyện phải từ {RoadmapTemplatePolicy.MinDays} đến "
                + $"{RoadmapTemplatePolicy.MaxDays}: {string.Join(", ", badDays)}.");
        }

        var parsed = inputs.Select(input => ParseItemInput(input)).ToList();
        var invalid = parsed.Where(item => !item.Valid).Select(item => item.StoryId).OrderBy(id => id).ToList();
        if (invalid.Count > 0)
        {
            throw new BadRequestException(
                $"Giai đoạn hoặc tương tác trọng tâm không hợp lệ: {string.Join(", ", invalid)}.");
        }

        var allowedTypes = RoadmapSkillCatalog.TypesFor(await LoadSkillCodesAsync(roadmap.Id, cancellationToken));
        var outsideSkills = parsed
            .Where(item => item.Focus is { } focus && !allowedTypes.Contains(focus))
            .Select(item => item.StoryId).OrderBy(id => id).ToList();
        if (outsideSkills.Count > 0)
        {
            throw new BadRequestException(
                $"Tương tác trọng tâm không thuộc kỹ năng của bộ: {string.Join(", ", outsideSkills)}.");
        }

        var storyIds = inputs.Select(input => input.StoryId).ToList();
        var stories = await _unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var byId = stories.ToDictionary(story => story.Id);
        var ineligible = storyIds
            .Where(id => !byId.TryGetValue(id, out var story) || !RoadmapEligibility.IsEligible(story))
            .OrderBy(id => id).ToList();
        if (ineligible.Count > 0)
        {
            throw new BadRequestException(
                $"Truyện không phải thư viện công khai đang công khai: {string.Join(", ", ineligible)}.");
        }

        var itemRepository = _unitOfWork.Repository<ReadingRoadmapItem>();
        var existing = await itemRepository.FindAsync(
            item => item.ReadingRoadmapId == roadmap.Id, cancellationToken: cancellationToken);
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            if (existing.Count > 0)
            {
                itemRepository.DeleteRange(existing);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            if (inputs.Count > 0)
            {
                await itemRepository.AddRangeAsync(
                    inputs.Select((input, index) => new ReadingRoadmapItem
                    {
                        ReadingRoadmapId = roadmap.Id,
                        StoryId = input.StoryId,
                        Position = index + 1,
                        Days = input.Days,
                        Phase = parsed[index].Phase,
                        FocusInteractionType = parsed[index].Focus
                    }),
                    cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            await _auditLogWriter.LogAsync(
                actor.Id, "RoadmapTemplateItemsSet", nameof(ReadingRoadmap), roadmap.Id,
                beforeState: new
                {
                    storyIds = existing.OrderBy(item => item.Position).Select(item => item.StoryId)
                },
                afterState: new
                {
                    storyIds,
                    phases = parsed.Select(item => item.Phase?.ToString()),
                    focus = parsed.Select(item => item.Focus?.ToString())
                },
                cancellationToken: cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        return await BuildDetailAsync(roadmap, actor, cancellationToken);
    }
}
