using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService
{
    public async Task<LearningStatsTabDto> GetLearningAsync(
        LearningStatsQuery query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var span = new StatWindow(previous?.From ?? window.From, window.ToExclusive);
        StatBuckets.Split(window, groupBy);

        var ageBands = query.AgeBands;
        var storySources = query.StorySources;
        var filterByAge = ageBands.Count > 0;
        var filterBySource = storySources.Count > 0;
        var storyRepository = _unitOfWork.Repository<Story>();
        var matchingStories = filterBySource
            ? await storyRepository.FindAsync(story => storySources.Contains(story.Source),
                cancellationToken: cancellationToken)
            : [];
        var matchingStoryIds = matchingStories.Select(story => story.Id).ToList();
        var matchingStoryIdSet = matchingStoryIds.ToHashSet();

        var loadedSessions = await LoadReadingSessionsAsync(span, cancellationToken);
        var sessions = loadedSessions.Where(session => (!filterByAge || ageBands.Contains(session.ChildProfile!.AgeBand))
            && (!filterBySource || matchingStoryIdSet.Contains(session.StoryId))).ToList();

        // Quiz activity belongs to the date of the answer, even for older sessions.
        var attempts = await _unitOfWork.Repository<QuizAttempt>().FindAsync(
            attempt => attempt.AnsweredAt >= span.From && attempt.AnsweredAt < span.ToExclusive
                && attempt.IsCorrect != null && attempt.ReadingSession != null && !attempt.ReadingSession.IsDeleted
                && attempt.ReadingSession.ChildProfile != null && !attempt.ReadingSession.ChildProfile.IsDeleted
                && attempt.ReadingSession.ChildProfile.Status != ChildProfileStatus.Deleted
                && (!filterByAge || ageBands.Contains(attempt.ReadingSession.ChildProfile.AgeBand))
                && (!filterBySource || matchingStoryIds.Contains(attempt.ReadingSession.StoryId)),
            cancellationToken: cancellationToken);
        var words = await _unitOfWork.Repository<VocabularyNotebookEntry>().FindAsync(
            entry => entry.CollectedAt >= span.From && entry.CollectedAt < span.ToExclusive
                && entry.RemovedAt == null && entry.ChildProfile != null && !entry.ChildProfile.IsDeleted
                && entry.ChildProfile.Status != ChildProfileStatus.Deleted
                && (!filterByAge || ageBands.Contains(entry.ChildProfile.AgeBand))
                && (!filterBySource || (entry.StoryVocabulary != null && entry.StoryVocabulary.StoryVersion != null
                    && matchingStoryIds.Contains(entry.StoryVocabulary.StoryVersion.StoryId))),
            cancellationToken: cancellationToken);

        Dictionary<string, decimal> ValuesFor(StatWindow period)
        {
            var activeChildren = StatSeries.CountActiveChildren(sessions, period);
            var seconds = sessions.Where(session => period.Contains(session.StartedAt))
                .Sum(session => (long)session.TimeSpentSeconds);
            var graded = attempts.Where(attempt => period.Contains(attempt.AnsweredAt)).ToList();
            return new()
            {
                ["completedReadings"] = StatSeries.CountCompletedReadings(sessions, period),
                ["activeChildren"] = activeChildren,
                ["avgMinutesPerChild"] = activeChildren == 0 ? 0m
                    : Math.Round(seconds / (60m * activeChildren), 1, MidpointRounding.AwayFromZero),
                ["quizAccuracy"] = StatSeries.Rate(graded.Count(attempt => attempt.IsCorrect == true), graded.Count),
                // Phân biệt "không có câu trả lời" với "sai hết": cả hai đều cho tỉ lệ 0.
                ["quizAnswers"] = graded.Count,
                ["wordsCollected"] = words.Count(entry => period.Contains(entry.CollectedAt))
            };
        }

        var current = ValuesFor(window);
        var prior = previous is null ? null : ValuesFor(previous);
        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, ValuesFor);
        var completed = sessions.Where(session => session.Status == SessionStatus.Completed
            && session.CompletedAt is DateTime completedAt && window.Contains(completedAt)).ToList();
        var storyCounts = completed.GroupBy(session => session.StoryId)
            .ToDictionary(group => group.Key, group => group.Count());
        var completedStoryIds = storyCounts.Keys.ToList();
        var stories = filterBySource ? matchingStories.Where(story => storyCounts.ContainsKey(story.Id)).ToList()
            : await storyRepository.FindAsync(story => completedStoryIds.Contains(story.Id),
                cancellationToken: cancellationToken);
        var feelings = completed.ToLookup(session => session.Feeling);

        var topStories = stories.OrderByDescending(story => storyCounts[story.Id]).ThenBy(story => story.Id).Take(10).ToList();
        var authorIds = topStories.Select(story => story.AuthorUserId).Distinct().ToList();
        var authors = (await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => authorIds.Contains(user.Id), cancellationToken: cancellationToken)).ToDictionary(user => user.Id);

        return new LearningStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = current.ToDictionary(metric => metric.Key,
                metric => StatBuckets.Metric(metric.Value, prior?[metric.Key])),
            Series = series,
            PreviousSeries = previousSeries,
            ByAgeBand = completed.GroupBy(session => session.ChildProfile!.AgeBand).OrderBy(group => group.Key)
                .Select(group => new StatBreakdownRowDto
                {
                    Key = group.Key.ToString(), Label = RoadmapAge.ToText(group.Key), Value = group.Count()
                }).ToList(),
            ByFeeling = Enum.GetValues<StoryFeeling>().Cast<StoryFeeling?>().Append(null)
                .Select(feeling =>
                {
                    var key = feeling?.ToString() ?? "None";
                    return new StatBreakdownRowDto { Key = key, Label = key, Value = feelings[feeling].Count() };
                }).ToList(),
            QuizScoreBands = BuildQuizScoreBands(attempts.Where(attempt => window.Contains(attempt.AnsweredAt))),
            TopStories = topStories
                .Select(story => new TopStoryDto
                {
                    StoryId = story.Id,
                    Title = story.Title ?? "",
                    Source = story.Source.ToString(),
                    Scope = story.Scope.ToString(),
                    AuthorName = TopStoryAuthorName(story, authors.GetValueOrDefault(story.AuthorUserId)),
                    CompletedReadings = storyCounts[story.Id]
                }).ToList()
        };
    }

    /// <summary>Danh sách này Moderator cũng xem nên không trả tên thật của phụ huynh.</summary>
    private static string? TopStoryAuthorName(Story story, UserAccount? author) =>
        story.Scope != StoryScope.Creator || author is null ? null
        : author.Role == UserRole.User ? StoryService.CommunityParentAuthorName
        : ModerationQueuePolicy.DisplayName(author);

    private static List<StatBreakdownRowDto> BuildQuizScoreBands(IEnumerable<QuizAttempt> attempts)
    {
        string[] bands = ["0-49", "50-69", "70-89", "90-100"];
        var counts = new int[bands.Length];
        foreach (var session in attempts.GroupBy(attempt => attempt.ReadingSessionId))
        {
            var score = Math.Floor(session.Count(attempt => attempt.IsCorrect == true) * 100m / session.Count());
            counts[score switch { < 50 => 0, < 70 => 1, < 90 => 2, _ => 3 }]++;
        }

        return bands.Select((band, index) => new StatBreakdownRowDto
        {
            Key = band, Label = band, Value = counts[index]
        }).ToList();
    }
}
