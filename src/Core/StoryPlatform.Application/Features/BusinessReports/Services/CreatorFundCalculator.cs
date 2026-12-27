using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.BusinessReports.Services;

public static class CreatorFundCalculator
{
    public static async Task<long> CalculateAsync(
        IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
        DateTime from, DateTime toExclusive, Func<SubscriptionPlan, bool>? includePlan = null,
        CancellationToken cancellationToken = default)
    {
        var result = await CalculateManyAsync(unitOfWork, settings, plans, [(from, toExclusive)], includePlan,
            cancellationToken);
        return result[0];
    }

    /// <summary>Quỹ Creator của nhiều cửa sổ, tải dữ liệu một lần; mỗi cửa sổ làm tròn xuống một lần.</summary>
    public static async Task<IReadOnlyList<long>> CalculateManyAsync(
        IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
        IReadOnlyList<(DateTime From, DateTime ToExclusive)> windows, Func<SubscriptionPlan, bool>? includePlan = null,
        CancellationToken cancellationToken = default)
    {
        var shares = await ShareByWindowAsync(unitOfWork, settings, plans, windows, includePlan, cancellationToken);
        return shares.Select(window => (long)decimal.Floor(window.Total)).ToList();
    }

    /// <summary>
    /// Quỹ Creator của nhiều cửa sổ, mọi gói: ngày đã chốt lấy quỹ đã lưu (chia theo ngày, làm tròn xuống),
    /// ngày chưa chốt tính bằng <see cref="CalculateManyAsync"/>.
    /// </summary>
    public static async Task<IReadOnlyList<long>> CalculateWithClosedPeriodsAsync(
        IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
        IReadOnlyList<(DateTime From, DateTime ToExclusive)> windows, CancellationToken cancellationToken = default)
    {
        if (windows.Count == 0) return [];

        var minFrom = windows.Min(window => window.From);
        var maxToExclusive = windows.Max(window => window.ToExclusive);
        var periods = (await unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
                period => !period.IsDeleted && period.PeriodStart < maxToExclusive && period.PeriodEnd >= minFrom,
                cancellationToken: cancellationToken))
            .OrderBy(period => period.PeriodStart).ToList();

        var totals = new long[windows.Count];
        var openRanges = new List<(DateTime From, DateTime ToExclusive)>();
        var openRangeOwners = new List<int>();
        for (var index = 0; index < windows.Count; index++)
        {
            var (from, toExclusive) = windows[index];
            var lastDay = toExclusive.AddDays(-1);
            var cursor = from;
            foreach (var period in periods.Where(period => period.PeriodStart <= lastDay && period.PeriodEnd >= from))
            {
                var overlapStart = period.PeriodStart > from ? period.PeriodStart : from;
                var overlapEnd = period.PeriodEnd < lastDay ? period.PeriodEnd : lastDay;
                AddOpenRange(index, cursor, overlapStart);

                var overlapDays = (overlapEnd - overlapStart).Days + 1;
                var periodDays = (period.PeriodEnd - period.PeriodStart).Days + 1;
                totals[index] += overlapDays == periodDays
                    ? period.CreatorFundVnd
                    : (long)((decimal)period.CreatorFundVnd * overlapDays / periodDays);
                cursor = overlapEnd.AddDays(1);
            }

            AddOpenRange(index, cursor, toExclusive);
        }

        var openFunds = await CalculateManyAsync(unitOfWork, settings, plans, openRanges, includePlan: null, cancellationToken);
        for (var index = 0; index < openFunds.Count; index++) totals[openRangeOwners[index]] += openFunds[index];
        return totals;

        void AddOpenRange(int owner, DateTime from, DateTime toExclusive)
        {
            if (from >= toExclusive) return;
            openRanges.Add((from, toExclusive));
            openRangeOwners.Add(owner);
        }
    }

    /// <summary>Quỹ Creator của một cửa sổ, tách theo gói; làm tròn xuống theo từng gói nên tổng có thể nhỏ hơn
    /// <see cref="CalculateAsync"/> vài đồng.</summary>
    public static async Task<IReadOnlyDictionary<int, long>> CalculateByPlanAsync(
        IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
        (DateTime From, DateTime ToExclusive) window, Func<SubscriptionPlan, bool>? includePlan = null,
        CancellationToken cancellationToken = default)
    {
        var shares = await ShareByWindowAsync(unitOfWork, settings, plans, [window], includePlan, cancellationToken);
        return shares[0].ByPlan.ToDictionary(pair => pair.Key, pair => (long)decimal.Floor(pair.Value));
    }

    private static async Task<List<(decimal Total, Dictionary<int, decimal> ByPlan)>> ShareByWindowAsync(
        IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
        IReadOnlyList<(DateTime From, DateTime ToExclusive)> windows, Func<SubscriptionPlan, bool>? includePlan,
        CancellationToken cancellationToken)
    {
        var results = new List<(decimal Total, Dictionary<int, decimal> ByPlan)>();
        if (windows.Count == 0) return results;

        var from = windows.Min(window => window.From);
        var toExclusive = windows.Max(window => window.ToExclusive);
        var closedPeriods = await unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
            period => period.FundBasis == CreatorFundBasis.PaidAt, cancellationToken: cancellationToken);
        var paidAtRanges = closedPeriods
            .Select(period => (From: period.PeriodStart.Date, To: period.PeriodEnd.Date.AddDays(1)))
            .ToList();

        var overlappingCycles = await unitOfWork.Repository<UserSubscription>().FindAsync(
            cycle => cycle.StartAt < toExclusive && cycle.EndAt > from, cancellationToken: cancellationToken);
        var relevantPaymentIds = overlappingCycles.Select(cycle => cycle.PaymentId).ToHashSet();
        var planIds = plans.Values
            .Where(plan => plan.PlanType is PlanType.Reading or PlanType.Creative or PlanType.AddOn)
            .Where(plan => includePlan is null || includePlan(plan))
            .Select(plan => plan.Id).ToHashSet();
        var fallbackFrom = from.AddMonths(-1);
        var paymentRows = await unitOfWork.Repository<PaymentTransaction>().FindAsync(
            payment => payment.Status == PaymentStatus.Paid && planIds.Contains(payment.PlanId)
                && (relevantPaymentIds.Contains(payment.Id)
                    || (payment.PaidAt >= fallbackFrom && payment.PaidAt < toExclusive)),
            cancellationToken: cancellationToken);
        var payments = paymentRows
            .Where(payment => payment.PaidAt.HasValue)
            .ToDictionary(payment => payment.Id);

        var candidatePaymentIds = payments.Keys.ToHashSet();
        var cyclesByPayment = (await unitOfWork.Repository<UserSubscription>().FindAsync(
                cycle => candidatePaymentIds.Contains(cycle.PaymentId), cancellationToken: cancellationToken))
            .GroupBy(cycle => cycle.PaymentId)
            .ToDictionary(group => group.Key, group => group.OrderBy(cycle => cycle.Id).First());

        foreach (var window in windows)
        {
            // Cùng điều kiện tải dữ liệu như khi tính một cửa sổ riêng lẻ.
            var overlappingCyclesForWindow = overlappingCycles
                .Where(cycle => cycle.StartAt < window.ToExclusive && cycle.EndAt > window.From)
                .Select(cycle => cycle.PaymentId).ToHashSet();
            var fallbackFromForWindow = window.From.AddMonths(-1);
            decimal total = 0m;
            var byPlan = new Dictionary<int, decimal>();
            foreach (var payment in payments.Values.Where(payment =>
                         overlappingCyclesForWindow.Contains(payment.Id)
                         || (payment.PaidAt >= fallbackFromForWindow && payment.PaidAt < window.ToExclusive)))
            {
                var share = Share(payment, window);
                if (share == 0m) continue;
                total += share;
                byPlan[payment.PlanId] = byPlan.GetValueOrDefault(payment.PlanId) + share;
            }

            results.Add((total, byPlan));
        }

        return results;

        decimal Share(PaymentTransaction payment, (DateTime From, DateTime ToExclusive) window)
        {
            var plan = plans[payment.PlanId];
            if (plan.PlanType == PlanType.AddOn)
            {
                // Gói bổ sung có lượt đọc: tính trọn vào kỳ trả tiền theo tỷ lệ đã chốt. Không chia theo ngày vì ngày hết hạn
                // dời theo gói tháng, sẽ làm đổi số của kỳ đã chốt. Không có tỷ lệ thì không góp quỹ.
                return payment.PaidAt >= window.From && payment.PaidAt < window.ToExclusive
                    ? (decimal)payment.Amount * (payment.AddOnFundPercent ?? 0) / 100m
                    : 0m;
            }

            // Tỷ lệ chốt lúc mua gói; giao dịch chưa chốt thì dùng tỷ lệ đang cấu hình. 0 là tỷ lệ hợp lệ.
            var percent = payment.CycleFundPercent
                ?? (plan.PlanType == PlanType.Reading ? settings.ReadingFundPercent : settings.CreativeFundPercent);
            var share = (decimal)payment.Amount * percent / 100m;
            var paidAt = payment.PaidAt!.Value;

            if (paidAtRanges.Any(range => paidAt >= range.From && paidAt < range.To))
                return paidAt >= window.From && paidAt < window.ToExclusive ? share : 0m;

            DateTime startAt;
            DateTime endAt;
            if (cyclesByPayment.TryGetValue(payment.Id, out var cycle))
            {
                startAt = cycle.StartAt;
                endAt = cycle.EndAt;
            }
            else
            {
                startAt = paidAt;
                endAt = paidAt.AddMonths(1);
            }

            if (endAt <= startAt) return 0m;
            var overlapStart = startAt > window.From ? startAt : window.From;
            var overlapEnd = endAt < window.ToExclusive ? endAt : window.ToExclusive;
            return overlapEnd > overlapStart
                ? share * (overlapEnd - overlapStart).Ticks / (decimal)(endAt - startAt).Ticks
                : 0m;
        }
    }
}