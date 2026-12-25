using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.BusinessReports.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.BusinessReports.Services;

public class RevenueStatisticsService : IRevenueStatisticsService
{
    // Tỷ lệ quỹ Creator được phân bổ theo thời gian chu kỳ gói; Admin có thể cấu hình tỷ lệ.

    // Luôn hiện đủ các loại gói đang bán và Gói Creator mua một lần cũ, kể cả khi kỳ không có giao dịch.
    private static readonly PlanType[] ReportedPlanTypes =
        [PlanType.Reading, PlanType.Creative, PlanType.AddOn, PlanType.CreatorMonthly, PlanType.CreatorPack];

    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanSettingsProvider? _planSettings;

    /// <param name="planSettings">Tỷ lệ quỹ Creator do Admin cấu hình; null thì dùng mặc định 30% / 10%.</param>
    public RevenueStatisticsService(IUnitOfWork unitOfWork, IPlanSettingsProvider? planSettings = null)
    {
        _unitOfWork = unitOfWork;
        _planSettings = planSettings;
    }

    public async Task<RevenueStatisticsDto> GetAsync(
        DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(periodStart, periodEnd);
        var settings = _planSettings == null ? new PlanSettings() : await _planSettings.GetAsync(cancellationToken);
        var plans = (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
            .ToDictionary(plan => plan.Id);

        var transactions = _unitOfWork.Repository<PaymentTransaction>();
        // Doanh thu: chỉ giao dịch Paid, theo PaidAt, dùng số tiền lưu trên giao dịch.
        var paid = await transactions.FindAsync(
            item => item.Status == PaymentStatus.Paid && item.PaidAt >= from && item.PaidAt < toExclusive,
            cancellationToken: cancellationToken);
        var unpaidCreated = await transactions.FindAsync(
            item => item.Status != PaymentStatus.Paid && item.CreatedAt >= from && item.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);
        var byPlan = paid
            .GroupBy(item => item.PlanId)
            .Select(group =>
            {
                plans.TryGetValue(group.Key, out var plan);
                return new PlanRevenueDto
                {
                    PlanId = group.Key,
                    PlanName = plan?.Name ?? string.Empty,
                    PlanType = (plan?.PlanType ?? PlanType.Legacy).ToString(),
                    TransactionCount = group.Count(),
                    RevenueVnd = group.Sum(item => (long)item.Amount)
                };
            })
            .OrderBy(row => row.PlanId)
            .ToList();

        var byPlanType = ReportedPlanTypes
            .Select(type => type.ToString())
            .Union(byPlan.Select(row => row.PlanType))
            .Select(type => new PlanTypeRevenueDto
            {
                PlanType = type,
                TransactionCount = byPlan.Where(row => row.PlanType == type).Sum(row => row.TransactionCount),
                RevenueVnd = byPlan.Where(row => row.PlanType == type).Sum(row => row.RevenueVnd)
            })
            .ToList();
        // Người mua là phụ huynh: giao dịch của gói dành cho phụ huynh (Gói Creator do Creator mua nên không tính).
        // Mua lại: người mua trong kỳ mà tính đến cuối kỳ đã có từ 2 giao dịch Paid như vậy.
        bool BoughtByParent(PaymentTransaction item) =>
            !plans.TryGetValue(item.PlanId, out var plan) || plan.Audience == PlanAudience.User;
        var buyers = paid.Where(BoughtByParent).Select(item => item.PayerUserId).ToHashSet();
        var paidUntilPeriodEnd = await transactions.FindAsync(
            item => item.Status == PaymentStatus.Paid && item.PaidAt < toExclusive,
            cancellationToken: cancellationToken);
        var repeatBuyers = paidUntilPeriodEnd
            .Where(item => buyers.Contains(item.PayerUserId) && BoughtByParent(item))
            .GroupBy(item => item.PayerUserId)
            .Count(group => group.Count() >= 2);

        var manualMarks = (await _unitOfWork.Repository<AuditLog>().FindAsync(
                log => log.Action == "PaymentMarkedPaidManually" && log.EntityType == nameof(PaymentTransaction),
                cancellationToken: cancellationToken))
            .Select(log => log.EntityId)
            .ToHashSet();
        var manuallyPaid = paid.Where(item => manualMarks.Contains(item.Id)).ToList();

        // Lượt cấp và lượt dùng chỉ tính lượt AI; lượt gửi duyệt của Creator là đơn vị khác.
        var lotsGranted = await _unitOfWork.Repository<CreditLot>().FindAsync(
            // Lô RefundGrace là lượt trả lại của lô đã tính trước đó, không phải lượt cấp mới.
            lot => lot.CreditType == CreditType.AI && lot.Source != CreditSource.RefundGrace && lot.CreatedAt >= from && lot.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);
        var usages = await _unitOfWork.Repository<CreditUsage>().FindAsync(
            // Lượt AI đã trả lại (lỗi, bị chặn, từ chối dàn ý) không tính là đã dùng.
            usage => usage.Reason != CreditUsageReason.PublicSubmission && usage.RefundedAt == null
                     && usage.CreatedAt >= from && usage.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);

        var creatorFund = await CalculateCreatorFundAsync(settings, plans, from, toExclusive, cancellationToken);

        return new RevenueStatisticsDto
        {
            PeriodStart = from,
            PeriodEnd = toExclusive.AddDays(-1),
            TotalRevenueVnd = paid.Sum(item => (long)item.Amount),
            PaidTransactionCount = paid.Count,
            TransactionsByStatus = new TransactionStatusCountsDto
            {
                Paid = paid.Count,
                Pending = unpaidCreated.Count(item => item.Status == PaymentStatus.Pending),
                Expired = unpaidCreated.Count(item => item.Status == PaymentStatus.Expired),
                MismatchAmount = unpaidCreated.Count(item => item.Status == PaymentStatus.MismatchAmount)
            },
            RevenueByPlan = byPlan,
            RevenueByPlanType = byPlanType,
            BuyingParents = buyers.Count,
            RepeatBuyingParents = repeatBuyers,
            ManuallyMarkedPaidCount = manuallyPaid.Count,
            ManuallyMarkedPaidRevenueVnd = manuallyPaid.Sum(item => (long)item.Amount),
            CreditsGranted = lotsGranted.Sum(lot => lot.Total),
            CreditsGrantedBySource = lotsGranted
                .GroupBy(lot => lot.Source)
                .OrderBy(group => group.Key)
                .Select(group => new CreditSourceCountDto { Source = group.Key.ToString(), Credits = group.Sum(lot => lot.Total) })
                .ToList(),
            CreditsUsed = usages.Sum(usage => usage.Amount),
            ReadingFundRate = settings.ReadingFundPercent / 100m,
            CreativeFundRate = settings.CreativeFundPercent / 100m,
            // Chỉ CreatorFundVnd dùng thời gian chu kỳ; các chỉ số doanh thu ở trên vẫn theo PaidAt.
            CreatorFundVnd = creatorFund
        };
    }

    private async Task<long> CalculateCreatorFundAsync(
        PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
        DateTime from, DateTime toExclusive, CancellationToken cancellationToken)
    {
        var lastDay = toExclusive.AddDays(-1);
        var periods = (await _unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
            period => period.PeriodStart <= lastDay && period.PeriodEnd >= from,
            cancellationToken: cancellationToken)).OrderBy(period => period.PeriodStart).ToList();
        if (periods.Count == 0)
        {
            return await CreatorFundCalculator.CalculateAsync(
                _unitOfWork, settings, plans, from, toExclusive, includePlan: null, cancellationToken);
        }

        long total = 0;
        var cursor = from;
        foreach (var period in periods)
        {
            var overlapStart = period.PeriodStart > from ? period.PeriodStart : from;
            var overlapEnd = period.PeriodEnd < lastDay ? period.PeriodEnd : lastDay;
            if (cursor < overlapStart)
            {
                total += await CreatorFundCalculator.CalculateAsync(
                    _unitOfWork, settings, plans, cursor, overlapStart, includePlan: null, cancellationToken);
            }

            var overlapDays = (overlapEnd - overlapStart).Days + 1;
            var periodDays = (period.PeriodEnd - period.PeriodStart).Days + 1;
            total += overlapDays == periodDays
                ? period.CreatorFundVnd
                : (long)((decimal)period.CreatorFundVnd * overlapDays / periodDays);
            cursor = overlapEnd.AddDays(1);
        }

        if (cursor < toExclusive)
        {
            total += await CreatorFundCalculator.CalculateAsync(
                _unitOfWork, settings, plans, cursor, toExclusive, includePlan: null, cancellationToken);
        }

        return total;
    }
}

/// <summary>
/// Kỳ báo cáo tính trọn ngày theo UTC và gồm cả ngày kết thúc: [PeriodStart 00:00, ngày sau PeriodEnd 00:00).
/// Màn Admin gửi ngày đầu và ngày cuối kỳ, nên ngày cuối phải được tính đủ.
/// </summary>
public static class ReportPeriod
{
    // Thiếu periodStart / periodEnd thì model binding gán 01/01/0001; ngày quá xa làm phép lùi tháng / đổi múi giờ tràn DateTime.
    private static readonly DateTime MinDay = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MaxDay = new(2100, 12, 31, 0, 0, 0, DateTimeKind.Utc);

    public static (DateTime From, DateTime ToExclusive) Resolve(DateTime periodStart, DateTime periodEnd)
    {
        var from = DateTime.SpecifyKind(periodStart.Date, DateTimeKind.Utc);
        var lastDay = DateTime.SpecifyKind(periodEnd.Date, DateTimeKind.Utc);
        if (from < MinDay || lastDay < MinDay || from > MaxDay || lastDay > MaxDay)
        {
            throw new BadRequestException(
                "Vui lòng chọn ngày bắt đầu và ngày kết thúc hợp lệ cho kỳ báo cáo (từ năm 2000 đến năm 2100).");
        }

        if (lastDay < from)
        {
            throw new BadRequestException("PeriodEnd không được trước PeriodStart.");
        }

        return (from, lastDay.AddDays(1));
    }
}
