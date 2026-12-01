using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<CreatorsStatsTabDto> GetCreatorsAsync(
        CreatorsStatsQuery query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var buckets = StatBuckets.Split(window, groupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var tiers = query.Tiers.Select(tier => tier.ToString()).ToHashSet();
        var statuses = query.Statuses.Select(status => status.ToString()).ToHashSet();

        var current = await _creatorStatistics.GetAdminActivityAsync(window.From, window.LastDay, cancellationToken);
        var creators = Filter(current.Overview);
        var currentSummary = SummarizeCreators(creators, current.Overview.CreatorFundVnd);
        Dictionary<string, decimal>? previousSummary = null;
        if (previous is not null)
        {
            var prior = await _creatorStatistics.GetAdminActivityAsync(previous.From, previous.LastDay, cancellationToken);
            previousSummary = SummarizeCreators(Filter(prior.Overview), prior.Overview.CreatorFundVnd);
        }

        var creatorIds = creators.Select(row => row.CreatorUserId).ToHashSet();
        var activityByDay = current.Events.Where(activity => creatorIds.Contains(activity.CreatorUserId))
            .ToLookup(activity => activity.At.Date);

        return new CreatorsStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = currentSummary.ToDictionary(metric => metric.Key, metric => metric.Key is "activeCreators" or "favorites"
                ? StatBuckets.Metric(metric.Value, null)
                : StatBuckets.Metric(metric.Value, previousSummary?[metric.Key])),
            Series = buckets.Select(bucket =>
            {
                var counts = Enumerable.Range(0, bucket.Days)
                    .SelectMany(day => activityByDay[bucket.From.AddDays(day)])
                    .ToLookup(activity => activity.Kind);
                return new StatSeriesPointDto
                {
                    BucketStart = bucket.From,
                    BucketEnd = bucket.LastDay,
                    Values = new()
                    {
                        ["storiesCreated"] = counts[CreatorActivityKind.StoryCreated].Count(),
                        ["validReads"] = counts[CreatorActivityKind.ValidRead].Count(),
                        ["views"] = counts[CreatorActivityKind.View].Count()
                    }
                };
            }).ToList(),
            Creators = PageCreators(creators, query),
            ByTier = creators.GroupBy(row => row.Tier).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => Breakdown(group.Key, group.Key, group.Count(), creators.Count)).ToList()
        };

        List<AdminCreatorStatisticsRowDto> Filter(AdminCreatorStatisticsDto overview) => overview.Creators
            .Where(row => (tiers.Count == 0 || tiers.Contains(row.Tier)) &&
                          (statuses.Count == 0 || statuses.Contains(row.Status)))
            .ToList();
    }

    private static Dictionary<string, decimal> SummarizeCreators(
        IReadOnlyList<AdminCreatorStatisticsRowDto> creators, long creatorFund) => new()
    {
        ["totalCreators"] = creators.Count,
        ["activeCreators"] = creators.Count(row => row.Status == nameof(AccountStatus.Active)),
        ["partnerCreators"] = creators.Count(row => row.Tier == nameof(CreatorTier.Partner)),
        ["creatorsWithActivity"] = creators.Count(row => row.StoriesCreated > 0 || row.Views > 0),
        ["storiesCreated"] = creators.Sum(row => row.StoriesCreated),
        ["publishedStories"] = creators.Sum(row => row.PublishedStories),
        ["views"] = creators.Sum(row => row.Views),
        ["favorites"] = creators.Sum(row => row.Favorites),
        ["validReads"] = creators.Sum(row => row.ValidReads),
        ["estimatedEarnings"] = creators.Sum(row => row.EstimatedEarningsVnd),
        ["creatorFund"] = creatorFund
    };

    private static PagedResult<AdminCreatorStatisticsRowDto> PageCreators(
        List<AdminCreatorStatisticsRowDto> creators, CreatorsStatsQuery query)
    {
        var search = query.Search;
        var matches = string.IsNullOrEmpty(search)
            ? creators
            : creators.Where(row => row.Username.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.FullName?.Contains(search, StringComparison.OrdinalIgnoreCase) == true).ToList();
        var pageIndex = Math.Max(1, query.PageIndex);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var offset = (pageIndex - 1L) * pageSize;
        if (offset >= matches.Count)
        {
            return new([], matches.Count, pageIndex, pageSize);
        }

        Func<AdminCreatorStatisticsRowDto, long> sortKey = query.SortBy switch
        {
            CreatorSortBy.EstimatedEarnings => row => row.EstimatedEarningsVnd,
            CreatorSortBy.Views => row => row.Views,
            CreatorSortBy.StoriesCreated => row => row.StoriesCreated,
            CreatorSortBy.Favorites => row => row.Favorites,
            _ => row => row.ValidReads
        };
        var sorted = query.SortDir == SortDirection.Asc
            ? matches.OrderBy(sortKey)
            : matches.OrderByDescending(sortKey);
        var items = sorted.ThenBy(row => row.CreatorUserId).Skip((int)offset).Take(pageSize).ToList();
        return new(items, matches.Count, pageIndex, pageSize);
    }
}
