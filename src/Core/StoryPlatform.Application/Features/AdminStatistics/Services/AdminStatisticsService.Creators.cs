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
        _ = StatBuckets.Split(window, groupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var tiers = query.Tiers.Select(tier => tier.ToString()).ToHashSet();
        var statuses = query.Statuses.Select(status => status.ToString()).ToHashSet();
        var authorRoles = query.AuthorRoles.Select(role => role.ToString()).ToHashSet();

        var current = await _creatorStatistics.GetAdminActivityAsync(window.From, window.LastDay, cancellationToken);
        var creators = Filter(current.Overview);
        var (lots, used, _, lotSources) = await LoadAiCreditsAsync(
            previous?.From ?? window.From, window.ToExclusive, [], cancellationToken);
        // Lô RefundGrace là lượt trả lại của lô đã tính trước đó, không phải lượt cấp mới.
        var grantedByDay = CreditTotalsByDay(lots.Where(lot => lot.Source != CreditSource.RefundGrace), lot => lot.CreatedAt, lot => lot.Total);
        var usedByDay = CreditTotalsByDay(used, usage => usage.CreatedAt, usage => usage.Amount);
        var currentSummary = Summarize(creators, current.Overview.CreatorFundVnd, window);
        var activityByDay = ActivityByDay(current, creators);
        Dictionary<string, decimal>? previousSummary = null;
        ILookup<DateTime, CreatorActivityEvent>? previousActivityByDay = null;
        if (previous is not null)
        {
            var prior = await _creatorStatistics.GetAdminActivityAsync(previous.From, previous.LastDay, cancellationToken);
            var previousCreators = Filter(prior.Overview);
            previousSummary = Summarize(previousCreators, prior.Overview.CreatorFundVnd, previous);
            previousActivityByDay = ActivityByDay(prior, previousCreators);
        }

        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, bucket =>
        {
            var activity = bucket.From < window.From ? previousActivityByDay! : activityByDay;
            var counts = Days(bucket).SelectMany(day => activity[day]).ToLookup(item => item.Kind);
            return new()
            {
                ["storiesCreated"] = counts[CreatorActivityKind.StoryCreated].Count(),
                ["validReads"] = counts[CreatorActivityKind.ValidRead].Count(),
                ["views"] = counts[CreatorActivityKind.View].Count(),
                ["aiCreditsGranted"] = SumCredits(bucket, grantedByDay),
                ["aiCreditsUsed"] = SumCredits(bucket, usedByDay)
            };
        });

        return new CreatorsStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = currentSummary.ToDictionary(metric => metric.Key, metric => metric.Key is "activeCreators" or "favorites" or "publishedStories"
                ? StatBuckets.Metric(metric.Value, null)
                : StatBuckets.Metric(metric.Value, previousSummary?[metric.Key])),
            Series = series,
            PreviousSeries = previousSeries,
            CreditsUsedBySource = CreditsUsedBySource(
                used.Where(usage => window.Contains(usage.CreatedAt)), lotSources, currentSummary["aiCreditsUsed"]),
            ParentAuthors = creators.Count(row => !IsContentCreator(row)),
            EarningsByRole = ByRole(creators, row => row.EstimatedEarningsVnd),
            ValidReadsByRole = ByRole(creators, row => row.ValidReads),
            Creators = PageCreators(creators, query),
            ByTier = creators.Where(IsContentCreator).GroupBy(row => row.Tier).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => Breakdown(group.Key, group.Key, group.Count(), creators.Count(IsContentCreator))).ToList()
        };

        Dictionary<string, decimal> Summarize(
            List<AdminCreatorStatisticsRowDto> rows, long fund, StatWindow period)
        {
            var summary = SummarizeCreators(rows, fund);
            summary["aiCreditsGranted"] = SumCredits(period, grantedByDay);
            summary["aiCreditsUsed"] = SumCredits(period, usedByDay);
            return summary;
        }

        static ILookup<DateTime, CreatorActivityEvent> ActivityByDay(
            AdminCreatorActivity activity, List<AdminCreatorStatisticsRowDto> rows)
        {
            var creatorIds = rows.Select(row => row.CreatorUserId).ToHashSet();
            return activity.Events.Where(item => creatorIds.Contains(item.CreatorUserId)).ToLookup(item => item.At.Date);
        }

        List<AdminCreatorStatisticsRowDto> Filter(AdminCreatorStatisticsDto overview) => overview.Creators
            .Where(row => (tiers.Count == 0 || (IsContentCreator(row) && tiers.Contains(row.Tier))) &&
                          (statuses.Count == 0 || statuses.Contains(row.Status)) &&
                          (authorRoles.Count == 0 || authorRoles.Contains(row.AccountRole)))
            .ToList();
    }

    private static List<StatBreakdownRowDto> ByRole(
        List<AdminCreatorStatisticsRowDto> rows, Func<AdminCreatorStatisticsRowDto, long> valueOf)
    {
        var creators = rows.Where(IsContentCreator).Sum(valueOf);
        var parents = rows.Where(row => !IsContentCreator(row)).Sum(valueOf);
        return
        [
            Breakdown(nameof(UserRole.ContentCreator), "Nhà sáng tạo", creators, creators + parents),
            Breakdown(nameof(UserRole.User), "Phụ huynh", parents, creators + parents)
        ];
    }

    /// <summary>Phụ huynh có truyện chia sẻ nằm trong bảng và tổng tiền, nhưng không tính vào số nhà sáng tạo và cấp đối tác.</summary>
    private static bool IsContentCreator(AdminCreatorStatisticsRowDto row) => row.AccountRole == nameof(UserRole.ContentCreator);

    private static Dictionary<string, decimal> SummarizeCreators(
        IReadOnlyList<AdminCreatorStatisticsRowDto> creators, long creatorFund) => new()
    {
        ["totalCreators"] = creators.Count(IsContentCreator),
        ["activeCreators"] = creators.Count(row => IsContentCreator(row) && row.Status == nameof(AccountStatus.Active)),
        ["partnerCreators"] = creators.Count(row => IsContentCreator(row) && row.Tier == nameof(CreatorTier.Partner)),
        ["creatorsWithActivity"] = creators.Count(row => IsContentCreator(row) && (row.StoriesCreated > 0 || row.Views > 0)),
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
