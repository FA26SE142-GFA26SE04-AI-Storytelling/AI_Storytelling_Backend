using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<AiSafetyStatsTabDto> GetAiSafetyAsync(
        AiSafetyStatsQuery query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var from = previous?.From ?? window.From;
        var toExclusive = window.ToExclusive;
        StatBuckets.Split(window, groupBy);

        var requests = await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
            request => request.CreatedAt >= from && request.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);
        var reviews = await _unitOfWork.Repository<ModerationItem>().FindAsync(
            review => review.DecidedAt >= from && review.DecidedAt < toExclusive,
            cancellationToken: cancellationToken);
        var reports = await _unitOfWork.Repository<ContentReport>().FindAsync(
            report => report.CreatedAt >= from && report.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);

        var scopes = query.Scopes;
        var filterByScope = scopes.Count > 0;
        var relatedStoryIds = requests.Select(request => request.StoryId)
            .Concat(filterByScope ? reports.Select(report => report.StoryId) : [])
            .Concat(filterByScope
                ? reviews.Where(review => review.StoryId.HasValue).Select(review => review.StoryId!.Value)
                : [])
            .Distinct().ToList();
        var stories = await _unitOfWork.Repository<Story>().FindAsync(
            story => (!filterByScope || scopes.Contains(story.Scope))
                && (relatedStoryIds.Contains(story.Id)
                    || (story.Source == StorySource.Ai && story.CreatedAt >= from && story.CreatedAt < toExclusive)),
            cancellationToken: cancellationToken);
        var storiesById = stories.ToDictionary(story => story.Id);
        var aiStories = stories.Where(story => story.Source == StorySource.Ai).ToList();
        var aiRequests = requests.Where(request => storiesById.TryGetValue(request.StoryId, out var story)
            && story.Source == StorySource.Ai).ToList();
        // Truyện phụ huynh tải lên (Manual) cũng qua bộ lọc nên cũng được đếm khi bị chặn.
        var scopedRequests = requests.Where(request => !filterByScope || storiesById.ContainsKey(request.StoryId)).ToList();
        var scopedReviews = reviews.Where(review => !filterByScope || review.StoryId is not int storyId
            || storiesById.ContainsKey(storyId)).ToList();
        var scopedReports = reports.Where(report => !filterByScope || storiesById.ContainsKey(report.StoryId)).ToList();
        var reviewTimes = scopedReviews.Where(review =>
                (review.ItemType is ModerationItemType.PublicStoryReview or ModerationItemType.GrayZoneStory)
                && review.CreatedAt <= review.DecidedAt)
            .Select(review => (At: review.DecidedAt!.Value, Hours: (review.DecidedAt.Value - review.CreatedAt).Ticks
                / (decimal)TimeSpan.TicksPerHour)).ToList();
        var block = InputGuardrailDecision.Block.ToString();
        var allow = InputGuardrailDecision.Allow.ToString();

        Dictionary<string, decimal> ValuesFor(StatWindow period)
        {
            var created = aiStories.Where(story => period.Contains(story.CreatedAt)).ToList();
            var approved = created.Count(story => StatusGroup(story.Status) == StoryStatusGroup.Approved);
            var rejected = created.Count(story => StatusGroup(story.Status) == StoryStatusGroup.Rejected);
            var averageHours = reviewTimes.Where(review => period.Contains(review.At))
                .Select(review => review.Hours).DefaultIfEmpty().Average();
            return new()
            {
                ["aiStoriesCreated"] = created.Count,
                ["humanApproved"] = approved,
                ["approvalRate"] = StatSeries.Rate(approved, approved + rejected),
                ["guardrailBlocked"] = scopedRequests.Count(request => request.GuardrailDecision == block
                    && period.Contains(request.CreatedAt)),
                ["avgReviewHours"] = Math.Round(averageHours, 1, MidpointRounding.AwayFromZero),
                ["contentReports"] = scopedReports.Count(report => period.Contains(report.CreatedAt))
            };
        }

        Dictionary<string, decimal> SampleSizesFor(StatWindow period) => new()
        {
            ["approvalRate"] = aiStories.Count(story => period.Contains(story.CreatedAt)
                && StatusGroup(story.Status) is StoryStatusGroup.Approved or StoryStatusGroup.Rejected),
            ["avgReviewHours"] = reviewTimes.Count(review => period.Contains(review.At))
        };

        var priorSamples = previous is null ? null : SampleSizesFor(previous);
        var current = ValuesFor(window);
        var prior = previous is null ? null : ValuesFor(previous);
        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, ValuesFor);
        var currentRequests = aiRequests.Where(request => window.Contains(request.CreatedAt)).ToList();
        var pipelineStatuses = currentRequests.Where(request => request.GuardrailDecision != block)
            .Select(request => storiesById[request.StoryId].Status).ToList();
        var reportReasons = scopedReports.Where(report => window.Contains(report.CreatedAt))
            .ToLookup(report => report.Reason);

        return new AiSafetyStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = current.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, prior?[metric.Key])),
            Series = series,
            PreviousSeries = previousSeries,
            SampleSizes = SampleSizesFor(window).ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, priorSamples?[metric.Key])),
            Pipeline =
            [
                new() { Key = "requested", Label = "Yêu cầu tạo truyện", Value = currentRequests.Count },
                new()
                {
                    Key = "guardrailPassed", Label = "Qua kiểm tra an toàn tự động",
                    Value = currentRequests.Count(request => request.GuardrailDecision == allow)
                },
                new()
                {
                    Key = "reachedHumanReview", Label = "Đến bước người duyệt",
                    Value = pipelineStatuses.Count(status => status is StoryStatus.ContentReview or StoryStatus.MediaReview
                        || StatusGroup(status) is StoryStatusGroup.Approved or StoryStatusGroup.Rejected)
                },
                new()
                {
                    Key = "humanApproved", Label = "Được người duyệt",
                    Value = pipelineStatuses.Count(status => StatusGroup(status) == StoryStatusGroup.Approved)
                },
                new() { Key = "ready", Label = "Sẵn sàng cho bé", Value = pipelineStatuses.Count(status => status == StoryStatus.Ready) }
            ],
            ByReportReason = Enum.GetValues<ContentReportReason>()
                .Select(reason => Row(reason.ToString(), reportReasons[reason].Count())).ToList(),
            ByReviewOutcome = scopedReviews.Where(review => window.Contains(review.DecidedAt!.Value))
                .GroupBy(review => review.Status).OrderBy(group => group.Key)
                .Select(group => Row(group.Key.ToString(), group.Count())).ToList(),
            ByAgeBand = aiStories.Where(story => window.Contains(story.CreatedAt))
                .GroupBy(story => string.IsNullOrEmpty(story.AgeBand) ? "unknown" : story.AgeBand)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => Row(group.Key, group.Count())).ToList()
        };

        static StatBreakdownRowDto Row(string key, int count) => new() { Key = key, Label = key, Value = count };
    }
}
