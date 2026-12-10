using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public partial class ParentReadingFeedbackService : IChildStoryProgressReader
{
    /// <summary>Phía bé: childProfileId lấy từ token bé nên không qua guard phụ huynh. Chỉ nạp phiên, số cảnh, tương tác, câu đố và vị trí đọc.</summary>
    public async Task<IReadOnlyDictionary<int, ChildStoryProgressDto>> ReadAsync(
        int childProfileId, IReadOnlyCollection<int> storyIds, CancellationToken ct)
    {
        var result = new Dictionary<int, ChildStoryProgressDto>();
        if (storyIds.Count == 0) return result;
        var ids = storyIds.ToList();
        var sessions = (await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => session.ChildProfileId == childProfileId && ids.Contains(session.StoryId) && !session.IsDeleted,
            cancellationToken: ct)).ToList();
        if (sessions.Count == 0) return result;

        var versionIds = sessions.Where(session => session.StoryVersionId.HasValue)
            .Select(session => session.StoryVersionId!.Value).Distinct().ToList();
        var pageCounts = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                scene => versionIds.Contains(scene.StoryVersionId) && !scene.IsDeleted, cancellationToken: ct))
            .GroupBy(scene => scene.StoryVersionId).ToDictionary(group => group.Key, group => group.Count());
        var sessionIds = sessions.Select(session => session.Id).ToList();
        var quiz = await LoadQuizAsync(versionIds, sessionIds, ct);
        var listeningFeedback = await LoadListeningFeedbackAsync(sessionIds, ct);
        var shownListening = await LoadShownListeningAsync(childProfileId, sessions, ct);
        var lastPages = (await _unitOfWork.Repository<ReadingProgress>().FindAsync(
                progress => progress.ChildProfileId == childProfileId && ids.Contains(progress.StoryId), cancellationToken: ct))
            .GroupBy(progress => progress.StoryId).ToDictionary(group => group.Key, group => group.First().LastPageRead);

        foreach (var story in sessions.GroupBy(session => session.StoryId))
        {
            var items = story.Select(session =>
            {
                var versionId = session.StoryVersionId;
                var quizCount = quiz.ItemsOf(versionId).Count;
                return new ParentReadingFeedbackItemDto
                {
                    SessionId = session.Id,
                    PagesCompleted = PagesDone(session, versionId.HasValue ? pageCounts.GetValueOrDefault(versionId.Value) : 0),
                    TotalPages = versionId.HasValue ? pageCounts.GetValueOrDefault(versionId.Value) : 0,
                    QuizTotalQuestions = quizCount,
                    QuizBestPercent = quizCount == 0 ? null : QuizRunCalculator.BestPercent(quiz.RunsOf(versionId), quizCount),
                    ListeningInteractions = listeningFeedback.GetValueOrDefault(session.Id) ?? [],
                    SkippedListeningInteractions = SkippedListening(shownListening.GetValueOrDefault(session.Id),
                        listeningFeedback.GetValueOrDefault(session.Id))
                };
            }).ToList();
            var latest = story.OrderByDescending(session => session.StartedAt).ThenByDescending(session => session.Id).First();
            var inProgress = latest.Status != SessionStatus.Completed;
            result[story.Key] = new ChildStoryProgressDto(
                inProgress,
                inProgress ? lastPages.GetValueOrDefault(story.Key, 1) : null,
                latest.StoryVersionId is int versionOfLatest ? pageCounts.GetValueOrDefault(versionOfLatest) : null,
                StoryCompletionCalculator.Percent(items));
        }

        return result;
    }
}
