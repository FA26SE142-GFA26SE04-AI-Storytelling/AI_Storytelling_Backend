using System.Text.Json;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorStatistics.Services;

/// <summary>
/// Thống kê của Content Creator (F-20, F-21). Mọi số liệu là số tổng hợp theo truyện, không có dữ liệu của trẻ,
/// và chỉ tính trên truyện của chính Creator đang gọi (mã Creator lấy từ token ở controller).
/// </summary>
public class CreatorStatisticsService : ICreatorStatisticsService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRevenueStatisticsService _revenueStatisticsService;
    private readonly IPlanSettingsProvider? _planSettings;
    private readonly ITokenQuotaService? _tokenQuota;
    private readonly TimeProvider _clock;

    /// <param name="planSettings">Thời gian đọc tối thiểu do Admin cấu hình; null thì dùng mặc định 60 giây.</param>
    /// <param name="tokenQuota">Chỉ cần cho <see cref="GetContentAsync"/> (lượt AI / lượt gửi duyệt còn lại).</param>
    public CreatorStatisticsService(
        IUnitOfWork unitOfWork, IRevenueStatisticsService revenueStatisticsService, IPlanSettingsProvider? planSettings = null,
        ITokenQuotaService? tokenQuota = null, TimeProvider? clock = null)
    {
        _unitOfWork = unitOfWork;
        _revenueStatisticsService = revenueStatisticsService;
        _planSettings = planSettings;
        _tokenQuota = tokenQuota;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<CreatorContentStatisticsDto> GetContentAsync(
        int creatorUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(periodStart, periodEnd);
        var (fromUtc, toExclusiveUtc) = VietnamWindow(from, toExclusive);
        var creatorStories = await GetCreatorStoriesAsync(cancellationToken);
        var mine = creatorStories.Where(story => story.AuthorUserId == creatorUserId).ToList();

        var reviews = (await _unitOfWork.Repository<ModerationItem>().FindAsync(
                item => item.ItemType == ModerationItemType.PublicStoryReview && item.CreatedByUserId == creatorUserId,
                cancellationToken: cancellationToken))
            .ToList();
        var openReviewStoryIds = reviews
            .Where(item => item.StoryId != null && item.Status is ModerationItemStatus.Pending
                or ModerationItemStatus.Claimed or ModerationItemStatus.Escalated)
            .Select(item => item.StoryId!.Value)
            .ToHashSet();

        // Mỗi truyện chưa archive và chưa vào thùng rác chỉ vào một nhóm: Published > chờ duyệt > Ready > Nháp.
        var live = mine.Where(story => story.ArchivedAt == null && story.TrashedAt == null && story.WorkspaceRemovedAt == null).ToList();
        var published = live.Count(IsCurrentlyPublished);
        var unpublished = live.Where(story => !IsCurrentlyPublished(story)).ToList();
        var pending = unpublished.Count(story => openReviewStoryIds.Contains(story.Id));
        var ready = unpublished.Count(story => !openReviewStoryIds.Contains(story.Id) && story.Status == StoryStatus.Ready);

        bool DecidedInPeriod(ModerationItem item, ModerationItemStatus status) =>
            item.Status == status && item.DecidedAt >= fromUtc && item.DecidedAt < toExclusiveUtc;

        var quota = await RequireTokenQuota().GetCreatorQuotaAsync(creatorUserId, cancellationToken);
        var now = _clock.GetUtcNow().UtcDateTime;

        return new CreatorContentStatisticsDto
        {
            PeriodStart = from,
            PeriodEnd = toExclusive.AddDays(-1),
            Published = published,
            PendingReview = pending,
            Ready = ready,
            Draft = unpublished.Count - pending - ready,
            SubmissionsApproved = reviews.Count(item => DecidedInPeriod(item, ModerationItemStatus.Approved)),
            SubmissionsRejected = reviews.Count(item => DecidedInPeriod(item, ModerationItemStatus.Rejected)),
            SubmissionsChangesRequested = reviews.Count(item => DecidedInPeriod(item, ModerationItemStatus.ChangesRequested)),
            SubmissionsWithdrawn = reviews.Count(
                item => item.Status == ModerationItemStatus.Withdrawn && item.WithdrawnAt >= fromUtc && item.WithdrawnAt < toExclusiveUtc),
            RemainingAiCredits = quota.AiCredits.TotalRemaining,
            RemainingSubmitCredits = quota.SubmitCredits.TotalRemaining,
            Tier = (await _unitOfWork.Repository<UserAccount>().GetByIdAsync(creatorUserId, cancellationToken))?.CreatorTier
                   == CreatorTier.Partner
                ? PlanBenefitsDto.PartnerCreatorTier
                : PlanBenefitsDto.CreatorTier,
            PartnerProgress = (await GetPartnerProgressAsync(creatorStories, [creatorUserId], now, cancellationToken))[creatorUserId]
        };
    }

    public async Task<IReadOnlyDictionary<int, PartnerProgressDto>> GetPartnerProgressAsync(
        IReadOnlyCollection<int> creatorUserIds, DateTime now, CancellationToken cancellationToken = default) =>
        await GetPartnerProgressAsync(await GetCreatorStoriesAsync(cancellationToken), creatorUserIds, now, cancellationToken);

    private ITokenQuotaService RequireTokenQuota() =>
        _tokenQuota ?? throw new InvalidOperationException("ITokenQuotaService chưa được cấu hình cho thống kê nội dung.");

    /// <summary>
    /// Tiến độ Creator đối tác trên cửa sổ trượt theo số ngày cấu hình trong <see cref="PlanSettings.PartnerWindowDays"/> (mặc định 90),
    /// từ [hôm nay − số ngày cấu hình, hôm nay] theo ngày Việt Nam: số truyện Published,
    /// tỷ lệ đọc hoàn thành, lượt đọc hợp lệ và số truyện bị gỡ vì vi phạm. Chỉ tính, không nâng hạng (CreatorTierService
    /// dùng kết quả này để xét cấp). Phiên đọc và lượt đọc hợp lệ được đọc một lần cho mọi Creator cần tính.
    /// </summary>
    private async Task<Dictionary<int, PartnerProgressDto>> GetPartnerProgressAsync(
        IReadOnlyList<Story> creatorStories, IReadOnlyCollection<int> creatorUserIds, DateTime now,
        CancellationToken cancellationToken)
    {
        var settings = await GetPlanSettingsAsync(cancellationToken);
        var today = DateTime.SpecifyKind(VietnamTime.LocalDate(now), DateTimeKind.Utc);
        var windowStart = today.AddDays(-settings.PartnerWindowDays);
        var (windowStartUtc, windowEndUtc) = VietnamWindow(windowStart, today.AddDays(1));

        var opened = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => session.StartedAt >= windowStartUtc && session.StartedAt < windowEndUtc,
            cancellationToken: cancellationToken);
        var validReads = await GetValidReadsAsync(creatorStories, windowStart, today, cancellationToken, settings);
        var minCompletionRate = settings.PartnerMinCompletionPercent / 100m;

        var result = new Dictionary<int, PartnerProgressDto>();
        foreach (var creatorUserId in creatorUserIds.Distinct())
        {
            var mine = creatorStories.Where(story => story.AuthorUserId == creatorUserId).ToList();
            var ownIds = mine.Select(story => story.Id).ToHashSet();
            var publishedIds = mine.Where(story => story.ArchivedAt == null && IsCurrentlyPublished(story))
                .Select(story => story.Id).ToHashSet();
            var myOpened = opened.Where(session => publishedIds.Contains(session.StoryId)).ToList();
            var completionRate = Rate(myOpened.Count(session => session.Status == SessionStatus.Completed), myOpened.Count);
            var myValidReads = validReads.Count(read => ownIds.Contains(read.StoryId));
            var violationRemovals = mine.Count(
                story => story.ArchivedAt >= windowStartUtc && story.ArchivedAt < windowEndUtc
                         && story.ArchivedReason is not null and not ArchivedReason.SupervisorPreference);

            var criteria = new List<PartnerCriterionDto>
            {
                new() { Key = "published_stories", Current = publishedIds.Count, Target = settings.PartnerMinPublishedStories, Met = publishedIds.Count >= settings.PartnerMinPublishedStories },
                new() { Key = "completion_rate", Current = completionRate, Target = minCompletionRate, Met = completionRate >= minCompletionRate },
                new() { Key = "valid_reads", Current = myValidReads, Target = settings.PartnerMinValidReads, Met = myValidReads >= settings.PartnerMinValidReads },
                new() { Key = "no_violation_removals", Current = violationRemovals, Target = settings.PartnerMaxViolationRemovals, Met = violationRemovals <= settings.PartnerMaxViolationRemovals }
            };
            result[creatorUserId] = new PartnerProgressDto
            {
                WindowStart = windowStart,
                WindowEnd = today,
                WindowDays = settings.PartnerWindowDays,
                IsEligible = criteria.All(criterion => criterion.Met),
                Criteria = criteria
            };
        }

        return result;
    }

    public async Task<CreatorReadingStatisticsDto> GetReadingAsync(
        int creatorUserId, DateTime periodStart, DateTime periodEnd, int? storyId,
        CancellationToken cancellationToken = default)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(periodStart, periodEnd);
        var (fromUtc, toExclusiveUtc) = VietnamWindow(from, toExclusive);
        var creatorStories = await GetCreatorStoriesAsync(cancellationToken);
        var stories = storyId.HasValue
            ? SelectOwnStories(creatorStories, creatorUserId, storyId)
            : creatorStories.Where(story => story.AuthorUserId == creatorUserId).OrderBy(story => story.Id).ToList();
        var storyIds = stories.Select(story => story.Id).ToHashSet();

        // Lượt xem = phiên đọc được mở trong kỳ; lượt đọc hoàn thành = trong số đó, phiên đã Completed.
        var openedByStory = (await _unitOfWork.Repository<ReadingSession>().FindAsync(
                session => session.StartedAt >= fromUtc && session.StartedAt < toExclusiveUtc,
                cancellationToken: cancellationToken))
            .Where(session => storyIds.Contains(session.StoryId))
            .ToLookup(session => session.StoryId);
        var favorites = (await _unitOfWork.Repository<ReadingProgress>().FindAsync(
                progress => progress.IsFavorited, cancellationToken: cancellationToken))
            .Where(progress => storyIds.Contains(progress.StoryId))
            .ToList();
        var validReads = await GetValidReadsAsync(creatorStories, from, toExclusive.AddDays(-1), cancellationToken);
        var validReadsByStory = validReads.ToLookup(read => read.StoryId);

        var rows = stories
            .Where(story => storyId.HasValue || IsCurrentlyPublished(story)
                || openedByStory.Contains(story.Id) || validReadsByStory.Contains(story.Id))
            .Select(story =>
            {
                var opened = openedByStory[story.Id];
                var views = opened.Count();
                var completed = opened.Count(session => session.Status == SessionStatus.Completed);
                return new CreatorStoryReadingDto
                {
                    StoryId = story.Id,
                    Title = story.Title ?? string.Empty,
                    AgeBand = story.AgeBand,
                    TargetAge = story.TargetAge,
                    Genre = story.Genre,
                    IsPublished = IsCurrentlyPublished(story),
                    Views = views,
                    Favorites = favorites.Count(progress => progress.StoryId == story.Id),
                    CompletedReadings = completed,
                    ValidReads = validReadsByStory[story.Id].Count(),
                    CompletionRate = Rate(completed, views)
                };
            })
            .ToList();

        return new CreatorReadingStatisticsDto
        {
            PeriodStart = from,
            PeriodEnd = toExclusive.AddDays(-1),
            Views = rows.Sum(row => row.Views),
            Favorites = rows.Sum(row => row.Favorites),
            CompletedReadings = rows.Sum(row => row.CompletedReadings),
            ValidReads = rows.Sum(row => row.ValidReads),
            CompletionRate = Rate(rows.Sum(row => row.CompletedReadings), rows.Sum(row => row.Views)),
            Stories = rows
        };
    }

    public async Task<CreatorRevenueStatisticsDto> GetRevenueAsync(
        int creatorUserId, DateTime periodStart, DateTime periodEnd, int? storyId,
        CancellationToken cancellationToken = default)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(periodStart, periodEnd);
        var lastDay = toExclusive.AddDays(-1);
        var creatorStories = await GetCreatorStoriesAsync(cancellationToken);
        var ownStories = SelectOwnStories(creatorStories, creatorUserId, storyId);
        var earnings = await CalculateCreatorEarningsAsync([creatorUserId], creatorStories, from, lastDay, cancellationToken);
        var creatorEarning = earnings.Creators[creatorUserId];
        var ownStoryIds = creatorEarning.OwnStoryIds;
        var settings = earnings.Settings;
        var cappedEnd = earnings.CappedEnd;
        var validReads = earnings.ValidReads;
        var closedShares = creatorEarning.ClosedShares;
        var closedEarnings = creatorEarning.ClosedEarningsVnd;
        var closedThrough = earnings.ClosedThrough;
        var hasUnclosed = earnings.HasUnclosed;
        var unclosedReads = earnings.UnclosedReads;
        var fund = earnings.UnclosedFundVnd;
        var unclosedEstimated = creatorEarning.UnclosedEstimatedEarningsVnd;
        var visibleReads = validReads.Where(read => read.Day >= from && read.Day <= cappedEnd).ToList();
        var cappedEndExclusive = cappedEnd.AddDays(1);
        var myVisibleReads = visibleReads.Count(read => ownStoryIds.Contains(read.StoryId));

        // Liệt kê truyện đang xuất bản và cả truyện đã gỡ sau kỳ nhưng vẫn có lượt đọc hợp lệ trong kỳ.
        var ownById = creatorStories.Where(story => story.AuthorUserId == creatorUserId).ToDictionary(story => story.Id);
        var listedIds = ownStories.Select(story => story.Id)
            .Union(visibleReads
                .Where(read => ownById.ContainsKey(read.StoryId) && (storyId == null || read.StoryId == storyId))
                .Select(read => read.StoryId))
            .Union(creatorEarning.ForfeitedReadsByStory.Keys
                .Where(id => storyId == null || id == storyId))
            .OrderBy(id => id);

        var rows = listedIds
            .Select(id =>
            {
                var reads = visibleReads.Count(read => ownStoryIds.Contains(read.StoryId) && read.StoryId == id);
                var closedByStory = closedShares.Sum(share =>
                {
                    var ownPeriodReads = share.Reads.Count;
                    var storyPeriodReads = share.Reads.Count(read => read.StoryId == id);
                    return Proportion(share.Amount, storyPeriodReads, ownPeriodReads);
                });
                var unclosedByStory = hasUnclosed
                    ? Share(unclosedReads.Count(read => ownStoryIds.Contains(read.StoryId) && read.StoryId == id), fund, unclosedReads.Count)
                    : 0L;
                return new CreatorStoryRevenueDto
                {
                    StoryId = id,
                    Title = ownById[id].Title ?? string.Empty,
                    ValidReads = reads,
                    EstimatedEarningsVnd = closedByStory + unclosedByStory,
                    ForfeitedValidReads = creatorEarning.ForfeitedReadsByStory.GetValueOrDefault(id),
                    ForfeitedEarningsVnd = creatorEarning.ForfeitedEarningsByStory.GetValueOrDefault(id),
                    RemovedForViolationAt = ownById[id].ArchivedReason != ArchivedReason.SupervisorPreference
                        ? ownById[id].ArchivedAt : null,
                    ArchivedReason = ownById[id].ArchivedReason != ArchivedReason.SupervisorPreference
                        ? ownById[id].ArchivedReason : null
                };
            })
            .ToList();
        var myValidReads = storyId.HasValue
            ? visibleReads.Count(read => ownStoryIds.Contains(read.StoryId) && read.StoryId == storyId.Value)
            : myVisibleReads;

        return new CreatorRevenueStatisticsDto
        {
            PeriodStart = from,
            PeriodEnd = lastDay,
            ReadingFundRate = settings.ReadingFundPercent / 100m,
            CreativeFundRate = settings.CreativeFundPercent / 100m,
            MinimumReadSeconds = settings.MinimumReadSeconds,
            ValidReadsPerStoryPerChildPerDay = settings.ValidReadsPerStoryPerChildPerDay,
            ValidReadsPerChildPerDay = settings.ValidReadsPerChildPerDay,
            ValidReadsPerFamilyPerMonth = settings.ValidReadsPerFamilyPerMonth,
            MyValidReads = myValidReads,
            ClosedEarningsVnd = storyId.HasValue
                ? rows.Sum(row => closedShares.Sum(share => Proportion(share.Amount,
                    share.Reads.Count(read => read.StoryId == storyId.Value), share.Reads.Count)))
                : closedEarnings,
            UnclosedEstimatedEarningsVnd = storyId.HasValue
                ? (hasUnclosed ? Share(unclosedReads.Count(read => ownStoryIds.Contains(read.StoryId) && read.StoryId == storyId.Value), fund, unclosedReads.Count) : 0L)
                : unclosedEstimated,
            ClosedThrough = closedThrough,
            EstimatedEarningsVnd = (storyId.HasValue
                ? rows.Sum(row => closedShares.Sum(share => Proportion(share.Amount,
                    share.Reads.Count(read => read.StoryId == storyId.Value), share.Reads.Count)))
                  + (hasUnclosed
                      ? Share(unclosedReads.Count(read => ownStoryIds.Contains(read.StoryId) && read.StoryId == storyId.Value), fund, unclosedReads.Count)
                      : 0L)
                : closedEarnings + unclosedEstimated),
            ForfeitedValidReads = storyId.HasValue
                ? creatorEarning.ForfeitedReadsByStory.GetValueOrDefault(storyId.Value)
                : creatorEarning.ForfeitedReadsByStory.Values.Sum(),
            ForfeitedEarningsVnd = storyId.HasValue
                ? creatorEarning.ForfeitedEarningsByStory.GetValueOrDefault(storyId.Value)
                : creatorEarning.ForfeitedEarningsByStory.Values.Sum(),
            Stories = rows
        };
    }

    private async Task<CreatorEarningsCalculation> CalculateCreatorEarningsAsync(
        IReadOnlyCollection<int> creatorIds, IReadOnlyList<Story> creatorStories, DateTime from, DateTime lastDay,
        CancellationToken cancellationToken)
    {
        var settings = await GetPlanSettingsAsync(cancellationToken);
        var today = VietnamTime.LocalDate(_clock.GetUtcNow().UtcDateTime);
        var cappedEnd = Min(lastDay, today);
        var cappedEndExclusive = cappedEnd.AddDays(1);
        var periods = (await _unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
                period => period.PeriodStart <= lastDay && period.PeriodEnd >= from,
                cancellationToken: cancellationToken))
            .OrderBy(period => period.PeriodStart).ToList();
        var periodIds = periods.Select(period => period.Id).ToList();
        var entries = periodIds.Count == 0 || creatorIds.Count == 0
            ? []
            : (await _unitOfWork.Repository<CreatorBalanceEntry>().FindAsync(
                entry => creatorIds.Contains(entry.CreatorUserId)
                         && entry.Type == CreatorBalanceEntryType.PeriodEarning
                         && entry.EarningPeriodId != null && periodIds.Contains(entry.EarningPeriodId.Value),
                cancellationToken: cancellationToken)).ToList();

        var readStart = periods.Count == 0 ? from : Min(from, periods.Min(period => period.PeriodStart));
        var readEnd = periods.Count == 0 ? lastDay : Max(lastDay, periods.Max(period => period.PeriodEnd));
        var validReads = readStart <= readEnd
            ? await GetValidReadsAsync(creatorStories, readStart, readEnd, cancellationToken, settings)
            : [];
        var violationStories = creatorStories.Where(story => creatorIds.Contains(story.AuthorUserId)
                && story.ArchivedAt != null && story.ArchivedReason != ArchivedReason.SupervisorPreference)
            .ToList();
        var hypotheticalReads = violationStories.Count == 0 || readStart > readEnd
            ? validReads
            : await GetValidReadsAsync(creatorStories, readStart, readEnd, cancellationToken, settings,
                ignoreViolationRemoval: true);
        var unclosedStart = periods.Count == 0 ? from : Max(from, periods.Max(period => period.PeriodEnd).AddDays(1));
        var hasUnclosed = unclosedStart <= cappedEnd;
        // Cùng điểm nối với chốt kỳ: bỏ lượt kỳ liền trước đã trả, kể cả khi kỳ đó nằm ngoài khoảng xem.
        var countedUntil = hasUnclosed ? await GetReadsCountedUntilAsync(unclosedStart, cancellationToken) : default;
        bool IsUnclosed(ValidRead read) =>
            hasUnclosed && read.Day >= unclosedStart && read.Day <= cappedEnd && read.CompletedAt >= countedUntil;
        var unclosedReads = validReads.Where(IsUnclosed).ToList();
        var unclosedFund = hasUnclosed
            ? (await _revenueStatisticsService.GetAsync(unclosedStart, cappedEnd, cancellationToken)).CreatorFundVnd
            : 0L;
        var result = new Dictionary<int, CreatorEarningBreakdown>();

        foreach (var creatorId in creatorIds)
        {
            var ownStoryIds = creatorStories.Where(story => story.AuthorUserId == creatorId)
                .Select(story => story.Id).ToHashSet();
            var closedShares = new List<(CreatorEarningPeriod Period, long Amount, List<ValidRead> Reads)>();
            foreach (var period in periods)
            {
                var periodReads = validReads.Where(read => read.Day >= period.PeriodStart && read.Day <= period.PeriodEnd).ToList();
                var overlapStart = Max(from, period.PeriodStart);
                var overlapEnd = Min(lastDay, period.PeriodEnd);
                var overlapReads = periodReads.Where(read => read.Day >= overlapStart && read.Day <= overlapEnd).ToList();
                var credited = entries.Where(entry => entry.CreatorUserId == creatorId && entry.EarningPeriodId == period.Id)
                    .Sum(entry => entry.AmountVnd);
                var ownPeriodReads = periodReads.Count(read => ownStoryIds.Contains(read.StoryId));
                var amount = period.PeriodStart >= from && period.PeriodEnd <= lastDay
                    ? credited
                    : ownPeriodReads > 0
                        ? Proportion(credited, overlapReads.Count(read => ownStoryIds.Contains(read.StoryId)), ownPeriodReads)
                        : Proportion(credited, (overlapEnd - overlapStart).Days + 1, (period.PeriodEnd - period.PeriodStart).Days + 1);
                closedShares.Add((period, amount, overlapReads.Where(read => ownStoryIds.Contains(read.StoryId)).ToList()));
            }

            var creatorUnclosedReads = unclosedReads.Where(read => ownStoryIds.Contains(read.StoryId)).ToList();
            var forfeitedReadsByStory = new Dictionary<int, int>();
            var forfeitedEarningsByStory = new Dictionary<int, long>();
            foreach (var story in violationStories.Where(story => story.AuthorUserId == creatorId))
            {
                var forfeitedReads = 0;
                long forfeitedEarnings = 0;
                foreach (var period in periods)
                {
                    var overlapStart = Max(from, period.PeriodStart);
                    var overlapEnd = Min(lastDay, period.PeriodEnd);
                    if (overlapStart > overlapEnd) continue;
                    var hypotheticalCount = hypotheticalReads.Count(read => read.StoryId == story.Id
                        && read.Day >= overlapStart && read.Day <= overlapEnd);
                    var actualCount = validReads.Count(read => read.StoryId == story.Id
                        && read.Day >= overlapStart && read.Day <= overlapEnd);
                    var periodForfeited = Math.Max(0, hypotheticalCount - actualCount);
                    forfeitedReads += periodForfeited;
                    forfeitedEarnings += Share(periodForfeited, period.CreatorFundVnd, period.TotalValidReads);
                }

                if (hasUnclosed)
                {
                    var hypotheticalUnclosed = hypotheticalReads.Count(read => read.StoryId == story.Id && IsUnclosed(read));
                    var actualUnclosed = unclosedReads.Count(read => read.StoryId == story.Id);
                    var unclosedForfeited = Math.Max(0, hypotheticalUnclosed - actualUnclosed);
                    forfeitedReads += unclosedForfeited;
                    forfeitedEarnings += Share(unclosedForfeited, unclosedFund, unclosedReads.Count);
                }

                if (forfeitedReads > 0)
                {
                    forfeitedReadsByStory[story.Id] = forfeitedReads;
                    forfeitedEarningsByStory[story.Id] = forfeitedEarnings;
                }
            }
            result[creatorId] = new CreatorEarningBreakdown(
                ownStoryIds, closedShares, forfeitedReadsByStory, forfeitedEarningsByStory,
                closedShares.Sum(share => share.Amount),
                Share(creatorUnclosedReads.Count, unclosedFund, unclosedReads.Count));
        }

        return new CreatorEarningsCalculation(
            settings, validReads, result,
            periods.Count == 0 ? null : periods.Max(period => (DateTime?)period.PeriodEnd),
            unclosedReads, hasUnclosed, unclosedFund, cappedEnd);
    }

    /// <summary>Cửa sổ UTC của các ngày Việt Nam từ <paramref name="from"/> đến trước <paramref name="toExclusive"/> (nhãn ngày).</summary>
    private static (DateTime FromUtc, DateTime ToExclusiveUtc) VietnamWindow(DateTime from, DateTime toExclusive) =>
        (VietnamTime.DayStartUtc(from), VietnamTime.DayStartUtc(toExclusive));

    /// <summary>
    /// Mốc mà kỳ đã chốt liền trước <paramref name="firstDay"/> đã đếm lượt đọc tới; lượt trước mốc này đã được xét trả tiền.
    /// Kỳ chốt theo ngày UTC không lưu mốc: khi đó nó đếm tới 00:00 UTC của ngày sau kỳ, hoặc tới lúc bấm chốt nếu sớm hơn.
    /// </summary>
    private async Task<DateTime> GetReadsCountedUntilAsync(DateTime firstDay, CancellationToken cancellationToken)
    {
        var dayBefore = firstDay.AddDays(-1);
        var previous = (await _unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
            period => period.PeriodEnd == dayBefore, cancellationToken: cancellationToken)).FirstOrDefault();
        return previous == null
            ? default
            : previous.ReadsCountedUntil ?? Min(previous.ClosedAt, previous.PeriodEnd.AddDays(1));
    }

    private static DateTime Min(DateTime first, DateTime second) => first <= second ? first : second;

    private static DateTime Max(DateTime first, DateTime second) => first >= second ? first : second;

    private static long Proportion(long amount, int numerator, int denominator) =>
        denominator <= 0 ? 0L : (long)((decimal)amount * numerator / denominator);

    public async Task<CreatorPeriodEarningsDto> GetPeriodEarningsAsync(
        DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(periodStart, periodEnd);
        var creatorStories = await GetCreatorStoriesAsync(cancellationToken);
        var authorByStory = creatorStories.ToDictionary(story => story.Id, story => story.AuthorUserId);
        var countedUntil = await GetReadsCountedUntilAsync(from, cancellationToken);
        var validReads = (await GetValidReadsAsync(creatorStories, from, toExclusive.AddDays(-1), cancellationToken))
            .Where(read => read.CompletedAt >= countedUntil)
            .ToList();
        var revenue = await _revenueStatisticsService.GetAsync(from, toExclusive.AddDays(-1), cancellationToken);
        var fund = revenue.CreatorFundVnd;

        return new CreatorPeriodEarningsDto
        {
            PeriodStart = from,
            PeriodEnd = toExclusive.AddDays(-1),
            CreatorFundVnd = fund,
            TotalValidReads = validReads.Count,
            Creators = validReads
                .GroupBy(read => authorByStory[read.StoryId])
                .OrderBy(group => group.Key)
                .Select(group => new CreatorPeriodEarningDto
                {
                    CreatorUserId = group.Key,
                    ValidReads = group.Count(),
                    EarningsVnd = Share(group.Count(), fund, validReads.Count)
                })
                .ToList()
        };
    }

    public async Task<AdminCreatorStatisticsDto> GetAdminOverviewAsync(
        DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default) =>
        (await GetAdminActivityAsync(periodStart, periodEnd, cancellationToken)).Overview;

    public async Task<AdminCreatorActivity> GetAdminActivityAsync(
        DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(periodStart, periodEnd);
        var lastDay = toExclusive.AddDays(-1);
        var creatorStories = await GetCreatorStoriesAsync(cancellationToken);
        var authorIds = creatorStories.Select(story => story.AuthorUserId).Distinct().ToList();
        // Phụ huynh chỉ có mặt khi đã có bản chia sẻ, để tổng tiền của các dòng khớp số đã chia.
        var creators = await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => (user.Role == UserRole.ContentCreator || (user.Role == UserRole.User && authorIds.Contains(user.Id)))
                    && !user.IsDeleted, cancellationToken: cancellationToken);
        var contentCreators = creators.Where(user => user.Role == UserRole.ContentCreator).ToList();
        var authorByStory = creatorStories.ToDictionary(story => story.Id, story => story.AuthorUserId);

        // Cùng định nghĩa với GetReadingAsync: lượt xem = phiên mở trong kỳ, yêu thích = đang yêu thích.
        var opened = (await _unitOfWork.Repository<ReadingSession>().FindAsync(
                session => session.StartedAt >= from && session.StartedAt < toExclusive,
                cancellationToken: cancellationToken))
            .Where(session => authorByStory.ContainsKey(session.StoryId))
            .ToList();
        var favorites = (await _unitOfWork.Repository<ReadingProgress>().FindAsync(
                progress => progress.IsFavorited, cancellationToken: cancellationToken))
            .Where(progress => authorByStory.ContainsKey(progress.StoryId))
            .ToList();
        var fund = (await _revenueStatisticsService.GetAsync(from, lastDay, cancellationToken)).CreatorFundVnd;
        var earnings = await CalculateCreatorEarningsAsync(
            creators.Select(creator => creator.Id).ToArray(), creatorStories, from, lastDay, cancellationToken);
        var validReads = earnings.ValidReads.Where(read => read.Day >= from && read.Day <= lastDay).ToList();

        var viewsBy = opened.ToLookup(session => authorByStory[session.StoryId]);
        var favoritesBy = favorites.ToLookup(progress => authorByStory[progress.StoryId]);
        var readsBy = validReads.ToLookup(read => authorByStory[read.StoryId]);
        var storiesBy = creatorStories.ToLookup(story => story.AuthorUserId);

        var rows = creators
            .Select(creator =>
            {
                var stories = storiesBy[creator.Id].ToList();
                var views = viewsBy[creator.Id].ToList();
                var reads = readsBy[creator.Id].Count();
                var earning = earnings.Creators[creator.Id];
                return new AdminCreatorStatisticsRowDto
                {
                    CreatorUserId = creator.Id,
                    Username = creator.Username,
                    FullName = creator.FullName,
                    Status = creator.Status.ToString(),
                    AccountRole = creator.Role.ToString(),
                    Tier = creator.CreatorTier.ToString(),
                    StoriesCreated = stories.Count(story => story.CreatedAt >= from && story.CreatedAt < toExclusive),
                    PublishedStories = stories.Count(IsCurrentlyPublished),
                    Views = views.Count,
                    Favorites = favoritesBy[creator.Id].Count(),
                    CompletedReadings = views.Count(session => session.Status == SessionStatus.Completed),
                    ValidReads = reads,
                    EstimatedEarningsVnd = earning.ClosedEarningsVnd + earning.UnclosedEstimatedEarningsVnd,
                    ClosedEarningsVnd = earning.ClosedEarningsVnd,
                    UnclosedEstimatedEarningsVnd = earning.UnclosedEstimatedEarningsVnd
                };
            })
            .OrderByDescending(row => row.EstimatedEarningsVnd)
            .ThenByDescending(row => row.Views)
            .ThenBy(row => row.CreatorUserId)
            .ToList();

        var overview = new AdminCreatorStatisticsDto
        {
            PeriodStart = from,
            PeriodEnd = lastDay,
            TotalCreators = contentCreators.Count,
            ActiveCreators = contentCreators.Count(creator => creator.Status == AccountStatus.Active),
            PartnerCreators = contentCreators.Count(creator => creator.CreatorTier == CreatorTier.Partner),
            ParentAuthors = creators.Count - contentCreators.Count,
            CreatorsWithActivity = rows.Count(row => row.AccountRole == nameof(UserRole.ContentCreator)
                                                     && (row.StoriesCreated > 0 || row.Views > 0)),
            StoriesCreated = rows.Sum(row => row.StoriesCreated),
            PublishedStories = rows.Sum(row => row.PublishedStories),
            Views = rows.Sum(row => row.Views),
            Favorites = rows.Sum(row => row.Favorites),
            CompletedReadings = rows.Sum(row => row.CompletedReadings),
            ValidReads = rows.Sum(row => row.ValidReads),
            CreatorFundVnd = fund,
            ClosedEarningsVnd = rows.Sum(row => row.ClosedEarningsVnd),
            UnclosedEstimatedEarningsVnd = rows.Sum(row => row.UnclosedEstimatedEarningsVnd),
            ClosedThrough = earnings.ClosedThrough,
            EstimatedEarningsVnd = rows.Sum(row => row.EstimatedEarningsVnd),
            Creators = rows
        };

        var events = new List<CreatorActivityEvent>();
        foreach (var row in rows)
        {
            var creatorId = row.CreatorUserId;
            events.AddRange(storiesBy[creatorId]
                .Where(story => story.CreatedAt >= from && story.CreatedAt < toExclusive)
                .Select(story => new CreatorActivityEvent(creatorId, CreatorActivityKind.StoryCreated, story.CreatedAt)));
            events.AddRange(viewsBy[creatorId]
                .Select(session => new CreatorActivityEvent(creatorId, CreatorActivityKind.View, session.StartedAt)));
            events.AddRange(readsBy[creatorId]
                .Select(read => new CreatorActivityEvent(creatorId, CreatorActivityKind.ValidRead, read.Day)));
        }

        return new AdminCreatorActivity(overview, events);
    }

    private Task<PlanSettings> GetPlanSettingsAsync(CancellationToken cancellationToken) =>
        _planSettings?.GetAsync(cancellationToken) ?? Task.FromResult(new PlanSettings());

    private async Task<IReadOnlyList<Story>> GetCreatorStoriesAsync(CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<Story>().FindAsync(
            story => story.Scope == StoryScope.Creator, cancellationToken: cancellationToken);

    /// <summary>
    /// Truyện của chính Creator: mặc định là các truyện đang Published; nếu chỉ định một truyện thì phải là truyện
    /// của mình (truyện của Creator khác → 403).
    /// </summary>
    private static List<Story> SelectOwnStories(IReadOnlyList<Story> creatorStories, int creatorUserId, int? storyId)
    {
        if (storyId == null)
        {
            return creatorStories
                .Where(story => story.AuthorUserId == creatorUserId && IsCurrentlyPublished(story))
                .OrderBy(story => story.Id)
                .ToList();
        }

        var requested = creatorStories.FirstOrDefault(story => story.Id == storyId)
                        ?? throw new NotFoundException("Truyện", storyId.Value);
        if (requested.AuthorUserId != creatorUserId)
        {
            throw new ForbiddenException("Bạn chỉ xem được thống kê truyện của chính mình.");
        }

        return [requested];
    }

    /// <summary>
    /// Lượt đọc hợp lệ của mọi Creator trong kỳ: phiên Completed của truyện Creator đang Published tại lúc đọc, trẻ
    /// thuộc tài khoản đang có gói trả phí và không phải con của chính Creator. Thời gian đọc tính theo số giây nhỏ
    /// hơn giữa thời gian ứng dụng gửi và thời gian từ lúc bắt đầu đến lúc hoàn thành, làm tròn xuống và tối thiểu 0.
    /// Phiên phải đạt thời gian đọc tối thiểu và có PageViewed cho mọi trang của phiên bản truyện trừ trang đầu.
    /// Truyện của phụ huynh chỉ có lượt hợp lệ trong <see cref="ParentIncomeWindow"/> của họ; kiểm trước các giới hạn để lượt
    /// không được trả tiền không chiếm chỗ của lượt được trả.
    /// Truyện bị gỡ vì vi phạm trong kỳ mất hết lượt của kỳ. Giữ lượt sớm nhất theo thứ tự áp giới hạn cấu hình:
    /// mỗi truyện của mỗi trẻ mỗi ngày, mỗi trẻ mỗi ngày, rồi mỗi gia đình mỗi tháng. Ngày và tháng tính theo giờ
    /// Việt Nam, kể cả khi chốt giữa tháng.
    /// Truyện tạm ẩn chờ chỉnh sửa giữ lượt có CompletedAt trước UnpublishedAt; ignoreViolationRemoval chỉ bỏ luật
    /// loại do gỡ vi phạm để ước tính lượt bị loại. <paramref name="firstDay"/> và <paramref name="lastDay"/> là nhãn ngày
    /// Việt Nam, gồm cả ngày cuối.
    /// </summary>
    private async Task<List<ValidRead>> GetValidReadsAsync(
        IReadOnlyList<Story> creatorStories, DateTime firstDay, DateTime lastDay, CancellationToken cancellationToken,
        PlanSettings? settings = null, bool ignoreViolationRemoval = false)
    {
        var (from, toExclusive) = VietnamWindow(firstDay, lastDay.AddDays(1));
        var budgetStart = VietnamTime.StartOfMonthUtc(from);
        var storyById = creatorStories.ToDictionary(story => story.Id);
        var completed = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => session.Status == SessionStatus.Completed
                       && session.CompletedAt >= budgetStart && session.CompletedAt < toExclusive,
            cancellationToken: cancellationToken);
        var ownerByChild = (await _unitOfWork.Repository<ChildProfile>().GetAllAsync(cancellationToken))
            .ToDictionary(child => child.Id, child => child.OwnerUserId);
        // Gói của Creator không có quyền lợi đọc: không tính, để Creator không tự mua gói rồi đọc trong nhà lấy thu nhập.
        var creatorPlanIds = (await _unitOfWork.Repository<SubscriptionPlan>().FindAsync(
                plan => plan.Audience == PlanAudience.Creator, cancellationToken: cancellationToken))
            .Select(plan => plan.Id).ToHashSet();
        var plansByUser = (await _unitOfWork.Repository<UserSubscription>().GetAllAsync(cancellationToken))
            .Where(subscription => !creatorPlanIds.Contains(subscription.PlanId))
            .ToLookup(subscription => subscription.UserId);

        settings ??= await GetPlanSettingsAsync(cancellationToken);
        var parentIncome = await GetParentIncomeWindowsAsync(creatorStories, cancellationToken);
        var eligible = new List<ValidRead>();
        foreach (var session in completed)
        {
            var completedAt = session.CompletedAt!.Value;
            var elapsedSeconds = Math.Max(0, Math.Floor((completedAt - session.StartedAt).TotalSeconds));
            var readSeconds = Math.Min(session.TimeSpentSeconds, elapsedSeconds);
            if (readSeconds < settings.MinimumReadSeconds
                || !storyById.TryGetValue(session.StoryId, out var story)
                || !WasPublishedAt(story, completedAt, budgetStart, toExclusive, ignoreViolationRemoval)
                || !ownerByChild.TryGetValue(session.ChildProfileId, out var ownerUserId)
                || ownerUserId == story.AuthorUserId
                || parentIncome.TryGetValue(story.AuthorUserId, out var windows) && !windows.Any(window => window.Covers(completedAt))
                || !plansByUser[ownerUserId].Any(plan => plan.StartAt <= completedAt && completedAt < plan.EndAt)
                || session.StoryVersionId is not int versionId)
            {
                continue;
            }

            eligible.Add(new ValidRead(
                session.Id, versionId, session.StoryId, session.ChildProfileId, ownerUserId, completedAt,
                VietnamTime.LocalDate(completedAt)));
        }

        var fullyReadSessionIds = await GetFullyReadSessionIdsAsync(eligible, cancellationToken);
        return eligible
            .Where(read => fullyReadSessionIds.Contains(read.SessionId))
            .GroupBy(read => (read.ChildProfileId, read.StoryId, read.Day))
            .SelectMany(group => group.OrderBy(read => read.CompletedAt).ThenBy(read => read.SessionId)
                .Take(settings.ValidReadsPerStoryPerChildPerDay))
            .GroupBy(read => (read.ChildProfileId, read.Day))
            .SelectMany(group => group.OrderBy(read => read.CompletedAt).ThenBy(read => read.StoryId)
                .Take(settings.ValidReadsPerChildPerDay))
            .GroupBy(read => (read.OwnerUserId, Month: new DateTime(read.Day.Year, read.Day.Month, 1)))
            .SelectMany(group => group.OrderBy(read => read.CompletedAt).ThenBy(read => read.StoryId)
                .ThenBy(read => read.ChildProfileId).Take(settings.ValidReadsPerFamilyPerMonth))
            // Lượt trước kỳ chỉ dùng để trừ hạn mức của tháng.
            .Where(read => read.CompletedAt >= from)
            .ToList();
    }

    /// <summary>Khoảng được tính tiền của từng tác giả là phụ huynh; phụ huynh chưa được duyệt có danh sách rỗng, Creator không có mặt.</summary>
    private async Task<Dictionary<int, List<ParentIncomeWindow>>> GetParentIncomeWindowsAsync(
        IReadOnlyList<Story> creatorStories, CancellationToken cancellationToken)
    {
        var authorIds = creatorStories.Select(story => story.AuthorUserId).Distinct().ToList();
        if (authorIds.Count == 0) return [];

        // Tính cả tài khoản đã xóa: nếu bị bộ lọc ẩn đi thì lượt đọc cũ của phụ huynh đó sẽ được coi như của Creator.
        var (parents, _) = await _unitOfWork.Repository<UserAccount>().GetPagedIncludingDeletedAsync(
            1, authorIds.Count, user => authorIds.Contains(user.Id) && user.Role == UserRole.User,
            users => users.OrderBy(user => user.Id), cancellationToken);
        var parentIds = parents.Select(user => user.Id).ToList();
        if (parentIds.Count == 0) return [];

        var windows = (await _unitOfWork.Repository<ParentIncomeWindow>().FindAsync(
                window => parentIds.Contains(window.UserId), cancellationToken: cancellationToken))
            .ToLookup(window => window.UserId);
        return parentIds.ToDictionary(id => id, id => windows[id].ToList());
    }

    private async Task<HashSet<int>> GetFullyReadSessionIdsAsync(
        IReadOnlyList<ValidRead> eligible, CancellationToken cancellationToken)
    {
        if (eligible.Count == 0)
        {
            return [];
        }

        var versionIds = eligible.Select(read => read.StoryVersionId).Distinct().ToList();
        var sessionIds = eligible.Select(read => read.SessionId).ToList();
        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            scene => !scene.IsDeleted && versionIds.Contains(scene.StoryVersionId), cancellationToken: cancellationToken);
        var pageViews = await _unitOfWork.Repository<TelemetryLog>().FindAsync(
            log => log.EventType == TelemetryEventType.PageViewed && sessionIds.Contains(log.ReadingSessionId),
            cancellationToken: cancellationToken);

        // Trang đầu hiện ngay khi mở truyện nên có thể chưa có PageViewed.
        var requiredPagesByVersion = scenes.GroupBy(scene => scene.StoryVersionId).ToDictionary(
            group => group.Key,
            group => group.Select(scene => scene.SceneIndex + 1).Distinct().Order().Skip(1).ToArray());
        var viewedPagesBySession = pageViews
            .Select(log => (log.ReadingSessionId, Page: ReadPageNumber(log.EventPayload)))
            .Where(view => view.Page.HasValue)
            .GroupBy(view => view.ReadingSessionId)
            .ToDictionary(group => group.Key, group => group.Select(view => view.Page.GetValueOrDefault()).ToHashSet());

        return eligible.Where(read =>
                requiredPagesByVersion.TryGetValue(read.StoryVersionId, out var pages)
                && (pages.Length == 0 || (viewedPagesBySession.TryGetValue(read.SessionId, out var viewedPages)
                    && viewedPages.IsSupersetOf(pages))))
            .Select(read => read.SessionId)
            .ToHashSet();
    }

    private static int? ReadPageNumber(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("page", out var page)
                && page.ValueKind == JsonValueKind.Number
                && page.TryGetInt32(out var pageNumber)
                ? pageNumber : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsCurrentlyPublished(Story story) =>
        story.IsPublished && story.ArchivedAt == null && story.Status != StoryStatus.Rejected;

    /// <summary>
    /// Không tính nếu chưa có PublishedAt, lượt hoàn thành trước PublishedAt, hoặc truyện Rejected chưa có ArchivedAt.
    /// Truyện Rejected có ArchivedAt tiếp tục áp dụng luật gỡ: vi phạm trong kỳ loại mọi lượt kỳ đó, còn lượt trước
    /// ArchivedAt được giữ nếu gỡ ngoài kỳ. ignoreViolationRemoval chỉ bỏ bước loại do vi phạm trong kỳ và vẫn yêu cầu
    /// CompletedAt trước ArchivedAt. Khi chưa Archived, truyện đang xuất bản hoặc lượt trước UnpublishedAt được tính.
    /// </summary>
    private static bool WasPublishedAt(Story story, DateTime readAt, DateTime from, DateTime toExclusive,
        bool ignoreViolationRemoval = false)
    {
        if (story.PublishedAt == null || readAt < story.PublishedAt
            || story.Status == StoryStatus.Rejected && story.ArchivedAt == null)
        {
            return false;
        }

        if (story.ArchivedAt != null)
        {
            var removedInPeriod = story.ArchivedAt >= from && story.ArchivedAt < toExclusive;
            var removedForViolation = story.ArchivedReason != ArchivedReason.SupervisorPreference;
            if (!ignoreViolationRemoval && removedInPeriod && removedForViolation)
            {
                return false;
            }

            return readAt < story.ArchivedAt;
        }

        return story.IsPublished || story.UnpublishedAt != null && readAt < story.UnpublishedAt;
    }

    private static decimal Rate(int completed, int views) =>
        views == 0 ? 0m : Math.Round((decimal)completed / views, 4);

    /// <summary>Phần chia = quỹ × lượt đọc hợp lệ của mình ÷ tổng lượt đọc hợp lệ của mọi Creator, làm tròn xuống đến đồng.</summary>
    private static long Share(int reads, long fund, int allReads) =>
        allReads == 0 ? 0 : reads * fund / allReads;

    private sealed record ValidRead(
        int SessionId, int StoryVersionId, int StoryId, int ChildProfileId, int OwnerUserId, DateTime CompletedAt, DateTime Day);

    private sealed record CreatorEarningBreakdown(
        HashSet<int> OwnStoryIds,
        List<(CreatorEarningPeriod Period, long Amount, List<ValidRead> Reads)> ClosedShares,
        Dictionary<int, int> ForfeitedReadsByStory,
        Dictionary<int, long> ForfeitedEarningsByStory,
        long ClosedEarningsVnd,
        long UnclosedEstimatedEarningsVnd);

    private sealed record CreatorEarningsCalculation(
        PlanSettings Settings,
        List<ValidRead> ValidReads,
        Dictionary<int, CreatorEarningBreakdown> Creators,
        DateTime? ClosedThrough,
        List<ValidRead> UnclosedReads,
        bool HasUnclosed,
        long UnclosedFundVnd,
        DateTime CappedEnd);
}
