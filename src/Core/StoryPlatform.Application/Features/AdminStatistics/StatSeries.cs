using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics;

public static class StatSeries
{
    public static (List<StatSeriesPointDto> Series, List<StatSeriesPointDto>? PreviousSeries) Build(
        StatWindow window, StatWindow? previous, StatGroupBy groupBy,
        Func<StatWindow, Dictionary<string, decimal>> valuesFor)
    {
        return (BuildPeriod(window), previous is null ? null : BuildPeriod(previous));

        List<StatSeriesPointDto> BuildPeriod(StatWindow period) => StatBuckets.Split(period, groupBy)
            .Select(bucket => new StatSeriesPointDto
            {
                BucketStart = bucket.From,
                BucketEnd = bucket.LastDay,
                Values = valuesFor(bucket)
            }).ToList();
    }

    public static int CountCompletedReadings(IEnumerable<ReadingSession> sessions, StatWindow window) =>
        sessions.Count(session => session.Status == SessionStatus.Completed
            && session.CompletedAt is DateTime completedAt && window.Contains(completedAt));

    public static int CountActiveChildren(IEnumerable<ReadingSession> sessions, StatWindow window) =>
        sessions.Where(session => window.Contains(session.StartedAt))
            .Select(session => session.ChildProfileId).Distinct().Count();

    public static int CountNewParents(IEnumerable<UserAccount> users, StatWindow window) =>
        users.Count(user => user.Role == UserRole.User && window.Contains(user.CreatedAt));

    public static decimal Rate(decimal numerator, decimal denominator) =>
        denominator == 0m ? 0m : Math.Round(numerator * 100m / denominator, 1, MidpointRounding.AwayFromZero);
}
