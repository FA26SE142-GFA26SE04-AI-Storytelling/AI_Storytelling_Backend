using System.Globalization;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    private static readonly PlanType[] SellingPlanTypes =
        [PlanType.Reading, PlanType.Creative, PlanType.AddOn, PlanType.CreatorPack];

    public async Task<RevenueStatsTabDto> GetRevenueAsync(
        RevenueStatsQuery query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        _ = StatBuckets.Split(window, groupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var toExclusive = window.ToExclusive;
        var settings = _planSettings is null ? new PlanSettings() : await _planSettings.GetAsync(cancellationToken);

        var plans = (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
            .ToDictionary(plan => plan.Id);
        // Tải cả lịch sử Paid đến cuối kỳ để đếm người mua lại.
        var transactions = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => item.Status == PaymentStatus.Paid && item.PaidAt < toExclusive,
            cancellationToken: cancellationToken);

        var planIds = query.PlanIds.ToHashSet();
        var planTypes = query.PlanTypes.ToHashSet();
        PlanType TypeOf(PaymentTransaction item) => plans.GetValueOrDefault(item.PlanId)?.PlanType ?? PlanType.Legacy;
        bool BoughtByParent(PaymentTransaction item) =>
            !plans.TryGetValue(item.PlanId, out var plan) || plan.Audience == PlanAudience.User;

        var filtered = transactions.Where(item =>
            (planIds.Count == 0 || planIds.Contains(item.PlanId))
            && (planTypes.Count == 0 || planTypes.Contains(TypeOf(item)))).ToList();
        var repeatPurchaseDates = transactions.Where(BoughtByParent)
            .GroupBy(item => item.PayerUserId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.PaidAt).Order().Skip(1).FirstOrDefault());

        var paid = PaidInWindow(filtered, window).ToList();
        var includePlan = (SubscriptionPlan plan) =>
            (planIds.Count == 0 || planIds.Contains(plan.Id))
            && (planTypes.Count == 0 || planTypes.Contains(plan.PlanType));
        var currentSummary = await SummarizeAsync(window, paid);
        var previousSummary = previous is null
            ? null
            : await SummarizeAsync(previous, PaidInWindow(filtered, previous).ToList());
        var paidByDay = PaidInWindow(filtered, new StatWindow(previous?.From ?? window.From, window.ToExclusive))
            .ToLookup(item => item.PaidAt!.Value.Date);
        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy,
            bucket => SalesMetrics(bucket, Days(bucket).SelectMany(day => paidByDay[day]).ToList(), out _));

        var revenue = currentSummary["revenue"];
        var byPlanType = paid.ToLookup(TypeOf);

        return new RevenueStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = currentSummary.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, previousSummary?[metric.Key])),
            Series = series,
            PreviousSeries = previousSeries,
            ByPlan = paid.GroupBy(item => item.PlanId).OrderBy(group => group.Key)
                .Select(group => Breakdown(group.Key.ToString(CultureInfo.InvariantCulture),
                    plans.GetValueOrDefault(group.Key)?.Name ?? "", TotalAmount(group), revenue))
                .ToList(),
            ByPlanType = SellingPlanTypes.Union(byPlanType.Select(group => group.Key))
                .Select(type => Breakdown(type.ToString(), type.ToString(), TotalAmount(byPlanType[type]), revenue))
                .ToList(),
            PlanOptions = plans.Values.OrderBy(plan => plan.Id).Select(plan => new StatOptionDto
            {
                Id = plan.Id,
                Name = plan.Name,
                Type = plan.PlanType.ToString(),
                IsActive = plan.IsActive
            }).ToList()
        };

        async Task<Dictionary<string, decimal>> SummarizeAsync(StatWindow period, List<PaymentTransaction> periodPaid)
        {
            var metrics = SalesMetrics(period, periodPaid, out var repeatBuyingParents);
            metrics["repeatBuyingParents"] = repeatBuyingParents;
            metrics["creatorFund"] = await CreatorFundCalculator.CalculateAsync(
                _unitOfWork, settings, plans, period.From, period.ToExclusive, includePlan, cancellationToken);
            return metrics;
        }

        Dictionary<string, decimal> SalesMetrics(
            StatWindow period, List<PaymentTransaction> periodPaid, out int repeatBuyingParents)
        {
            var total = TotalAmount(periodPaid);
            var buyers = periodPaid.Where(BoughtByParent).Select(item => item.PayerUserId).ToHashSet();
            repeatBuyingParents = buyers.Count(payer => repeatPurchaseDates[payer] < period.ToExclusive);

            return new()
            {
                ["revenue"] = total,
                ["paidTransactions"] = periodPaid.Count,
                ["averageOrderValue"] = periodPaid.Count == 0 ? 0m : (decimal)total / periodPaid.Count,
                ["buyingParents"] = buyers.Count,
                ["repeatRate"] = StatSeries.Rate(repeatBuyingParents, buyers.Count)
            };
        }
    }
}
