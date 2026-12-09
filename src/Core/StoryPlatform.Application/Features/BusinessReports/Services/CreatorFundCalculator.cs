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
        var closedPeriods = await unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
            period => period.FundBasis == CreatorFundBasis.PaidAt, cancellationToken: cancellationToken);
        var paidAtRanges = closedPeriods
            .Select(period => (From: period.PeriodStart.Date, To: period.PeriodEnd.Date.AddDays(1)))
            .ToList();

        var overlappingCycles = await unitOfWork.Repository<UserSubscription>().FindAsync(
            cycle => cycle.StartAt < toExclusive && cycle.EndAt > from, cancellationToken: cancellationToken);
        var relevantPaymentIds = overlappingCycles.Select(cycle => cycle.PaymentId).ToHashSet();
        var planIds = plans.Values
            .Where(plan => plan.PlanType is PlanType.Reading or PlanType.Creative)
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

        decimal total = 0m;
        foreach (var payment in payments.Values)
        {
            var plan = plans[payment.PlanId];
            var percent = plan.PlanType == PlanType.Reading
                ? settings.ReadingFundPercent
                : settings.CreativeFundPercent;
            var share = (decimal)payment.Amount * percent / 100m;
            var paidAt = payment.PaidAt!.Value;

            if (paidAtRanges.Any(range => paidAt >= range.From && paidAt < range.To))
            {
                if (paidAt >= from && paidAt < toExclusive) total += share;
                continue;
            }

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

            if (endAt <= startAt) continue;
            var overlapStart = startAt > from ? startAt : from;
            var overlapEnd = endAt < toExclusive ? endAt : toExclusive;
            if (overlapEnd > overlapStart)
                total += share * (overlapEnd - overlapStart).Ticks / (decimal)(endAt - startAt).Ticks;
        }

        return (long)decimal.Floor(total);
    }
}
