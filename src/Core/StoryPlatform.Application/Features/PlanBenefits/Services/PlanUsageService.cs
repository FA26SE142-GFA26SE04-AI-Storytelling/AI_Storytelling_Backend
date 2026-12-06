using System.Linq.Expressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.PlanBenefits.Services;

/// <summary>
/// Truyện thư viện công khai = truyện của Creator (Scope Creator). Mọi hồ sơ trẻ của tài khoản dùng chung
/// một mức (tính theo tài khoản, không theo trẻ). Phiên mở qua gói truyện gia đình không tính.
/// </summary>
public class PlanUsageService(IUnitOfWork unitOfWork) : IPlanUsageService
{
    internal const string EventWeeklyLimitWaiver = "{\"eventWeeklyLimitWaived\":true}";

    public Task<int> CountLibraryUsageAsync(
        int ownerUserId, PlanBenefitsDto benefits, CancellationToken cancellationToken = default)
    {
        var start = benefits.NewLibraryStoriesPeriodStart;
        var end = benefits.NewLibraryStoriesResetsAt;
        return benefits.LibraryLimitRule switch
        {
            PlanBenefitsDto.OpensRule => CountLibraryOpensInPeriodAsync(ownerUserId, start, end, cancellationToken),
            PlanBenefitsDto.ReadsRule => CountLibraryReadsInPeriodAsync(ownerUserId, start, end, cancellationToken),
            _ => CountNewLibraryStoriesInPeriodAsync(ownerUserId, start, end, cancellationToken)
        };
    }

    public Task<int> CountNewLibraryStoriesThisWeekAsync(
        int ownerUserId, DateTime utcNow, CancellationToken cancellationToken = default) =>
        CountNewLibraryStoriesInPeriodAsync(
            ownerUserId, VietnamTime.StartOfWeekUtc(utcNow), VietnamTime.StartOfNextWeekUtc(utcNow), cancellationToken);

    public async Task<int> CountNewLibraryStoriesInPeriodAsync(
        int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default) =>
        (await ListNewLibraryStoryIdsInPeriodAsync(ownerUserId, periodStart, periodEnd, cancellationToken)).Count;

    public async Task<int> CountLibraryOpensInPeriodAsync(
        int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)
    {
        var sessions = await LibrarySessionsAsync(ownerUserId, null, periodStart, periodEnd, cancellationToken);
        return (await ExcludeWaivedSessionsAsync(sessions, cancellationToken)).Count;
    }

    public async Task<bool> HasOpenLibrarySessionAsync(
        int childProfileId, int storyId, int storyVersionId, DateTime utcNow, CancellationToken ct = default) =>
        await unitOfWork.Repository<ReadingSession>().FirstOrDefaultAsync(
            OpenSessionFilter(childProfileId, storyId, storyVersionId, familyConfirmationId: null, VietnamTime.StartOfDayUtc(utcNow)),
            cancellationToken: ct) != null;

    internal static Expression<Func<ReadingSession, bool>> OpenSessionFilter(
        int childProfileId, int storyId, int storyVersionId, int? familyConfirmationId, DateTime startedOnOrAfterUtc) =>
        MatchingOpenSessions(childProfileId, storyId, storyVersionId, familyConfirmationId, startedOnOrAfterUtc, stale: false);

    internal static Expression<Func<ReadingSession, bool>> StaleOpenSessionFilter(
        int childProfileId, int storyId, int storyVersionId, int? familyConfirmationId, DateTime startOfTodayUtc) =>
        MatchingOpenSessions(childProfileId, storyId, storyVersionId, familyConfirmationId, startOfTodayUtc, stale: true);

    private static Expression<Func<ReadingSession, bool>> MatchingOpenSessions(
        int childProfileId, int storyId, int storyVersionId, int? familyConfirmationId, DateTime dayStart, bool stale) =>
        session => session.ChildProfileId == childProfileId
                   && session.StoryId == storyId
                   && session.StoryVersionId == storyVersionId
                   && session.FamilyConfirmationId == familyConfirmationId
                   && !session.IsDeleted
                   && session.ForceExitRequestedAt == null
                   && (stale ? session.StartedAt < dayStart : session.StartedAt >= dayStart)
                   && (session.Status == SessionStatus.Started
                       || session.Status == SessionStatus.Reading
                       || session.Status == SessionStatus.Activity);

    public async Task<int> CountLibraryReadsInPeriodAsync(
        int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)
    {
        var sessions = await LibrarySessionsAsync(ownerUserId, null, periodStart, periodEnd, cancellationToken);
        var counted = await ExcludeWaivedSessionsAsync(sessions, cancellationToken);
        return counted.Select(session => (session.StoryId, VietnamTime.LocalDate(session.StartedAt))).Distinct().Count();
    }

    public async Task<bool> HasCountedLibraryReadTodayAsync(
        int ownerUserId, int storyId, DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var dayStart = VietnamTime.StartOfDayUtc(utcNow);
        var sessions = await LibrarySessionsAsync(ownerUserId, storyId, dayStart, dayStart.AddDays(1), cancellationToken);
        return (await ExcludeWaivedSessionsAsync(sessions, cancellationToken)).Count > 0;
    }

    public Task<IReadOnlyList<int>> ListNewLibraryStoryIdsThisWeekAsync(
        int ownerUserId, DateTime utcNow, CancellationToken cancellationToken = default) =>
        ListNewLibraryStoryIdsInPeriodAsync(
            ownerUserId, VietnamTime.StartOfWeekUtc(utcNow), VietnamTime.StartOfNextWeekUtc(utcNow), cancellationToken);

    private async Task<IReadOnlyList<int>> ListNewLibraryStoryIdsInPeriodAsync(
        int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken)
    {
        var openedInPeriod = (await FirstOpenedLibraryStoriesAsync(ownerUserId, storyId: null, cancellationToken))
            .Where(session => session.StartedAt >= periodStart && session.StartedAt < periodEnd).ToList();
        return (await ExcludeWaivedSessionsAsync(openedInPeriod, cancellationToken)).Select(session => session.StoryId).ToList();
    }

    private async Task<IReadOnlyList<ReadingSession>> ExcludeWaivedSessionsAsync(
        IReadOnlyList<ReadingSession> sessions, CancellationToken cancellationToken)
    {
        if (sessions.Count == 0)
            return [];

        var sessionIds = sessions.Select(session => session.Id).ToList();
        var waivers = await unitOfWork.Repository<TelemetryLog>().FindAsync(
            log => sessionIds.Contains(log.ReadingSessionId) && log.EventType == TelemetryEventType.SessionStarted
                && log.EventPayload == EventWeeklyLimitWaiver && !log.IsDeleted,
            cancellationToken: cancellationToken);
        var waivedSessionIds = waivers.Select(log => log.ReadingSessionId).ToHashSet();
        return sessions.Where(session => !waivedSessionIds.Contains(session.Id)).ToList();
    }

    public async Task<bool> HasOpenedLibraryStoryAsync(int ownerUserId, int storyId, CancellationToken cancellationToken = default) =>
        (await FirstOpenedLibraryStoriesAsync(ownerUserId, storyId, cancellationToken)).Count > 0;

    public async Task<int> CountWritingAssistsTodayAsync(int userId, DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var dayStart = VietnamTime.StartOfDayUtc(utcNow);
        var tasks = await unitOfWork.Repository<StoryAssistanceTask>().CountAsync(
            task => task.OwnerUserId == userId && task.CreatedAt >= dayStart, cancellationToken);
        var expansions = await unitOfWork.Repository<ParentOutlineExpansion>().FindAsync(
            expansion => expansion.OwnerUserId == userId && expansion.CreatedAt >= dayStart,
            cancellationToken: cancellationToken);
        return tasks + expansions.Select(expansion => (expansion.StoryId, expansion.OutlineHash)).Distinct().Count();
    }

    /// <summary>Lần mở đầu tiên của mỗi truyện thư viện trên mọi hồ sơ trẻ của tài khoản.</summary>
    private async Task<IReadOnlyList<ReadingSession>> FirstOpenedLibraryStoriesAsync(
        int ownerUserId, int? storyId, CancellationToken cancellationToken)
    {
        return (await LibrarySessionsAsync(ownerUserId, storyId, null, null, cancellationToken))
            .GroupBy(session => session.StoryId)
            .Select(group => group.OrderBy(session => session.StartedAt).ThenBy(session => session.Id).First())
            .ToList();
    }

    private async Task<IReadOnlyList<ReadingSession>> LibrarySessionsAsync(
        int ownerUserId, int? storyId, DateTime? periodStart, DateTime? periodEnd, CancellationToken cancellationToken)
    {
        var childIds = (await unitOfWork.Repository<ChildProfile>().FindAsync(
                child => child.OwnerUserId == ownerUserId, cancellationToken: cancellationToken))
            .Select(child => child.Id)
            .ToList();
        if (childIds.Count == 0)
        {
            return [];
        }

        var sessions = await unitOfWork.Repository<ReadingSession>().FindAsync(
            session => childIds.Contains(session.ChildProfileId) && session.FamilyConfirmationId == null
                       && (storyId == null || session.StoryId == storyId)
                       && (periodStart == null || session.StartedAt >= periodStart)
                       && (periodEnd == null || session.StartedAt < periodEnd),
            cancellationToken: cancellationToken);
        if (sessions.Count == 0)
        {
            return [];
        }

        var storyIds = sessions.Select(session => session.StoryId).Distinct().ToList();
        var libraryStoryIds = (await unitOfWork.Repository<Story>().FindAsync(
                story => storyIds.Contains(story.Id) && story.Scope == StoryScope.Creator,
                cancellationToken: cancellationToken))
            .Select(story => story.Id)
            .ToHashSet();

        return sessions
            .Where(session => libraryStoryIds.Contains(session.StoryId))
            .ToList();
    }
}
