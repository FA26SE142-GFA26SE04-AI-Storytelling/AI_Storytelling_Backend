using System.Globalization;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<ContentStatsTabDto> GetContentAsync(
        ContentStatsQuery query, CancellationToken cancellationToken = default)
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

        var sessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => session.Status == SessionStatus.Completed && session.CompletedAt != null
                && session.CompletedAt >= queryFrom && session.CompletedAt < toExclusive,
            cancellationToken: cancellationToken);
        // List, không dùng mảng: C# 14 gắn mảng.Contains vào ReadOnlySpan và EF không dịch được.
        var readStoryIds = sessions.Select(session => session.StoryId).Distinct().ToList();
        var sources = query.Sources.ToList();
        var scopes = query.Scopes.ToList();
        var stories = await _unitOfWork.Repository<Story>().FindAsync(
            story => ((story.CreatedAt >= queryFrom && story.CreatedAt < toExclusive) || readStoryIds.Contains(story.Id))
                && (sources.Count == 0 || sources.Contains(story.Source))
                && (scopes.Count == 0 || scopes.Contains(story.Scope)),
            cancellationToken: cancellationToken);
        var candidateIds = stories.Select(story => story.Id).ToList();
        var links = await _unitOfWork.Repository<StoryCategory>().FindAsync(
            link => candidateIds.Contains(link.StoryId), cancellationToken: cancellationToken);
        var categoriesByStory = links.ToLookup(link => link.StoryId, link => link.ContentCategoryId);
        var categories = (await _unitOfWork.Repository<ContentCategory>().GetAllAsync(cancellationToken))
            .ToDictionary(category => category.Id);
        var categoryIds = query.CategoryIds.ToHashSet();
        var matchingStories = stories
            .Where(story => categoryIds.Count == 0 || categoriesByStory[story.Id].Any(categoryIds.Contains))
            .ToDictionary(story => story.Id);

        var statuses = query.StoryStatuses.ToHashSet();
        var created = matchingStories.Values.Where(story => InPeriod(story.CreatedAt, queryFrom, toExclusive)
            && (statuses.Count == 0 || StatusGroup(story.Status) is { } group && statuses.Contains(group))).ToList();
        var readings = sessions.Where(session => matchingStories.ContainsKey(session.StoryId)).ToList();
        var currentStories = created.Where(story => story.CreatedAt >= window.From).ToList();
        var currentReadings = readings.Where(session => session.CompletedAt >= window.From).ToList();
        var currentSummary = Summarize(currentStories, currentReadings.Count);
        var previousSummary = previous is null ? null : Summarize(
            created.Where(story => story.CreatedAt < window.From).ToList(),
            readings.Count(session => session.CompletedAt < window.From));
        var storiesByDay = currentStories.ToLookup(story => story.CreatedAt.Date);
        var readingsByDay = currentReadings.ToLookup(session => session.CompletedAt!.Value.Date);

        return new ContentStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = currentSummary.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, previousSummary?[metric.Key])),
            Series = buckets.Select(bucket =>
            {
                var days = Enumerable.Range(0, bucket.Days).Select(day => bucket.From.AddDays(day)).ToArray();
                var bucketStories = days.SelectMany(day => storiesByDay[day]).ToList();
                return new StatSeriesPointDto
                {
                    BucketStart = bucket.From,
                    BucketEnd = bucket.LastDay,
                    Values = new()
                    {
                        ["storiesCreated"] = bucketStories.Count,
                        ["storiesApproved"] = bucketStories.Count(story => StatusGroup(story.Status) == StoryStatusGroup.Approved),
                        ["readingSessionsCompleted"] = days.Sum(day => readingsByDay[day].Count())
                    }
                };
            }).ToList(),
            ByCategory = currentStories.SelectMany(story => categoriesByStory[story.Id].Distinct())
                .Where(categories.ContainsKey).GroupBy(id => id).OrderBy(group => group.Key)
                .Select(group => Breakdown(group.Key.ToString(CultureInfo.InvariantCulture),
                    categories[group.Key].DisplayName, group.Count(), currentStories.Count)).ToList(),
            BySource = GroupBreakdown(currentStories, story => story.Source),
            ByScope = GroupBreakdown(currentStories, story => story.Scope),
            ByStatusGroup = GroupBreakdown(
                currentStories.Where(story => StatusGroup(story.Status).HasValue), story => StatusGroup(story.Status)),
            TopStories = currentReadings.GroupBy(session => session.StoryId)
                .Select(group => (Story: matchingStories[group.Key], ReadCount: group.Count()))
                .OrderByDescending(item => item.ReadCount).ThenBy(item => item.Story.Id).Take(10)
                .Select(item => new TopStoryDto
                {
                    StoryId = item.Story.Id,
                    Title = item.Story.Title ?? "",
                    Source = item.Story.Source.ToString(),
                    Scope = item.Story.Scope.ToString(),
                    CompletedReadings = item.ReadCount
                }).ToList(),
            CategoryOptions = categories.Values.OrderBy(category => category.Id)
                .Select(category => new StatOptionDto
                {
                    Id = category.Id,
                    Name = category.DisplayName,
                    Type = category.Group.ToString(),
                    IsActive = category.IsActive
                }).ToList()
        };

        List<StatBreakdownRowDto> GroupBreakdown<TKey>(IEnumerable<Story> items, Func<Story, TKey> keySelector) =>
            items.GroupBy(keySelector).OrderBy(group => group.Key).Select(group =>
            {
                var label = group.Key!.ToString()!;
                return Breakdown(label, label, group.Count(), currentStories.Count);
            }).ToList();

        static bool InPeriod(DateTime at, DateTime from, DateTime end) => at >= from && at < end;
    }

    private static Dictionary<string, decimal> Summarize(IReadOnlyList<Story> stories, int readingCount)
    {
        var approved = stories.Count(story => StatusGroup(story.Status) == StoryStatusGroup.Approved);
        var rejected = stories.Count(story => story.Status == StoryStatus.Rejected);
        var decisions = approved + rejected;
        return new()
        {
            ["storiesCreated"] = stories.Count,
            ["storiesInReview"] = stories.Count(story => StatusGroup(story.Status) == StoryStatusGroup.InReview),
            ["storiesApproved"] = approved,
            ["storiesRejected"] = rejected,
            ["approvalRate"] = decisions == 0 ? 0m : Math.Round(approved * 100m / decisions, 1, MidpointRounding.AwayFromZero),
            ["readingSessionsCompleted"] = readingCount
        };
    }

    private static StoryStatusGroup? StatusGroup(StoryStatus status) => status switch
    {
        StoryStatus.Draft => StoryStatusGroup.Draft,
        StoryStatus.OutlineReview or StoryStatus.ContentReview or StoryStatus.MediaReview => StoryStatusGroup.InReview,
        StoryStatus.Approved or StoryStatus.MediaProcessing or StoryStatus.Ready => StoryStatusGroup.Approved,
        StoryStatus.Rejected => StoryStatusGroup.Rejected,
        _ => null
    };
}
