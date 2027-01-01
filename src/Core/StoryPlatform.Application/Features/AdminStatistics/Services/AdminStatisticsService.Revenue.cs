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
        [PlanType.Reading, PlanType.Creative, PlanType.AddOn, PlanType.CreatorMonthly, PlanType.CreatorPack];

    private const int TransactionListLimit = 100;

    public async Task<RevenueStatsTabDto> GetRevenueAsync(
        RevenueStatsQuery query, bool includePayers = false, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var toExclusive = window.ToExclusive;
        var settings = _planSettings is null ? new PlanSettings() : await _planSettings.GetAsync(cancellationToken);

        var plans = (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
            .ToDictionary(plan => plan.Id);
        // Tải cả lịch sử Paid đến cuối kỳ để đếm người mua lại, cùng giao dịch tạo trước cuối kỳ cho tình trạng giao dịch.
        var transactions = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => item.CreatedAt < toExclusive || (item.Status == PaymentStatus.Paid && item.PaidAt < toExclusive),
            cancellationToken: cancellationToken);
        var paidHistory = transactions.Where(item => item.Status == PaymentStatus.Paid && item.PaidAt < toExclusive).ToList();

        var planIds = query.PlanIds.ToHashSet();
        var planTypes = query.PlanTypes.ToHashSet();
        PlanType TypeOf(PaymentTransaction item) => plans.GetValueOrDefault(item.PlanId)?.PlanType ?? PlanType.Legacy;
        bool BoughtByParent(PaymentTransaction item) =>
            !plans.TryGetValue(item.PlanId, out var plan) || plan.Audience == PlanAudience.User;

        bool InPlanFilter(PaymentTransaction item) =>
            (planIds.Count == 0 || planIds.Contains(item.PlanId))
            && (planTypes.Count == 0 || planTypes.Contains(TypeOf(item)));
        var filtered = paidHistory.Where(InPlanFilter).ToList();
        var repeatPurchaseDates = paidHistory.Where(BoughtByParent)
            .GroupBy(item => item.PayerUserId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.PaidAt).Order().Skip(1).FirstOrDefault());

        var paid = PaidInWindow(filtered, window).ToList();
        var includePlan = (SubscriptionPlan plan) =>
            (planIds.Count == 0 || planIds.Contains(plan.Id))
            && (planTypes.Count == 0 || planTypes.Contains(plan.PlanType));
        var currentBuckets = StatBuckets.Split(window, groupBy);
        var previousBuckets = previous is null ? [] : StatBuckets.Split(previous, groupBy);
        // Bảng kỳ chốt nhỏ (mỗi tháng vài dòng): tải một lần, dùng cho quỹ chưa phân phối và khối chi trả.
        var closedPeriods = (await _unitOfWork.Repository<CreatorEarningPeriod>().GetAllAsync(cancellationToken))
            .Where(period => !period.IsDeleted).ToList();
        var allFundWindows = currentBuckets.Concat(previousBuckets).Concat([window]).Concat(previous is null ? [] : [previous]).ToList();
        var fundRanges = allFundWindows.Select(bucket => (bucket.From, bucket.ToExclusive)).ToList();
        // Quỹ đã chốt không lưu theo gói: chỉ khi không lọc gói mới lấy được số đã chốt, còn lại là số ước tính.
        var coversAllPlans = planIds.Count == 0 && planTypes.Count == 0;
        var fundValues = coversAllPlans
            ? await CreatorFundCalculator.CalculateWithClosedPeriodsAsync(
                _unitOfWork, settings, plans, fundRanges, cancellationToken)
            : await CreatorFundCalculator.CalculateManyAsync(
                _unitOfWork, settings, plans, fundRanges, includePlan, cancellationToken);
        var fundByBucket = currentBuckets.Concat(previousBuckets).Select((bucket, index) => (bucket, fundValues[index]))
            .ToDictionary(item => (item.bucket.From, item.bucket.ToExclusive), item => (decimal)item.Item2);
        var summaryFundByWindow = new Dictionary<(DateTime From, DateTime ToExclusive), decimal>
        {
            [(window.From, window.ToExclusive)] = fundValues[allFundWindows.Count - (previous is null ? 1 : 2)]
        };
        if (previous is not null)
            summaryFundByWindow[(previous.From, previous.ToExclusive)] = fundValues[^1];
        var currentSummary = Summarize(window, paid, summaryFundByWindow);
        var previousSummary = previous is null
            ? null
            : Summarize(previous, PaidInWindow(filtered, previous).ToList(), summaryFundByWindow);
        var paidByDay = PaidInWindow(filtered, new StatWindow(previous?.From ?? window.From, window.ToExclusive))
            .ToLookup(item => item.PaidAt!.Value.Date);
        decimal Retained(StatWindow period)
        {
            if (!coversAllPlans) return 0m;
            decimal total = 0;
            foreach (var item in closedPeriods)
            {
                var retained = Math.Max(0L, item.CreatorFundVnd - item.DistributedVnd);
                var days = (item.PeriodEnd.Date - item.PeriodStart.Date).Days + 1;
                if (days <= 0) continue;
                var overlapStart = item.PeriodStart.Date > period.From.Date ? item.PeriodStart.Date : period.From.Date;
                var periodEnd = period.ToExclusive.Date.AddDays(-1);
                var overlapEnd = item.PeriodEnd.Date < periodEnd ? item.PeriodEnd.Date : periodEnd;
                var overlapDays = Math.Max(0, (overlapEnd - overlapStart).Days + 1);
                total += (decimal)retained * overlapDays / days;
            }
            return decimal.Floor(total);
        }
        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, bucket =>
        {
            var metrics = SalesMetrics(bucket, Days(bucket).SelectMany(day => paidByDay[day]).ToList(), out _);
            metrics["creatorFund"] = fundByBucket[(bucket.From, bucket.ToExclusive)];
            metrics["undistributedFund"] = Retained(bucket);
            metrics["platformProfit"] = metrics["revenue"] - metrics["creatorFund"] + metrics["undistributedFund"];
            return metrics;
        });

        var revenue = currentSummary["revenue"];
        var byPlanType = paid.ToLookup(TypeOf);

        var planFund = await CreatorFundCalculator.CalculateByPlanAsync(_unitOfWork, settings, plans,
            (window.From, window.ToExclusive), includePlan, cancellationToken);
        // Lần chi thuộc ngày chuyển khoản, có thể được ghi nhận sau cuối kỳ; số dư thì theo sổ tới cuối kỳ.
        var payoutEntries = await _unitOfWork.Repository<CreatorBalanceEntry>().FindAsync(
            entry => !entry.IsDeleted && (entry.CreatedAt < toExclusive
                || (entry.TransferredOn >= window.From && entry.TransferredOn < toExclusive)),
            cancellationToken: cancellationToken);
        var payoutPeriods = closedPeriods.Where(period => period.ClosedAt >= window.From && period.ClosedAt < toExclusive).ToList();
        var manualAuditIds = await _unitOfWork.Repository<AuditLog>().FindAsync(
            log => log.Action == "PaymentMarkedPaidManually" && log.EntityType == nameof(PaymentTransaction),
            cancellationToken: cancellationToken);
        var manualIds = manualAuditIds.Select(log => log.EntityId).ToHashSet();
        var healthPaid = transactions.Where(InPlanFilter).Where(item => item.Status == PaymentStatus.Paid && item.PaidAt >= window.From && item.PaidAt < window.ToExclusive).ToList();
        var healthCreated = transactions.Where(InPlanFilter).Where(item => item.CreatedAt >= window.From && item.CreatedAt < window.ToExclusive).ToList();
        var payoutRows = payoutEntries.Where(entry => entry.Type == CreatorBalanceEntryType.Payout && entry.CancelledAt == null
            && (entry.TransferredOn ?? entry.CreatedAt) >= window.From && (entry.TransferredOn ?? entry.CreatedAt) < window.ToExclusive).ToList();
        var balances = payoutEntries.Where(entry => entry.CreatedAt < toExclusive).GroupBy(entry => entry.CreatorUserId)
            .Select(group => (AuthorId: group.Key, AmountVnd: group.Sum(entry => entry.AmountVnd)))
            .Where(balance => balance.AmountVnd > 0).ToList();
        var paidAuthorIds = payoutRows.Select(entry => entry.CreatorUserId).Distinct().ToList();
        var authorIds = paidAuthorIds.Union(balances.Select(balance => balance.AuthorId)).ToList();
        // Tính cả tài khoản đã xóa: phụ huynh nhận tiền rồi xóa tài khoản vẫn phải đếm là phụ huynh.
        var parentIds = authorIds.Count == 0 ? [] : (await _unitOfWork.Repository<UserAccount>().GetPagedIncludingDeletedAsync(
            1, authorIds.Count, user => authorIds.Contains(user.Id) && user.Role == UserRole.User,
            users => users.OrderBy(user => user.Id), cancellationToken)).Items
            .Select(user => user.Id).ToHashSet();
        var planDetails = paid.GroupBy(item => item.PlanId).ToDictionary(group => group.Key, group => group.ToList());
        var detailPlans = planDetails.Keys.Union(planFund.Where(pair => pair.Value > 0).Select(pair => pair.Key))
            .Where(id => plans.ContainsKey(id)).Select(id =>
            {
                var plan = plans[id]; var rows = planDetails.GetValueOrDefault(id) ?? [];
                var revenueValue = rows.Sum(item => (long)item.Amount); var fundValue = planFund.GetValueOrDefault(id);
                var profit = revenueValue - fundValue;
                return new RevenuePlanDetailDto { PlanId = id, PlanName = plan.Name, PlanType = plan.PlanType.ToString(),
                    PaidTransactions = rows.Count, RevenueVnd = revenueValue, CreatorFundVnd = fundValue,
                    ProfitVnd = profit, MarginPercent = revenueValue == 0 ? null : Math.Round(profit * 100m / revenueValue, 1) };
            }).OrderByDescending(row => row.RevenueVnd).ThenBy(row => row.PlanId).ToList();

        var listed = paid.OrderByDescending(item => item.PaidAt).ThenByDescending(item => item.Id)
            .Take(TransactionListLimit).ToList();
        var payerNames = includePayers ? await PayerNamesAsync(listed, cancellationToken) : [];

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
            }).ToList(),
            CreatorPayouts = new RevenueCreatorPayoutsDto
            {
                ClosedEarningsVnd = payoutPeriods.Sum(period => period.DistributedVnd),
                ClosedFundVnd = payoutPeriods.Sum(period => period.CreatorFundVnd),
                RetainedFundVnd = payoutPeriods.Sum(period => Math.Max(0L, period.CreatorFundVnd - period.DistributedVnd)),
                PaidOutVnd = payoutRows.Sum(entry => -entry.AmountVnd), PayoutCount = payoutRows.Count,
                CreatorsPaid = paidAuthorIds.Count, ParentsPaid = paidAuthorIds.Count(parentIds.Contains),
                OutstandingBalanceVnd = balances.Sum(balance => balance.AmountVnd), CreatorsWithBalance = balances.Count,
                ParentsWithBalance = balances.Count(balance => parentIds.Contains(balance.AuthorId))
            },
            PlanDetails = detailPlans,
            Transactions = new RevenueTransactionListDto
            {
                TotalCount = paid.Count,
                PayersVisible = includePayers,
                Items = listed.Select(item => new RevenueTransactionRowDto
                {
                    Id = item.Id,
                    PaidAt = item.PaidAt!.Value,
                    PlanName = plans.GetValueOrDefault(item.PlanId)?.Name ?? "",
                    PlanType = TypeOf(item).ToString(),
                    AmountVnd = item.Amount,
                    PayerName = payerNames.GetValueOrDefault(item.PayerUserId)
                }).ToList()
            },
            TransactionHealth = new RevenueTransactionHealthDto
            {
                Paid = healthPaid.Count,
                Pending = healthCreated.Count(item => item.Status == PaymentStatus.Pending),
                Expired = healthCreated.Count(item => item.Status == PaymentStatus.Expired),
                MismatchAmount = healthCreated.Count(item => item.Status == PaymentStatus.MismatchAmount),
                MismatchAmountVnd = healthCreated.Where(item => item.Status == PaymentStatus.MismatchAmount).Sum(item => (long)item.Amount),
                ManuallyMarkedPaid = healthPaid.Count(item => manualIds.Contains(item.Id)),
                ManuallyMarkedPaidVnd = healthPaid.Where(item => manualIds.Contains(item.Id)).Sum(item => (long)item.Amount),
                PaymentSuccessRate = healthCreated.Count == 0 ? null : Math.Round(
                    healthCreated.Count(item => item.Status == PaymentStatus.Paid) * 100m / healthCreated.Count, 1)
            }
        };

        Dictionary<string, decimal> Summarize(StatWindow period, List<PaymentTransaction> periodPaid,
            IReadOnlyDictionary<(DateTime From, DateTime ToExclusive), decimal> fundByWindow)
        {
            var metrics = SalesMetrics(period, periodPaid, out var repeatBuyingParents);
            metrics["repeatBuyingParents"] = repeatBuyingParents;
            metrics["creatorFund"] = fundByWindow[(period.From, period.ToExclusive)];
            metrics["undistributedFund"] = Retained(period);
            metrics["platformProfit"] = metrics["revenue"] - metrics["creatorFund"] + metrics["undistributedFund"];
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

    /// <summary>Tên người mua theo id, tính cả tài khoản đã xóa để giao dịch cũ vẫn có tên.</summary>
    private async Task<Dictionary<int, string>> PayerNamesAsync(
        List<PaymentTransaction> transactions, CancellationToken cancellationToken)
    {
        var ids = transactions.Select(item => item.PayerUserId).Distinct().ToList();
        if (ids.Count == 0) return [];

        var payers = await _unitOfWork.Repository<UserAccount>().GetPagedIncludingDeletedAsync(
            1, ids.Count, user => ids.Contains(user.Id), users => users.OrderBy(user => user.Id), cancellationToken);
        return payers.Items.ToDictionary(user => user.Id,
            user => string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName);
    }
}
