using System.Globalization;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    private static readonly PlanType[] SellingPlanTypes =
        [PlanType.Reading, PlanType.Creative, PlanType.AddOn, PlanType.CreatorPack];

    private static readonly PaymentStatus[] RevenueStatuses =
        [PaymentStatus.Paid, PaymentStatus.Pending, PaymentStatus.Expired, PaymentStatus.MismatchAmount];

    public async Task<RevenueStatsTabDto> GetRevenueAsync(
        RevenueStatsQuery query, CancellationToken cancellationToken = default)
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
        var settings = _planSettings is null ? new PlanSettings() : await _planSettings.GetAsync(cancellationToken);

        var plans = (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
            .ToDictionary(plan => plan.Id);
        // Tải cả lịch sử Paid đến cuối kỳ để đếm người mua lại.
        var transactions = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => (item.Status == PaymentStatus.Paid && item.PaidAt < toExclusive)
                || (item.Status != PaymentStatus.Paid && item.CreatedAt >= queryFrom && item.CreatedAt < toExclusive),
            cancellationToken: cancellationToken);

        var planIds = query.PlanIds.ToHashSet();
        var planTypes = query.PlanTypes.ToHashSet();
        var statuses = query.Statuses.ToHashSet();
        var revenueExcluded = statuses.Count != 0 && !statuses.Contains(PaymentStatus.Paid);
        PlanType TypeOf(PaymentTransaction item) => plans.GetValueOrDefault(item.PlanId)?.PlanType ?? PlanType.Legacy;
        bool BoughtByParent(PaymentTransaction item) =>
            !plans.TryGetValue(item.PlanId, out var plan) || plan.Audience == PlanAudience.User;

        var candidates = transactions.Where(item =>
                (planIds.Count == 0 || planIds.Contains(item.PlanId))
                && (planTypes.Count == 0 || planTypes.Contains(TypeOf(item)))
                && (statuses.Count == 0 || statuses.Contains(item.Status))
                && TransactionDate(item) >= queryFrom)
            .ToList();

        // List, không dùng mảng: C# 14 gắn mảng.Contains vào ReadOnlySpan và EF không dịch được.
        var paidIds = candidates.Where(item => item.Status == PaymentStatus.Paid).Select(item => item.Id).ToList();
        var manualIds = new HashSet<int>();
        if (paidIds.Count != 0)
        {
            var marks = await _unitOfWork.Repository<AuditLog>().FindAsync(
                log => log.Action == "PaymentMarkedPaidManually"
                    && log.EntityType == nameof(PaymentTransaction) && paidIds.Contains(log.EntityId),
                cancellationToken: cancellationToken);
            manualIds = marks.Select(log => log.EntityId).ToHashSet();
        }

        bool IsManual(PaymentTransaction item) => manualIds.Contains(item.Id);
        bool MatchesConfirmation(PaymentTransaction item) => item.Status != PaymentStatus.Paid
            || query.Confirmation == PaymentConfirmationFilter.All
            || (query.Confirmation == PaymentConfirmationFilter.Manual) == IsManual(item);

        var filtered = candidates.Where(MatchesConfirmation).ToList();
        var parentPayments = transactions.Where(item => item.Status == PaymentStatus.Paid && BoughtByParent(item))
            .ToLookup(item => item.PayerUserId);
        var current = filtered.Where(item => TransactionDate(item) >= window.From).ToList();
        var paid = current.Where(item => item.Status == PaymentStatus.Paid).ToList();
        var currentSummary = Summarize(window, current, paid);
        Dictionary<string, decimal>? previousSummary = null;
        if (previous is not null)
        {
            var previousTransactions = filtered.Where(item => TransactionDate(item) < window.From).ToList();
            previousSummary = Summarize(previous, previousTransactions,
                previousTransactions.Where(item => item.Status == PaymentStatus.Paid).ToList());
        }

        var revenue = currentSummary["revenue"];
        var byPlanType = paid.ToLookup(TypeOf);
        var byStatus = current.ToLookup(item => item.Status);
        var paidByDate = paid.ToLookup(item => item.PaidAt!.Value.Date);

        return new RevenueStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            RevenueExcludedByStatusFilter = revenueExcluded,
            Summary = currentSummary.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, previousSummary?[metric.Key])),
            Series = buckets.Select(bucket =>
            {
                var bucketPaid = Enumerable.Range(0, bucket.Days)
                    .SelectMany(day => paidByDate[bucket.From.AddDays(day)]).ToList();
                return new StatSeriesPointDto
                {
                    BucketStart = bucket.From,
                    BucketEnd = bucket.LastDay,
                    Values = new()
                    {
                        ["revenue"] = TotalAmount(bucketPaid),
                        ["paidTransactions"] = bucketPaid.Count
                    }
                };
            }).ToList(),
            ByPlan = paid.GroupBy(item => item.PlanId).OrderBy(group => group.Key)
                .Select(group => Breakdown(group.Key.ToString(CultureInfo.InvariantCulture),
                    plans.GetValueOrDefault(group.Key)?.Name ?? "", TotalAmount(group), revenue))
                .ToList(),
            ByPlanType = SellingPlanTypes.Union(byPlanType.Select(group => group.Key))
                .Select(type => Breakdown(type.ToString(), type.ToString(), TotalAmount(byPlanType[type]), revenue))
                .ToList(),
            ByStatus = RevenueStatuses.Select(status =>
                Breakdown(status.ToString(), status.ToString(), byStatus[status].Count(), current.Count)).ToList(),
            ByConfirmation =
            [
                Breakdown("Auto", "Auto", revenue - currentSummary["manualPaidRevenue"], revenue),
                Breakdown("Manual", "Manual", currentSummary["manualPaidRevenue"], revenue)
            ],
            PlanOptions = plans.Values.OrderBy(plan => plan.Id).Select(plan => new StatOptionDto
            {
                Id = plan.Id,
                Name = plan.Name,
                Type = plan.PlanType.ToString(),
                IsActive = plan.IsActive
            }).ToList()
        };

        Dictionary<string, decimal> Summarize(
            StatWindow period, List<PaymentTransaction> periodTransactions, List<PaymentTransaction> periodPaid)
        {
            var total = TotalAmount(periodPaid);
            var buyers = periodPaid.Where(BoughtByParent).Select(item => item.PayerUserId).ToHashSet();
            var paidByType = periodPaid.ToLookup(TypeOf);
            var readingRevenue = TotalAmount(paidByType[PlanType.Reading]);
            var creativeRevenue = TotalAmount(paidByType[PlanType.Creative]);

            return new()
            {
                ["revenue"] = total,
                ["paidTransactions"] = periodPaid.Count,
                ["pendingTransactions"] = periodTransactions.Count(item => item.Status == PaymentStatus.Pending),
                ["expiredTransactions"] = periodTransactions.Count(item => item.Status == PaymentStatus.Expired),
                ["mismatchTransactions"] = periodTransactions.Count(item => item.Status == PaymentStatus.MismatchAmount),
                ["averageOrderValue"] = periodPaid.Count == 0 ? 0m : total / periodPaid.Count,
                ["buyingParents"] = buyers.Count,
                // Xét lần mua trước của phụ huynh đến cuối từng kỳ.
                ["repeatBuyingParents"] = buyers.Count(payer =>
                    parentPayments[payer].Where(item => item.PaidAt < period.ToExclusive).Take(2).Count() == 2),
                ["manualPaidRevenue"] = TotalAmount(periodPaid.Where(IsManual)),
                ["creatorFund"] = (readingRevenue * settings.ReadingFundPercent
                    + creativeRevenue * settings.CreativeFundPercent) / 100
            };
        }
    }

    private static DateTime? TransactionDate(PaymentTransaction item) =>
        item.Status == PaymentStatus.Paid ? item.PaidAt : item.CreatedAt;

    private static long TotalAmount(IEnumerable<PaymentTransaction> transactions) =>
        transactions.Sum(item => (long)item.Amount);
}
