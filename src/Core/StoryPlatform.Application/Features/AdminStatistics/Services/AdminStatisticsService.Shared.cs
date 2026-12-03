using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    private readonly TimeProvider _clock = TimeProvider.System;

    public AdminStatisticsService(
        IUnitOfWork unitOfWork, ICreatorStatisticsService creatorStatistics,
        TimeProvider clock, IPlanSettingsProvider? planSettings = null)
        : this(unitOfWork, creatorStatistics, planSettings)
    {
        _clock = clock;
    }

    public async Task<StatsMetaDto> GetMetaAsync(CancellationToken cancellationToken = default)
    {
        var today = _clock.GetUtcNow().UtcDateTime.Date;
        var (parents, _) = await _unitOfWork.Repository<UserAccount>().GetPagedAsync(
            1, 1, filter: user => user.Role == UserRole.User,
            orderBy: users => users.OrderBy(user => user.CreatedAt), cancellationToken: cancellationToken);

        return new StatsMetaDto { DataStartDate = parents.FirstOrDefault()?.CreatedAt.Date ?? today, Today = today };
    }

    private async Task<(IReadOnlyList<CreditLot> Lots, List<CreditUsage> Used, List<CreditUsage> Refunded,
        Dictionary<int, CreditSource> LotSources)> LoadAiCreditsAsync(
        DateTime queryFrom, DateTime toExclusive, List<CreditSource> sources, CancellationToken cancellationToken)
    {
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
        return (lots, used, refunded, lotSources);
    }

    private static Dictionary<DateTime, decimal> CreditTotalsByDay<T>(
        IEnumerable<T> rows, Func<T, DateTime> date, Func<T, int> amount) =>
        rows.GroupBy(row => date(row).Date)
            .ToDictionary(group => group.Key, group => group.Sum(row => (decimal)amount(row)));

    private static IEnumerable<DateTime> Days(StatWindow window) =>
        Enumerable.Range(0, window.Days).Select(day => window.From.AddDays(day));

    private static decimal SumCredits(StatWindow window, Dictionary<DateTime, decimal> totalsByDay) =>
        Days(window).Sum(day => totalsByDay.GetValueOrDefault(day));

    private static List<StatBreakdownRowDto> CreditsUsedBySource(
        IEnumerable<CreditUsage> used, IReadOnlyDictionary<int, CreditSource> lotSources, decimal usedAmount) =>
        used.GroupBy(usage => lotSources[usage.LotId]).OrderBy(group => group.Key)
            .Select(group => Breakdown(group.Key.ToString(), group.Key.ToString(),
                group.Sum(usage => (decimal)usage.Amount), usedAmount)).ToList();

    private static StoryStatusGroup? StatusGroup(StoryStatus status) => status switch
    {
        StoryStatus.Draft => StoryStatusGroup.Draft,
        StoryStatus.OutlineReview or StoryStatus.ContentReview or StoryStatus.MediaReview => StoryStatusGroup.InReview,
        StoryStatus.Approved or StoryStatus.MediaProcessing or StoryStatus.Ready => StoryStatusGroup.Approved,
        StoryStatus.Rejected => StoryStatusGroup.Rejected,
        _ => null
    };

    private Task<IReadOnlyList<ReadingSession>> LoadReadingSessionsAsync(
        StatWindow span, CancellationToken ct, List<int>? funnelChildIds = null)
    {
        var childIds = funnelChildIds ?? [];
        return _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => session.ChildProfile != null && !session.ChildProfile.IsDeleted
                && session.ChildProfile.Status != ChildProfileStatus.Deleted
                && ((session.StartedAt >= span.From && session.StartedAt < span.ToExclusive)
                    || (session.CompletedAt >= span.From && session.CompletedAt < span.ToExclusive)
                    || (childIds.Contains(session.ChildProfileId) && session.Status == SessionStatus.Completed
                        && session.CompletedAt != null)),
            includeProperties: nameof(ReadingSession.ChildProfile),
            cancellationToken: ct);
    }

    private async Task<Dictionary<StatWindow, int>> CountActiveParentsAsync(
        StatWindow span, StatWindow window, StatWindow? previous, StatGroupBy groupBy,
        IReadOnlyList<UserAccount> accounts, IReadOnlyList<ChildProfile> profiles,
        IReadOnlyList<ReadingSession> sessions, CancellationToken ct)
    {
        var accountIds = accounts.Select(user => user.Id).ToList();
        var tokens = await LoadParentTokensAsync(span, accountIds, ct);
        var counts = new Dictionary<StatWindow, int>();
        AddPeriod(window);
        if (previous is not null)
        {
            AddPeriod(previous);
        }

        return counts;

        void AddPeriod(StatWindow period)
        {
            var buckets = StatBuckets.Split(period, groupBy);
            var periodAccounts = accounts.Where(user => user.CreatedAt < period.ToExclusive).ToList();
            var periodProfiles = profiles.Where(child => child.CreatedAt < period.ToExclusive).ToList();
            var activity = CountActiveParents(period, buckets, periodAccounts, periodProfiles, tokens, sessions);
            counts[period] = activity.Total;
            for (var index = 0; index < buckets.Count; index++)
            {
                counts[buckets[index]] = activity.PerBucket[index];
            }
        }
    }

    private Task<IReadOnlyList<RefreshToken>> LoadParentTokensAsync(StatWindow span, List<int> accountIds, CancellationToken ct) =>
        _unitOfWork.Repository<RefreshToken>().FindAsync(
            token => accountIds.Contains(token.UserAccountId) && token.IssuedAt >= span.From
                && token.IssuedAt < span.ToExclusive,
            cancellationToken: ct);

    private async Task<(IReadOnlyList<RefreshToken> Tokens, IReadOnlyList<ReadingSession> Sessions)>
        LoadParentActivityAsync(StatWindow span, List<int> accountIds, IReadOnlyList<ChildProfile> profiles,
            CancellationToken ct)
    {
        var childIds = profiles.Select(child => child.Id).ToList();
        var tokens = await LoadParentTokensAsync(span, accountIds, ct);
        var sessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => childIds.Contains(session.ChildProfileId) && session.StartedAt >= span.From
                && session.StartedAt < span.ToExclusive,
            cancellationToken: ct);
        return (tokens, sessions);
    }

    private static ActiveParentsResult CountActiveParents(
        StatWindow window, IReadOnlyList<StatWindow> buckets, IReadOnlyList<UserAccount> accounts,
        IReadOnlyList<ChildProfile> profiles, IReadOnlyList<RefreshToken> tokens, IReadOnlyList<ReadingSession> sessions)
    {
        var accountIds = accounts.Select(user => user.Id).ToHashSet();
        var ownerByChild = profiles.ToDictionary(child => child.Id, child => child.OwnerUserId);
        var activity = tokens.Where(token => accountIds.Contains(token.UserAccountId) && window.Contains(token.IssuedAt))
            .Select(token => (Date: token.IssuedAt.Date, UserId: token.UserAccountId))
            .Concat(accounts.Where(user => user.LastLoginAt is DateTime at && window.Contains(at))
                .Select(user => (Date: user.LastLoginAt!.Value.Date, UserId: user.Id)))
            .Concat(sessions.Where(session => ownerByChild.TryGetValue(session.ChildProfileId, out var ownerId)
                    && accountIds.Contains(ownerId)
                    && window.Contains(session.StartedAt))
                .Select(session => (Date: session.StartedAt.Date, UserId: ownerByChild[session.ChildProfileId])))
            .Distinct()
            .ToLookup(entry => entry.Date, entry => entry.UserId);

        return new ActiveParentsResult(
            activity.SelectMany(day => day).Distinct().Count(),
            buckets.Select(bucket => Enumerable.Range(0, bucket.Days)
                .SelectMany(day => activity[bucket.From.AddDays(day)]).Distinct().Count()).ToList());
    }

    private sealed record ActiveParentsResult(int Total, IReadOnlyList<int> PerBucket);

    private static IEnumerable<PaymentTransaction> PaidInWindow(
        IEnumerable<PaymentTransaction> transactions, StatWindow window) =>
        transactions.Where(item => item.Status == PaymentStatus.Paid
            && item.PaidAt is DateTime paidAt && window.Contains(paidAt));

    private static long TotalAmount(IEnumerable<PaymentTransaction> transactions) =>
        transactions.Sum(item => (long)item.Amount);
}
