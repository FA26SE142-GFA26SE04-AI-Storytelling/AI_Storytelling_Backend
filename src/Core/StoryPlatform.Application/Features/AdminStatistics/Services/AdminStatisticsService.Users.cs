using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<UsersStatsTabDto> GetUsersAsync(
        UsersStatsQuery query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var buckets = StatBuckets.Split(window, groupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var queryFrom = previous?.From ?? window.From;
        var toExclusive = window.ToExclusive;

        var parents = await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => user.Role == UserRole.User && user.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);
        var statuses = query.AccountStatuses.ToHashSet();
        var candidates = parents.Where(user => statuses.Count == 0 || statuses.Contains(user.Status)).ToList();
        // List, không dùng mảng: C# 14 gắn mảng.Contains vào ReadOnlySpan và EF không dịch được.
        var candidateIds = candidates.Select(user => user.Id).ToList();
        var children = await _unitOfWork.Repository<ChildProfile>().FindAsync(
            child => candidateIds.Contains(child.OwnerUserId) && child.CreatedAt < toExclusive
                && child.Status != ChildProfileStatus.Deleted,
            cancellationToken: cancellationToken);
        var childIds = children.Select(child => child.Id).ToList();
        var tokens = await _unitOfWork.Repository<RefreshToken>().FindAsync(
            token => candidateIds.Contains(token.UserAccountId) && token.IssuedAt >= queryFrom
                && token.IssuedAt < toExclusive,
            cancellationToken: cancellationToken);
        var sessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => childIds.Contains(session.ChildProfileId) && session.StartedAt >= queryFrom
                && session.StartedAt < toExclusive,
            cancellationToken: cancellationToken);

        var plans = (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
            .ToDictionary(plan => plan.Id);
        var payments = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => candidateIds.Contains(item.PayerUserId) && item.Status == PaymentStatus.Paid && item.PaidAt < toExclusive,
            cancellationToken: cancellationToken);
        var firstPaidByParent = payments
            .Where(item => !plans.TryGetValue(item.PlanId, out var plan) || plan.Audience == PlanAudience.User)
            .GroupBy(item => item.PayerUserId)
            .ToDictionary(group => group.Key, group => group.Min(item => item.PaidAt));

        var currentParents = FilterParents(window);
        var currentChildren = FilterChildren(window, currentParents);
        var currentActivity = ActivityByDay(window, currentParents, currentChildren);
        var currentSummary = Summarize(window, currentParents, currentChildren.Count, currentActivity);
        Dictionary<string, decimal>? previousSummary = null;
        if (previous is not null)
        {
            var previousParents = FilterParents(previous);
            var previousChildren = FilterChildren(previous, previousParents);
            previousSummary = Summarize(previous, previousParents, previousChildren.Count,
                ActivityByDay(previous, previousParents, previousChildren));
        }

        var total = currentSummary["totalAccounts"];
        var buyers = currentSummary["buyers"];
        var newAccountsByDay = currentParents.Where(user => user.CreatedAt >= window.From)
            .ToLookup(user => user.CreatedAt.Date);
        return new UsersStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = currentSummary.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, previousSummary?[metric.Key])),
            Series = buckets.Select(bucket => new StatSeriesPointDto
            {
                BucketStart = bucket.From,
                BucketEnd = bucket.LastDay,
                Values = new()
                {
                    ["newAccounts"] = Enumerable.Range(0, bucket.Days)
                        .Sum(day => newAccountsByDay[bucket.From.AddDays(day)].Count()),
                    ["activeAccounts"] = Enumerable.Range(0, bucket.Days)
                        .SelectMany(day => currentActivity[bucket.From.AddDays(day)]).Distinct().Count()
                }
            }).ToList(),
            ByStatus = currentParents.GroupBy(user => user.Status).OrderBy(group => group.Key)
                .Select(group => Breakdown(group.Key.ToString(), group.Key.ToString(), group.Count(), total)).ToList(),
            ByPurchase =
            [
                Breakdown("Buyer", "Buyer", buyers, total),
                Breakdown("NonBuyer", "NonBuyer", total - buyers, total)
            ]
        };

        bool IsBuyer(int userId, StatWindow period) =>
            firstPaidByParent.TryGetValue(userId, out var firstPaidAt) && firstPaidAt < period.ToExclusive;

        List<UserAccount> FilterParents(StatWindow period) => candidates
            .Where(user => user.CreatedAt < period.ToExclusive && (query.Purchase == PurchaseFilter.All
                || (query.Purchase == PurchaseFilter.Buyer) == IsBuyer(user.Id, period)))
            .ToList();

        List<ChildProfile> FilterChildren(StatWindow period, List<UserAccount> accounts)
        {
            var accountIds = accounts.Select(user => user.Id).ToHashSet();
            return children.Where(child => child.CreatedAt < period.ToExclusive && accountIds.Contains(child.OwnerUserId))
                .ToList();
        }

        ILookup<DateTime, int> ActivityByDay(StatWindow period, List<UserAccount> accounts, List<ChildProfile> profiles)
        {
            var accountIds = accounts.Select(user => user.Id).ToHashSet();
            var ownerByChild = profiles.ToDictionary(child => child.Id, child => child.OwnerUserId);
            return tokens.Where(token => accountIds.Contains(token.UserAccountId) && InWindow(token.IssuedAt, period))
                .Select(token => (Date: token.IssuedAt.Date, UserId: token.UserAccountId))
                .Concat(accounts.Where(user => user.LastLoginAt is DateTime at && InWindow(at, period))
                    .Select(user => (Date: user.LastLoginAt!.Value.Date, UserId: user.Id)))
                .Concat(sessions.Where(session => ownerByChild.ContainsKey(session.ChildProfileId)
                        && InWindow(session.StartedAt, period))
                    .Select(session => (Date: session.StartedAt.Date, UserId: ownerByChild[session.ChildProfileId])))
                .Distinct()
                .ToLookup(entry => entry.Date, entry => entry.UserId);
        }

        Dictionary<string, decimal> Summarize(
            StatWindow period, List<UserAccount> accounts, int childCount, ILookup<DateTime, int> activity)
        {
            var buyerCount = accounts.Count(user => IsBuyer(user.Id, period));
            return new()
            {
                ["totalAccounts"] = accounts.Count,
                ["newAccounts"] = accounts.Count(user => user.CreatedAt >= period.From),
                ["activeAccounts"] = activity.SelectMany(day => day).Distinct().Count(),
                ["suspendedAccounts"] = accounts.Count(user => user.Status == AccountStatus.Suspended),
                ["childProfiles"] = childCount,
                ["buyers"] = buyerCount,
                ["conversionRate"] = accounts.Count == 0 ? 0m
                    : Math.Round(buyerCount * 100m / accounts.Count, 1, MidpointRounding.AwayFromZero)
            };
        }

        static bool InWindow(DateTime at, StatWindow period) => at >= period.From && at < period.ToExclusive;
    }
}
