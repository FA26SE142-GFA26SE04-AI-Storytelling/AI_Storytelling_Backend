using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Caching;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AiActivity.Services;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using DomainStory = StoryPlatform.Domain.Entities.Story;

namespace StoryPlatform.Application.Features.Stories.Services;

public class StoryService : IStoryService
{
    public const string OrderByViews = "views";
    public const string OrderByFavorites = "favorites";
    public const string OrderByRating = "rating";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IAppCache? _cache;
    private readonly IStoryCoverResolver? _covers;
    private readonly IAccountAiActivityService _aiActivity;

    public StoryService(IUnitOfWork unitOfWork, IStoryCoverResolver? covers = null, IAccountAiActivityService? aiActivity = null,
        IAppCache? cache = null)
    {
        _unitOfWork = unitOfWork;
        _cache = cache;
        _covers = covers;
        _aiActivity = aiActivity ?? new AccountAiActivityService(unitOfWork);
    }

    /// <summary>Đổi tham chiếu ảnh bìa (scene:...) của các truyện thành link đã ký; không có bộ giải mã thì giữ nguyên.</summary>
    private async Task<Func<string?, string?>?> CoverResolverAsync(IEnumerable<DomainStory> stories, CancellationToken cancellationToken) =>
        _covers is null ? null : await _covers.ResolveAsync(stories.Select(story => story.CoverImageUrl), cancellationToken);

    public async Task<PagedResult<StoryDto>> GetStoriesAsync(int currentUserId, StoryFilterRequestDto filter, CancellationToken cancellationToken = default)
    {
        var (filterByAge, targetAge, targetAgeBand) = ResolveTargetAge(filter);
        // Chỉ truyện của chính người gọi: filter.AuthorUserId bị bỏ qua để không đọc được truyện của phụ huynh khác.
        Expression<Func<DomainStory, bool>> predicate = s =>
            s.Scope == StoryScope.Parent && s.AuthorUserId == currentUserId &&
            (s.Source != StorySource.Manual || s.CreateOperationId == null || s.CreateOperationId == "") &&
            (!filter.IsPublished.HasValue || s.IsPublished == filter.IsPublished.Value) &&
            (string.IsNullOrEmpty(filter.Genre) || s.Genre == filter.Genre) &&
            (string.IsNullOrEmpty(filter.AgeBand) || s.AgeBand == filter.AgeBand) &&
            (!filterByAge || s.TargetAge == targetAge || (s.TargetAge == null && s.AgeBand == targetAgeBand)) &&
            (string.IsNullOrEmpty(filter.SearchTerm) || s.Title != null && s.Title.Contains(filter.SearchTerm) || s.Description != null && s.Description.Contains(filter.SearchTerm));

        var storyRepo = _unitOfWork.Repository<DomainStory>();

        Func<IQueryable<DomainStory>, IOrderedQueryable<DomainStory>> orderBy = query =>
            filter.IsDescending ? query.OrderByDescending(s => s.CreatedAt) : query.OrderBy(s => s.CreatedAt);

        var (items, totalCount) = await storyRepo.GetPagedAsync(
            pageIndex: filter.PageIndex,
            pageSize: filter.PageSize,
            filter: predicate,
            orderBy: orderBy,
            includeProperties: "Author",
            cancellationToken: cancellationToken);

        var cover = await CoverResolverAsync(items, cancellationToken);
        var storyIds = items.Select(story => story.Id).ToList();
        var categories = await CategoryNamesAsync(storyIds, cancellationToken);
        var lessonMessages = await LessonMessagesAsync(storyIds, cancellationToken);
        var delivered = await DeliveredChildCountsAsync(items.Where(ParentStoryContext.IsFamilyAiStory).Select(story => story.Id).ToList(), cancellationToken);
        // Danh sách không trả nội dung truyện: màn nào cần thì gọi API chi tiết.
        var dtos = items.Select(story =>
        {
            var dto = WithCategories(MapToStoryDto(story, cover), categories);
            dto.Content = null;
            if (ParentStoryContext.IsFamilyAiStory(story))
            {
                dto.FamilyChildProfileIds = ParentStoryContext.FamilyAudienceChildIds(story);
                dto.DeliveredChildCount = delivered.GetValueOrDefault(story.Id);
            }
            dto.LessonMessage = lessonMessages.GetValueOrDefault(story.Id);
            return dto;
        }).ToList();

        return new PagedResult<StoryDto>(dtos, totalCount, filter.PageIndex, filter.PageSize);
    }

    public async Task<StorySummaryDto> GetStorySummaryAsync(int currentUserId, CancellationToken cancellationToken = default)
    {
        // Cùng tập truyện với GetStoriesAsync khi không lọc: sửa điều kiện ở một nơi thì sửa cả nơi kia.
        var groups = await _unitOfWork.Repository<DomainStory>().Query()
            .Where(s => s.Scope == StoryScope.Parent && s.AuthorUserId == currentUserId &&
                (s.Source != StorySource.Manual || s.CreateOperationId == null || s.CreateOperationId == ""))
            .GroupBy(s => new { s.Status, s.IsPublished, s.Source })
            .Select(g => new { g.Key.Status, g.Key.IsPublished, g.Key.Source, Count = g.Count() })
            .ReadListAsync(cancellationToken);
        // Truyện AI viết chung ở lại trạng thái chờ duyệt cả sau khi giao, nên tách riêng phần đã giao.
        var familyStories = await _unitOfWork.Repository<DomainStory>().Query()
            .Where(s => s.Scope == StoryScope.Parent && s.AuthorUserId == currentUserId && s.Source == StorySource.Ai &&
                s.ChildProfileId == null && s.FamilyAudienceChildIdsJson != null)
            .Select(s => new { s.Id, s.Status, s.IsPublished, s.Source })
            .ReadListAsync(cancellationToken);
        var delivered = await DeliveredChildCountsAsync(familyStories.Select(s => s.Id).ToList(), cancellationToken);
        var deliveredGroups = familyStories.Where(s => delivered.ContainsKey(s.Id))
            .GroupBy(s => new { s.Status, s.IsPublished, s.Source })
            .Select(g => new { g.Key.Status, g.Key.IsPublished, g.Key.Source, Count = g.Count() }).ToList();
        return new StorySummaryDto(groups
            .Select(g => new StoryStatusGroupDto(g.Status.ToString(), g.IsPublished, g.Source.ToString(), g.Count - deliveredGroups
                .Where(d => d.Status == g.Status && d.IsPublished == g.IsPublished && d.Source == g.Source).Sum(d => d.Count)))
            .Where(g => g.Count > 0)
            .Concat(deliveredGroups.Select(d => new StoryStatusGroupDto(d.Status.ToString(), d.IsPublished, d.Source.ToString(), d.Count, true)))
            .ToList());
    }

    /// <summary>Số bé đang có quyền đọc từng truyện AI viết chung; truyện chưa giao thì không có trong kết quả.</summary>
    private async Task<Dictionary<int, int>> DeliveredChildCountsAsync(List<int> storyIds, CancellationToken cancellationToken)
    {
        if (storyIds.Count == 0) return [];
        var grants = await _unitOfWork.Repository<ParentStoryOperation>().FindAsync(
            grant => storyIds.Contains(grant.StoryId) && grant.Kind == "FamilyConfirmation" && !grant.IsDeleted && grant.RevokedAt == null,
            cancellationToken: cancellationToken);
        return grants.GroupBy(grant => grant.StoryId)
            .ToDictionary(group => group.Key, group => group.Select(grant => grant.ChildProfileId).Distinct().Count());
    }

    /// <summary>Tên các chủ đề đang bật đã gắn cho từng truyện (StoryCategory), xếp theo tên.</summary>
    private async Task<ILookup<int, string>> CategoryNamesAsync(List<int> storyIds, CancellationToken cancellationToken)
    {
        if (storyIds.Count == 0) return Array.Empty<StoryCategory>().ToLookup(x => x.StoryId, _ => string.Empty);
        var links = await _unitOfWork.Repository<StoryCategory>().FindAsync(
            link => storyIds.Contains(link.StoryId), cancellationToken: cancellationToken);
        var categoryIds = links.Select(link => link.ContentCategoryId).Distinct().ToList();
        var names = (await _unitOfWork.Repository<ContentCategory>().FindAsync(
                category => category.IsActive && categoryIds.Contains(category.Id), cancellationToken: cancellationToken))
            .ToDictionary(category => category.Id, category => category.DisplayName);
        return links.Where(link => names.ContainsKey(link.ContentCategoryId))
            .Select(link => (link.StoryId, Name: names[link.ContentCategoryId]))
            .Distinct().OrderBy(x => x.Name)
            .ToLookup(x => x.StoryId, x => x.Name);
    }

    /// <summary>"Bài học cho bé" của bản hiện hành (bản bé đọc) từng truyện; truyện không có phần này thì không có trong kết quả.</summary>
    private async Task<Dictionary<int, string>> LessonMessagesAsync(List<int> storyIds, CancellationToken cancellationToken)
    {
        if (storyIds.Count == 0) return [];
        var rows = await _unitOfWork.Repository<StoryVersion>().Query()
            .Where(version => version.IsCurrent && !version.IsDeleted && storyIds.Contains(version.StoryId)
                       && version.LessonMessage != null && version.LessonMessage != "")
            .Select(version => new { version.StoryId, version.LessonMessage })
            .ReadListAsync(cancellationToken);
        return rows.ToDictionary(row => row.StoryId, row => row.LessonMessage!);
    }

    private static T WithCategories<T>(T dto, ILookup<int, string> categories) where T : StoryDto
    {
        dto.Categories = categories[dto.Id].ToList();
        return dto;
    }

    public const string CommunityParentAuthorName = "Phụ huynh";
    public const string CommunityCacheKeyPrefix = "community-stories:";

    // Lượt xem / thích / sao chỉ cần gần đúng. TTL ngắn nên truyện bị gỡ hay archive biến khỏi danh sách trong
    // tối đa 1 phút; mở truyện (GET .../media) vẫn luôn kiểm trạng thái mới nhất trong DB nên không đọc được bản đã gỡ.
    private static readonly TimeSpan CommunityCacheTtl = TimeSpan.FromMinutes(1);

    private static (bool Filter, int Age, string Band) ResolveTargetAge(StoryFilterRequestDto filter)
    {
        if (!filter.TargetAge.HasValue) return (false, 0, string.Empty);
        var age = filter.TargetAge.Value;
        if (age is < 6 or > 10) throw new BadRequestException("Tuổi phải từ 6 đến 10.");
        return (true, age, age <= 8 ? "6-8" : "9-10");
    }

    public static string CommunityCacheKey(StoryFilterRequestDto filter) =>
        CommunityCacheKeyPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(filter))));

    public Task<PagedResult<CommunityStoryDto>> GetPublishedCreatorStoriesAsync(StoryFilterRequestDto filter, CancellationToken cancellationToken = default) =>
        _cache.GetOrSetOrLoadAsync(CommunityCacheKey(filter), ct => LoadPublishedCreatorStoriesAsync(filter, ct),
            CommunityCacheTtl, cancellationToken);

    private async Task<PagedResult<CommunityStoryDto>> LoadPublishedCreatorStoriesAsync(StoryFilterRequestDto filter, CancellationToken cancellationToken)
    {
        var (filterByAge, targetAge, targetAgeBand) = ResolveTargetAge(filter);
        // Thư viện cộng đồng: chỉ truyện Creator đã được duyệt và công khai. Không bao giờ trả bản nháp hay truyện đã lưu trữ.
        Expression<Func<DomainStory, bool>> predicate = s =>
            !s.IsDeleted && s.Scope == StoryScope.Creator && s.IsPublished && s.Status == StoryStatus.Ready
            && s.ArchivedAt == null && s.TrashedAt == null && s.WorkspaceRemovedAt == null &&
            (!filter.AuthorUserId.HasValue || s.AuthorUserId == filter.AuthorUserId.Value) &&
            (string.IsNullOrEmpty(filter.Genre) || s.Genre == filter.Genre) &&
            (string.IsNullOrEmpty(filter.AgeBand) || s.AgeBand == filter.AgeBand) &&
            (!filterByAge || s.TargetAge == targetAge || (s.TargetAge == null && s.AgeBand == targetAgeBand)) &&
            (string.IsNullOrEmpty(filter.SearchTerm) || (s.Title != null && s.Title.Contains(filter.SearchTerm)) || (s.Description != null && s.Description.Contains(filter.SearchTerm)));

        var (items, totalCount) = await _unitOfWork.Repository<DomainStory>().GetPagedAsync(
            pageIndex: filter.PageIndex,
            pageSize: filter.PageSize,
            filter: predicate,
            orderBy: CommunityOrder(filter),
            includeProperties: "Author",
            cancellationToken: cancellationToken);

        var dtos = await BuildCommunityDtosAsync(items, cancellationToken);
        return new PagedResult<CommunityStoryDto>(dtos, totalCount, filter.PageIndex, filter.PageSize);
    }

    private async Task<List<CommunityStoryDto>> BuildCommunityDtosAsync(IReadOnlyList<DomainStory> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0) return [];

        var storyIds = items.Select(story => story.Id).ToList();
        // Đếm trong DB: số dòng trả về theo số truyện của trang, không theo số lượt đọc.
        var views = (await _unitOfWork.Repository<ReadingSession>().Query()
                .Where(session => storyIds.Contains(session.StoryId))
                .GroupBy(session => session.StoryId)
                .Select(group => new { StoryId = group.Key, Count = group.Count() })
                .ReadListAsync(cancellationToken))
            .ToDictionary(row => row.StoryId, row => row.Count);
        var favorites = (await _unitOfWork.Repository<ReadingProgress>().Query()
                .Where(progress => progress.IsFavorited && storyIds.Contains(progress.StoryId))
                .GroupBy(progress => progress.StoryId)
                .Select(group => new { StoryId = group.Key, Count = group.Count() })
                .ReadListAsync(cancellationToken))
            .ToDictionary(row => row.StoryId, row => row.Count);
        // Làm tròn ở đây, không làm trong SQL, để điểm hiển thị không đổi.
        var ratings = (await _unitOfWork.Repository<StoryRating>().Query()
                .Where(rating => rating.Status == StoryRatingStatus.Published && !rating.IsDeleted && storyIds.Contains(rating.StoryId))
                .GroupBy(rating => rating.StoryId)
                .Select(group => new { StoryId = group.Key, Sum = group.Sum(rating => rating.Rating), Count = group.Count() })
                .ReadListAsync(cancellationToken))
            .ToDictionary(row => row.StoryId, row => (
                Average: Math.Round((double)row.Sum / row.Count, 1, MidpointRounding.AwayFromZero),
                row.Count));

        // Giống luồng bé: bản IsCurrent (ChildStoryLookup) và quiz chung ParentStoryPackageId == null (ChildQuizService).
        var quizItems = _unitOfWork.Repository<QuizItem>().Query();
        var withQuiz = (await _unitOfWork.Repository<StoryVersion>().Query()
                .Where(version => version.IsCurrent && !version.IsDeleted && storyIds.Contains(version.StoryId)
                           && quizItems.Any(item => item.StoryVersionId == version.Id && item.ParentStoryPackageId == null && !item.IsDeleted))
                .Select(version => version.StoryId)
                .ReadListAsync(cancellationToken))
            .ToHashSet();

        // Giống ChildReadingService: audio TtsAudio Ready của bản hiện hành (không thuộc gói phụ huynh) có mốc thời gian từng chữ thì bé được tô sáng chữ.
        var mediaAssets = _unitOfWork.Repository<MediaAsset>().Query();
        var withHighlight = (await _unitOfWork.Repository<StoryVersion>().Query()
                .Where(version => version.IsCurrent && !version.IsDeleted && storyIds.Contains(version.StoryId)
                           && mediaAssets.Any(asset => asset.StoryVersionId == version.Id && asset.Type == MediaType.TtsAudio
                                                       && asset.ParentStoryPackageId == null && asset.Status == MediaStatus.Ready
                                                       && !asset.IsDeleted && asset.WordTimings != null && asset.WordTimings != ""))
                .Select(version => version.StoryId)
                .ReadListAsync(cancellationToken))
            .ToHashSet();

        var cover = await CoverResolverAsync(items, cancellationToken);
        var categories = await CategoryNamesAsync(storyIds, cancellationToken);
        var lessonMessages = await LessonMessagesAsync(storyIds, cancellationToken);
        return items.Select(story =>
        {
            var dto = WithCategories(Fill(new CommunityStoryDto(), story, cover), categories);
            dto.LessonMessage = lessonMessages.GetValueOrDefault(story.Id);
            dto.HasQuiz = withQuiz.Contains(story.Id);
            dto.HasWordHighlight = withHighlight.Contains(story.Id);
            dto.ViewCount = views.GetValueOrDefault(story.Id);
            dto.FavoriteCount = favorites.GetValueOrDefault(story.Id);
            if (ratings.TryGetValue(story.Id, out var rated))
            {
                dto.AverageRating = rated.Average;
                dto.RatingCount = rated.Count;
            }

            return dto;
        }).ToList();
    }

    /// <summary>
    /// Truyện công khai hợp với mục "Bé thích đọc về" của một bé. Chỉ phụ huynh sở hữu hồ sơ gọi được; bé chưa chọn chủ đề
    /// hoặc không có truyện khớp thì trả danh sách rỗng (không lấp bằng truyện ngẫu nhiên). Truyện thuộc danh mục
    /// phụ huynh đã chặn cho bé (SafetyPolicyCategory = Blocked) không bao giờ được gợi ý.
    /// </summary>
    public async Task<ChildRecommendedStoriesDto> GetRecommendedForChildAsync(
        int parentUserId, int childProfileId, PageRequest page, CancellationToken cancellationToken = default)
    {
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken);
        if (child == null || child.IsDeleted || child.Status == ChildProfileStatus.Deleted || child.OwnerUserId != parentUserId)
            throw new ForbiddenException("Bạn không có quyền với hồ sơ trẻ này.");

        var result = new ChildRecommendedStoriesDto
        {
            ChildProfileId = childProfileId,
            Stories = new PagedResult<CommunityStoryDto>(new List<CommunityStoryDto>(), 0, page.PageIndex, page.PageSize)
        };

        var learning = await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            item => item.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (learning == null) return result;

        var topics = (await _unitOfWork.Repository<LearningProfileTopic>().FindAsync(
                item => item.LearningProfileId == learning.Id && item.Relation == TopicRelation.FavoriteTopic,
                cancellationToken: cancellationToken))
            .Select(item => item.Topic.Trim()).Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        result.Interests = topics;
        result.HasInterests = topics.Count > 0;
        if (topics.Count == 0) return result;

        // Chủ đề của bé là chuỗi tự do trùng tên hiển thị (hoặc mã) của danh mục nội dung; so khớp không phân biệt hoa thường.
        var topicSet = topics.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matchedIds = (await _unitOfWork.Repository<ContentCategory>().FindAsync(
                category => category.IsActive, cancellationToken: cancellationToken))
            .Where(category => topicSet.Contains(category.DisplayName.Trim()) || topicSet.Contains(category.Code.Trim()))
            .Select(category => category.Id).ToList();

        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            item => item.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        var blockedIds = policy == null
            ? new List<int>()
            : (await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
                    item => item.SafetyPolicyId == policy.Id && item.Rule == PolicyRule.Blocked, cancellationToken: cancellationToken))
                .Select(item => item.ContentCategoryId).Distinct().ToList();
        matchedIds = matchedIds.Except(blockedIds).ToList();
        if (matchedIds.Count == 0) return result;

        var band = child.AgeBand == AgeBand.Age_6_8 ? "6-8" : "9-10";
        var age = child.Age;
        var links = _unitOfWork.Repository<StoryCategory>().Query();
        Expression<Func<DomainStory, bool>> predicate = s =>
            !s.IsDeleted && s.Scope == StoryScope.Creator && s.IsPublished && s.Status == StoryStatus.Ready
            && s.ArchivedAt == null && s.TrashedAt == null && s.WorkspaceRemovedAt == null
            && (age.HasValue ? s.TargetAge == age.Value || (s.TargetAge == null && s.AgeBand == band) : s.AgeBand == band)
            && links.Any(link => link.StoryId == s.Id && matchedIds.Contains(link.ContentCategoryId))
            && !links.Any(link => link.StoryId == s.Id && blockedIds.Contains(link.ContentCategoryId));

        var (items, totalCount) = await _unitOfWork.Repository<DomainStory>().GetPagedAsync(
            pageIndex: page.PageIndex,
            pageSize: page.PageSize,
            filter: predicate,
            orderBy: query => query
                .OrderByDescending(s => links.Count(link => link.StoryId == s.Id && matchedIds.Contains(link.ContentCategoryId)))
                .ThenByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id),
            includeProperties: "Author",
            cancellationToken: cancellationToken);

        result.Stories = new PagedResult<CommunityStoryDto>(
            await BuildCommunityDtosAsync(items, cancellationToken), totalCount, page.PageIndex, page.PageSize);
        return result;
    }

    /// <summary>Truyện công khai của người gọi; bỏ qua tác giả trong query string.</summary>
    public Task<PagedResult<CommunityStoryDto>> GetMyPublishedCreatorStoriesAsync(
        int creatorUserId, StoryFilterRequestDto filter, CancellationToken cancellationToken = default)
    {
        filter.AuthorUserId = creatorUserId;
        return GetPublishedCreatorStoriesAsync(filter, cancellationToken);
    }

    private Func<IQueryable<DomainStory>, IOrderedQueryable<DomainStory>> CommunityOrder(StoryFilterRequestDto filter)
    {
        var sessions = _unitOfWork.Repository<ReadingSession>().Query();
        var favorites = _unitOfWork.Repository<ReadingProgress>().Query();
        var ratings = _unitOfWork.Repository<StoryRating>().Query();
        var descending = filter.IsDescending;
        switch ((filter.OrderBy ?? string.Empty).Trim().ToLowerInvariant())
        {
            case OrderByViews:
                return query => ThenByCreatedAtAndId(descending
                    ? query.OrderByDescending(s => sessions.Count(session => session.StoryId == s.Id))
                    : query.OrderBy(s => sessions.Count(session => session.StoryId == s.Id)), descending);
            case OrderByFavorites:
                return query => ThenByCreatedAtAndId(descending
                    ? query.OrderByDescending(s => favorites.Count(progress => progress.IsFavorited && progress.StoryId == s.Id))
                    : query.OrderBy(s => favorites.Count(progress => progress.IsFavorited && progress.StoryId == s.Id)), descending);
            case OrderByRating:
                // Truyện chưa có đánh giá hiện tính là 0; bằng điểm thì xét số lượt.
                return query => ThenByCreatedAtAndId(descending
                    ? query
                        .OrderByDescending(s => ratings
                            .Where(r => r.StoryId == s.Id && r.Status == StoryRatingStatus.Published && !r.IsDeleted)
                            .Average(r => (double?)r.Rating) ?? 0)
                        .ThenByDescending(s => ratings
                            .Count(r => r.StoryId == s.Id && r.Status == StoryRatingStatus.Published && !r.IsDeleted))
                    : query
                        .OrderBy(s => ratings
                            .Where(r => r.StoryId == s.Id && r.Status == StoryRatingStatus.Published && !r.IsDeleted)
                            .Average(r => (double?)r.Rating) ?? 0)
                        .ThenBy(s => ratings
                            .Count(r => r.StoryId == s.Id && r.Status == StoryRatingStatus.Published && !r.IsDeleted)),
                    descending);
            default:
                return query => descending ? query.OrderByDescending(s => s.CreatedAt) : query.OrderBy(s => s.CreatedAt);
        }
    }

    private static IOrderedQueryable<DomainStory> ThenByCreatedAtAndId(IOrderedQueryable<DomainStory> ordered, bool descending) =>
        descending
            ? ordered.ThenByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
            : ordered.ThenBy(s => s.CreatedAt).ThenBy(s => s.Id);

    public async Task<StoryDto> GetStoryByIdAsync(int id, int currentUserId, CancellationToken cancellationToken = default)
    {
        var storyRepo = _unitOfWork.Repository<DomainStory>();
        // Truyện của phụ huynh khác trả 404 như truyện không tồn tại, để không lộ là truyện có thật.
        var story = await storyRepo.FirstOrDefaultAsync(
            s => s.Id == id && s.Scope == StoryScope.Parent && s.AuthorUserId == currentUserId && (s.Source != StorySource.Manual || s.CreateOperationId == null || s.CreateOperationId == ""),
            includeProperties: "Author", 
            cancellationToken: cancellationToken);

        if (story == null || story.Scope != StoryScope.Parent || StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story))
        {
            throw new NotFoundException("Câu chuyện", id);
        }

        var dto = WithCategories(MapToStoryDto(story, await CoverResolverAsync([story], cancellationToken)),
            await CategoryNamesAsync([story.Id], cancellationToken));
        if (ParentStoryContext.IsFamilyAiStory(story))
        {
            var delivered = await DeliveredChildCountsAsync([story.Id], cancellationToken);
            dto.FamilyChildProfileIds = ParentStoryContext.FamilyAudienceChildIds(story);
            dto.DeliveredChildCount = delivered.GetValueOrDefault(story.Id);
        }
        dto.LessonMessage = (await LessonMessagesAsync([story.Id], cancellationToken)).GetValueOrDefault(story.Id);
        return dto;
    }

    public async Task<StoryDto> CreateStoryAsync(int authorUserId, CreateStoryRequestDto request, CancellationToken cancellationToken = default)
    {
        var author = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(authorUserId, cancellationToken);
        if (author == null)
        {
            throw new NotFoundException("Tác giả", authorUserId);
        }

        var newStory = new DomainStory
        {
            Title = request.Title.Trim(),
            Description = request.Description?.Trim(),
            Content = request.Content,
            CoverImageUrl = request.CoverImageUrl,
            Genre = request.Genre,
            MoralLesson = request.MoralLesson,
            AgeBand = request.AgeBand,
            Language = request.Language,
            Source = request.IsAiGenerated ? StorySource.Ai : StorySource.Manual,
            Status = StoryStatus.Draft,
            IsPublished = false,
            AuthorUserId = authorUserId
        };

        var storyRepo = _unitOfWork.Repository<DomainStory>();
        await storyRepo.AddAsync(newStory, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        newStory.Author = author;
        return MapToStoryDto(newStory);
    }

    public async Task<StoryDto> UpdateStoryAsync(int id, int currentUserId, UpdateStoryRequestDto request, CancellationToken cancellationToken = default)
    {
        var storyRepo = _unitOfWork.Repository<DomainStory>();
        var story = await storyRepo.FirstOrDefaultAsync(
            s => s.Id == id && s.Scope == StoryScope.Parent && (s.Source != StorySource.Manual || s.CreateOperationId == null || s.CreateOperationId == ""),
            includeProperties: "Author",
            cancellationToken: cancellationToken);

        if (story == null || story.Scope != StoryScope.Parent || ParentStoryContext.UsesFamilyPackages(story))
        {
            throw new NotFoundException("Câu chuyện", id);
        }

        if (story.AuthorUserId != currentUserId)
        {
            throw new ForbiddenException("Bạn không có quyền chỉnh sửa câu chuyện của người khác.");
        }

        // Chỉ cho phép cập nhật metadata (Title/Description/CoverImageUrl) và metadata an toàn.
        // Content/MoralLesson là canonical của StoryVersion hiện tại - KHÔNG được sửa trực tiếp.
        // Supervisor phải dùng Review API (tạo version mới) hoặc ExistingStories API.
        if (request.Content != null && story.Source == StorySource.Manual)
        {
            throw new BadRequestException(
                "Không thể cập nhật trực tiếp content của Story nhập tay. Hãy dùng API /existing/content để tạo version mới.");
        }
        if (request.MoralLesson != null && story.Source == StorySource.Manual)
        {
            throw new BadRequestException(
                "Không thể cập nhật trực tiếp MoralLesson của Story nhập tay. Hãy dùng API /existing/content.");
        }

        if (request.Title != null) story.Title = request.Title.Trim();
        if (request.Description != null) story.Description = request.Description.Trim();
        if (request.CoverImageUrl != null) story.CoverImageUrl = request.CoverImageUrl;
        if (request.Genre != null) story.Genre = request.Genre;
        if (request.Content != null && story.Source == StorySource.Ai) story.Content = request.Content;
        if (request.MoralLesson != null && story.Source == StorySource.Ai) story.MoralLesson = request.MoralLesson;
        if (request.AgeBand != null)
        {
            story.AgeBand = request.AgeBand;
            // Đổi nhóm tuổi thì tuổi cụ thể cũ (nếu nằm ngoài nhóm mới) không còn đúng; bỏ đi để so theo nhóm tuổi.
            if (story.TargetAge is int target && (target <= 8 ? "6-8" : "9-10") != request.AgeBand) story.TargetAge = null;
        }
        if (request.Language != null) story.Language = request.Language;

        storyRepo.Update(story);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToStoryDto(story);
    }

    public async Task<bool> DeleteStoryAsync(int id, int currentUserId, CancellationToken cancellationToken = default)
    {
        var storyRepo = _unitOfWork.Repository<DomainStory>();
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(currentUserId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(id, cancellationToken);
            var story = await storyRepo.GetByIdAsync(id, cancellationToken);
            if (story == null || story.Scope != StoryScope.Parent || ParentStoryContext.UsesFamilyPackages(story))
            {
                throw new NotFoundException("Câu chuyện", id);
            }

            if (story.AuthorUserId != currentUserId)
            {
                throw new ForbiddenException("Bạn không có quyền xóa câu chuyện này.");
            }

            // Soft delete
            story.IsDeleted = true;
            story.AiActivityMode = AiActivityMode.None;
            story.AiActivityStartedAt = null;
            storyRepo.Update(story);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        return true;
    }

    public async Task<bool> PublishStoryAsync(int id, int currentUserId, CancellationToken cancellationToken = default)
    {
        var storyRepo = _unitOfWork.Repository<DomainStory>();
        var story = await storyRepo.GetByIdAsync(id, cancellationToken);
        if (story == null || story.Scope != StoryScope.Parent || ParentStoryContext.UsesFamilyPackages(story))
        {
            throw new NotFoundException("Câu chuyện", id);
        }

        if (story.AuthorUserId != currentUserId)
        {
            throw new ForbiddenException("Bạn không có quyền phát hành câu chuyện này.");
        }

        // Đóng lỗ hổng bypass Approval/Media:
        // Không một story nào (kể cả AI hay Manual) được publish nếu chưa qua Approval (Phase 4) và hoàn tất Media (Phase 5).
        // Story chỉ có thể publish khi đã đạt trạng thái Ready.
        if (story.Status != StoryStatus.Ready)
        {
            throw new ConflictException(
                $"CANNOT_BYPASS_APPROVAL_MEDIA: Không thể phát hành câu chuyện khi chưa hoàn tất phê duyệt và tạo Media (trạng thái hiện tại: {story.Status}).");
        }

        story.IsPublished = true;
        story.UnpublishedAt = null;
        story.PublishedAt ??= DateTime.UtcNow;
        storyRepo.Update(story);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }

    private static StoryDto MapToStoryDto(DomainStory story, Func<string?, string?>? cover = null) =>
        Fill(new StoryDto(), story, cover);

    private static T Fill<T>(T dto, DomainStory story, Func<string?, string?>? cover) where T : StoryDto
    {
        dto.Id = story.Id;
        dto.Title = story.Title ?? string.Empty;
        dto.Description = story.Description;
        dto.Content = story.Content;
        dto.CoverImageUrl = cover is null ? story.CoverImageUrl : cover(story.CoverImageUrl);
        dto.Genre = story.Genre;
        dto.MoralLesson = story.MoralLesson;
        dto.AgeBand = story.AgeBand;
        dto.TargetAge = story.TargetAge;
        dto.Language = story.Language;
        dto.Source = story.Source.ToString();
        dto.OutputMode = StoryPlatform.Application.Common.StoryOutputModeContract.Format(story.OutputMode);
        dto.Status = story.Status.ToString();
        dto.IsPublished = story.IsPublished;
        dto.PublishedAt = story.PublishedAt;
        dto.AuthorUserId = story.AuthorUserId;
        // Truyện phụ huynh từng chia sẻ: người đọc thấy bút danh đã duyệt, không bao giờ thấy tên thật (moderator và admin xem ở API riêng).
        dto.AuthorName = story is { Scope: StoryScope.Creator, Author.Role: UserRole.User }
            ? story.Author.CommunityPenName ?? CommunityParentAuthorName
            : story.Author?.FullName ?? story.Author?.Username;
        dto.AuthorIsPartner = story.Author?.CreatorTier == CreatorTier.Partner;
        dto.CreatedAt = story.CreatedAt;
        dto.UpdatedAt = story.UpdatedAt;
        return dto;
    }
}
