using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<CreditsStatsTabDto> GetCreditsAsync(
        CreditsStatsQuery query, CancellationToken cancellationToken = default)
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
        // List, không dùng mảng: C# 14 gắn mảng.Contains vào ReadOnlySpan và EF không dịch được.
        var sources = query.Sources.Distinct().ToList();

        var usages = await _unitOfWork.Repository<CreditUsage>().FindAsync(
            usage => usage.Reason != CreditUsageReason.PublicSubmission
                && ((usage.RefundedAt == null && usage.CreatedAt >= queryFrom && usage.CreatedAt < toExclusive)
                    || (usage.RefundedAt >= queryFrom && usage.RefundedAt < toExclusive)),
            cancellationToken: cancellationToken);
        var usageLotIds = usages.Select(usage => usage.LotId).Distinct().ToList();
        var lots = await _unitOfWork.Repository<CreditLot>().FindAsync(
            lot => lot.CreditType == CreditType.AI
                && (sources.Count == 0 || sources.Contains(lot.Source))
                && ((lot.CreatedAt >= queryFrom && lot.CreatedAt < toExclusive) || usageLotIds.Contains(lot.Id)),
            cancellationToken: cancellationToken);
        var lotSources = lots.ToDictionary(lot => lot.Id, lot => lot.Source);
        var eligibleUsages = usages.Where(usage => lotSources.ContainsKey(usage.LotId)).ToList();
        var used = eligibleUsages.Where(usage => usage.RefundedAt == null).ToList();
        var refunded = eligibleUsages.Where(usage => usage.RefundedAt != null).ToList();
        var currentLots = lots.Where(lot => window.Contains(lot.CreatedAt)).ToList();
        var currentUsed = used.Where(usage => window.Contains(usage.CreatedAt)).ToList();
        var granted = currentLots.Sum(lot => (decimal)lot.Total);
        var usedAmount = currentUsed.Sum(usage => (decimal)usage.Amount);
        var refundedAmount = refunded.Where(usage => window.Contains(usage.RefundedAt!.Value))
            .Sum(usage => (decimal)usage.Amount);

        decimal? previousGranted = null;
        decimal? previousUsed = null;
        decimal? previousRefunded = null;
        decimal? previousRate = null;
        if (previous is not null)
        {
            previousGranted = lots.Where(lot => previous.Contains(lot.CreatedAt)).Sum(lot => (decimal)lot.Total);
            previousUsed = used.Where(usage => previous.Contains(usage.CreatedAt)).Sum(usage => (decimal)usage.Amount);
            previousRefunded = refunded.Where(usage => previous.Contains(usage.RefundedAt!.Value))
                .Sum(usage => (decimal)usage.Amount);
            previousRate = CreditUsageRate(previousUsed.Value, previousGranted.Value);
        }

        var usageRate = StatBuckets.Metric(CreditUsageRate(usedAmount, granted), previousRate);
        if (granted == 0m)
        {
            usageRate.ChangePercent = null;
        }

        var grantedByDate = currentLots.GroupBy(lot => lot.CreatedAt.Date)
            .ToDictionary(group => group.Key, group => group.Sum(lot => (decimal)lot.Total));
        var usedByDate = currentUsed.GroupBy(usage => usage.CreatedAt.Date)
            .ToDictionary(group => group.Key, group => group.Sum(usage => (decimal)usage.Amount));

        return new CreditsStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = new()
            {
                ["granted"] = StatBuckets.Metric(granted, previousGranted),
                ["used"] = StatBuckets.Metric(usedAmount, previousUsed),
                ["refunded"] = StatBuckets.Metric(refundedAmount, previousRefunded),
                ["usageRate"] = usageRate
            },
            Series = buckets.Select(bucket =>
            {
                var days = Enumerable.Range(0, bucket.Days).Select(day => bucket.From.AddDays(day));
                return new StatSeriesPointDto
                {
                    BucketStart = bucket.From,
                    BucketEnd = bucket.LastDay,
                    Values = new()
                    {
                        ["granted"] = days.Sum(day => grantedByDate.GetValueOrDefault(day)),
                        ["used"] = days.Sum(day => usedByDate.GetValueOrDefault(day))
                    }
                };
            }).ToList(),
            GrantedBySource = currentLots.GroupBy(lot => lot.Source).OrderBy(group => group.Key)
                .Select(group => Breakdown(group.Key.ToString(), group.Key.ToString(),
                    group.Sum(lot => (decimal)lot.Total), granted)).ToList(),
            UsedBySource = currentUsed.GroupBy(usage => lotSources[usage.LotId]).OrderBy(group => group.Key)
                .Select(group => Breakdown(group.Key.ToString(), group.Key.ToString(),
                    group.Sum(usage => (decimal)usage.Amount), usedAmount)).ToList()
        };
    }

    private static decimal CreditUsageRate(decimal used, decimal granted) =>
        granted == 0m ? 0m : Math.Round(used / granted * 100m, 1, MidpointRounding.AwayFromZero);
}
