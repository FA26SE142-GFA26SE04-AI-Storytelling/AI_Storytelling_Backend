using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<OverviewStatsTabDto> GetOverviewAsync(
        AdminStatisticsQueryDto query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var span = new StatWindow(previous?.From ?? window.From, window.ToExclusive);

        // Validate the bucket limit before loading data.
        StatBuckets.Split(window, groupBy);

        var parents = await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => user.Role == UserRole.User && user.CreatedAt < span.ToExclusive,
            cancellationToken: cancellationToken);
        var cohortIds = parents.Where(user => window.Contains(user.CreatedAt)).Select(user => user.Id).ToList();
        var parentIds = parents.Select(user => user.Id).ToList();
        var profiles = await _unitOfWork.Repository<ChildProfile>().FindAsync(
            child => child.Status != ChildProfileStatus.Deleted
                && ((parentIds.Contains(child.OwnerUserId) && child.CreatedAt < span.ToExclusive)
                    || cohortIds.Contains(child.OwnerUserId)),
            cancellationToken: cancellationToken);
        var cohort = cohortIds.ToHashSet();
        var cohortChildren = profiles.Where(child => cohort.Contains(child.OwnerUserId))
            .ToDictionary(child => child.Id, child => child.OwnerUserId);
        var funnelChildIds = cohortChildren.Keys.ToList();

        var sessions = await LoadReadingSessionsAsync(span, cancellationToken, funnelChildIds);
        var activeParents = await CountActiveParentsAsync(
            span, window, previous, groupBy, parents, profiles, sessions, cancellationToken);
        var payments = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            payment => payment.Status == PaymentStatus.Paid
                && ((payment.PaidAt >= span.From && payment.PaidAt < span.ToExclusive)
                    || cohortIds.Contains(payment.PayerUserId)),
            cancellationToken: cancellationToken);

        Dictionary<string, decimal> ValuesFor(StatWindow period) => new()
        {
            ["activeParents"] = activeParents[period],
            ["activeChildren"] = StatSeries.CountActiveChildren(sessions, period),
            ["completedReadings"] = StatSeries.CountCompletedReadings(sessions, period),
            ["revenue"] = TotalAmount(PaidInWindow(payments, period)),
            ["newParents"] = StatSeries.CountNewParents(parents, period)
        };

        var current = ValuesFor(window);
        var prior = previous is null ? null : ValuesFor(previous);
        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, ValuesFor);
        var readers = sessions.Where(session => session.Status == SessionStatus.Completed
                && session.CompletedAt != null && cohortChildren.ContainsKey(session.ChildProfileId))
            .Select(session => cohortChildren[session.ChildProfileId]).Distinct().Count();
        var payers = payments.Where(payment => cohort.Contains(payment.PayerUserId))
            .Select(payment => payment.PayerUserId).Distinct().Count();

        return new OverviewStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = current.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, prior?[metric.Key])),
            Series = series,
            PreviousSeries = previousSeries,
            Funnel =
            [
                new() { Key = "registered", Label = "Đăng ký", Value = current["newParents"] },
                new() { Key = "childCreated", Label = "Tạo hồ sơ bé", Value = cohortChildren.Values.Distinct().Count() },
                new() { Key = "childRead", Label = "Bé đọc xong truyện", Value = readers },
                new() { Key = "paid", Label = "Trả phí", Value = payers }
            ]
        };
    }
}
