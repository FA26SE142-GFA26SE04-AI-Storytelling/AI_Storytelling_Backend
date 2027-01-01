using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public class ChildStoryBrowseService : IChildStoryBrowseService
{
    private const string MineSource = "mine";
    private const string LibrarySource = "library";
    private const string ReadingSource = "reading";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildRoadmapEligibility _eligibility;
    private readonly IStoryCoverResolver? _covers;
    private readonly IChildStoryProgressReader? _progress;
    private readonly StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces.IChildFeatureService? _childFeatures;

    public ChildStoryBrowseService(IUnitOfWork unitOfWork, IChildRoadmapEligibility eligibility, IStoryCoverResolver? covers = null,
        StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces.IChildFeatureService? childFeatures = null,
        IChildStoryProgressReader? progress = null)
    {
        _progress = progress;
        _childFeatures = childFeatures;
        _unitOfWork = unitOfWork;
        _eligibility = eligibility;
        _covers = covers;
    }

    public async Task<ChildStoryPageDto> SearchAsync(
        int childProfileId, ChildStoryQueryDto query, CancellationToken cancellationToken = default)
    {
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken);
        if (child == null || child.IsDeleted || child.Status != ChildProfileStatus.Active)
        {
            throw new ForbiddenException(ChildReadingPolicy.ProfileUnavailableMessage);
        }

        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, ChildReadingPolicy.MaxPageSize);

        var age = RoadmapAge.ToText(child.AgeBand);
        // Cả bé và truyện đều có tuổi cụ thể thì so theo tuổi; thiếu một bên thì so theo nhóm tuổi.
        int? childAge = child.Age;
        var source = query.Source?.Trim().ToLowerInvariant();
        var search = query.Search?.Trim().ToLowerInvariant();
        var wantMine = source != LibrarySource;
        var wantLibrary = source != MineSource;
        // Quyền của bé: tắt "Tìm truyện trong thư viện" chỉ chặn phần thư viện; truyện của bé (mine) luôn còn.
        if (wantLibrary && _childFeatures is not null && !await _childFeatures.IsEnabledAsync(
                childProfileId, StoryPlatform.Application.Features.ChildProfiles.Safety.ChildFeatures.LibraryBrowse, cancellationToken))
        {
            if (source == LibrarySource) throw new StoryPlatform.Application.Features.ChildProfiles.Safety.ChildFeatureDisabledException();
            wantLibrary = false;
        }
        var selected = await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(item => !item.IsDeleted
            && item.ChildProfileId == childProfileId && item.Source == ChildRoadmapItemSource.Manual
            && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open
                || item.Status == ChildRoadmapItemStatus.Completed), cancellationToken: cancellationToken);
        // List, không phải mảng: EF Core trên .NET 10 không dịch được int[].Contains (thành ReadOnlySpan) trong biểu thức truy vấn nên trả 500.
        var selectedIds = selected.Select(item => item.StoryId).Distinct().ToList();
        // Kệ "Đọc dở": truyện có phiên đọc mới nhất chưa Completed. Null = không lọc (nguồn khác).
        List<int>? readingIds = null;
        if (source == ReadingSource)
        {
            var sessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
                session => session.ChildProfileId == childProfileId && !session.IsDeleted, cancellationToken: cancellationToken);
            readingIds = sessions.GroupBy(session => session.StoryId)
                .Where(group => group.OrderByDescending(session => session.StartedAt).ThenByDescending(session => session.Id)
                    .First().Status != SessionStatus.Completed)
                .Select(group => group.Key).ToList();
        }

        var (rows, total) = await _unitOfWork.Repository<Story>().GetPagedAsync(
            pageIndex,
            pageSize,
            story => !story.IsDeleted
                     && story.Status == StoryStatus.Ready
                     && story.ArchivedAt == null
                     && (readingIds == null || readingIds.Contains(story.Id))
                     && story.FamilyAudienceChildIdsJson == null
                     && ((wantMine && ((story.Scope == StoryScope.Parent && story.ChildProfileId == childProfileId) || selectedIds.Contains(story.Id)))
                         || (wantLibrary && story.Scope == StoryScope.Creator && story.IsPublished
                             && (childAge != null && story.TargetAge != null ? story.TargetAge == childAge : story.AgeBand == age)))
                     && (search == null || search == string.Empty
                         || (story.Title != null && story.Title.ToLower().Contains(search))),
            // shortcut: kệ Đọc dở xếp theo ngày tạo truyện, chưa theo lần đọc gần nhất; đổi khi cần
            orderBy: stories => stories.OrderByDescending(story => story.CreatedAt).ThenByDescending(story => story.Id),
            cancellationToken: cancellationToken);

        var cover = _covers is null ? null : await _covers.ResolveAsync(rows.Select(row => row.CoverImageUrl), cancellationToken);
        var progress = _progress is null || rows.Count == 0
            ? new Dictionary<int, ChildStoryProgressDto>()
            : await _progress.ReadAsync(childProfileId, rows.Select(row => row.Id).ToList(), cancellationToken);
        var eligibleIds = await _eligibility.FindEligibleIdsAsync(child, rows, cancellationToken);
        var items = new List<ChildStoryItemDto>();
        foreach (var story in rows)
        {
            if (!eligibleIds.Contains(story.Id))
            {
                continue;
            }

            progress.TryGetValue(story.Id, out var read);

            items.Add(new ChildStoryItemDto
            {
                StoryId = story.Id,
                Title = story.Title ?? string.Empty,
                CoverImageUrl = cover is null ? story.CoverImageUrl : cover(story.CoverImageUrl),
                Description = story.Description,
                Source = story.Scope == StoryScope.Parent || selectedIds.Contains(story.Id) ? MineSource : LibrarySource,
                InProgress = read?.InProgress ?? false,
                LastPage = read?.LastPage,
                TotalPages = read?.TotalPages,
                CompletionPercent = read?.CompletionPercent
            });
        }

        return new ChildStoryPageDto
        {
            Items = items,
            TotalCount = total,
            PageIndex = pageIndex,
            PageSize = pageSize
        };
    }
}
