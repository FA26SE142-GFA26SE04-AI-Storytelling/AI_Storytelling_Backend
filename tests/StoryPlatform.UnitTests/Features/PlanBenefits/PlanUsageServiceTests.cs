using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.PlanBenefits;

public sealed class PlanUsageServiceTests
{
    private const int OwnerId = 7;
    // Thứ Tư 11/11/2026 10:00 giờ Việt Nam; tuần bắt đầu 09/11 00:00 VN = 08/11 17:00Z.
    private static readonly DateTime Now = new(2026, 11, 11, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WeekStart = new(2026, 11, 8, 17, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _uow = new();
    private readonly PlanUsageService _sut;
    private int _nextId = 1;

    [Fact]
    public async Task Same_outline_across_sections_counts_once_per_story_and_day()
    {
        _uow.Seed(new StoryAssistanceTask { Id = 1, OwnerUserId = OwnerId, CreatedAt = Now });
        _uow.Seed(new ParentOutlineExpansion { Id = 1, OwnerUserId = OwnerId, StoryId = 20,
            OutlineHash = "same", SectionKey = "opening", CreatedAt = Now });
        _uow.Seed(new ParentOutlineExpansion { Id = 2, OwnerUserId = OwnerId, StoryId = 20,
            OutlineHash = "same", SectionKey = "events", CreatedAt = Now });
        _uow.Seed(new ParentOutlineExpansion { Id = 3, OwnerUserId = OwnerId, StoryId = 20,
            OutlineHash = "different", SectionKey = "ending", CreatedAt = Now });
        _uow.Seed(new ParentOutlineExpansion { Id = 4, OwnerUserId = OwnerId, StoryId = 20,
            OutlineHash = "yesterday", CreatedAt = Now.AddDays(-1) });
        Assert.Equal(3, await _sut.CountWritingAssistsTodayAsync(OwnerId, Now));
    }

    [Fact]
    public async Task LibraryUsage_OwnerWithoutChildProfiles_IsZero()
    {
        Session(1, 10, Now);
        const int ownerWithoutChildren = 98; // 99 đã có hồ sơ trẻ trong fixture

        Assert.Equal(0, await _sut.CountLibraryOpensInPeriodAsync(ownerWithoutChildren, WeekStart, WeekStart.AddDays(7)));
        Assert.Equal(0, await _sut.CountLibraryReadsInPeriodAsync(ownerWithoutChildren, WeekStart, WeekStart.AddDays(7)));
        Assert.False(await _sut.HasCountedLibraryReadTodayAsync(ownerWithoutChildren, 10, Now));
        Assert.False(await _sut.HasOpenedLibraryStoryAsync(ownerWithoutChildren, 10));
    }

    [Theory]
    [InlineData(PlanBenefitsDto.OpensRule, 4)]
    [InlineData(PlanBenefitsDto.ReadsRule, 3)]
    [InlineData(PlanBenefitsDto.NewStoriesRule, 1)]
    public async Task CountLibraryUsage_UsesBenefitRuleAndPeriod(string rule, int expected)
    {
        Session(1, 10, Now.AddMinutes(-1));
        Session(1, 10, Now);
        Session(2, 10, Now.AddHours(1));
        Session(1, 10, Now.AddDays(1));
        Session(1, 11, Now.AddDays(1));
        Session(1, 12, Now.AddDays(2));

        var benefits = new PlanBenefitsDto
        {
            LibraryLimitRule = rule,
            NewLibraryStoriesPeriodStart = Now,
            NewLibraryStoriesResetsAt = Now.AddDays(2)
        };
        Assert.Equal(expected, await _sut.CountLibraryUsageAsync(OwnerId, benefits));
    }

    [Fact]
    public async Task CountReads_SameStorySameDay_TwoChildrenThreeSessions_IsOne()
    {
        Session(1, 10, Now);
        Session(2, 10, Now.AddHours(1));
        Session(1, 10, Now.AddHours(2));
        Assert.Equal(1, await _sut.CountLibraryReadsInPeriodAsync(OwnerId, WeekStart, WeekStart.AddDays(7)));
    }

    [Fact]
    public async Task CountReads_SameStoryTwoDays_IsTwo()
    {
        Session(1, 10, Now);
        Session(1, 10, Now.AddDays(1));
        Assert.Equal(2, await _sut.CountLibraryReadsInPeriodAsync(OwnerId, WeekStart, WeekStart.AddDays(7)));
    }

    [Fact]
    public async Task CountReads_SameVietnamDayAcrossUtcMidnight_IsOne()
    {
        var first = new DateTime(2026, 11, 14, 23, 30, 0, DateTimeKind.Utc);
        Session(1, 10, first);
        Session(2, 10, first.AddMinutes(90));
        Assert.Equal(1, await _sut.CountLibraryReadsInPeriodAsync(OwnerId, WeekStart, WeekStart.AddDays(7)));
    }

    [Fact]
    public async Task CountReads_ExcludesFamilyPackageWaiverAndNonLibrary()
    {
        Session(1, 10, Now);
        WaiveLastSession();
        Session(2, 11, Now, familyConfirmationId: 5);
        Session(1, 20, Now);
        Session(3, 12, Now);
        Session(2, 13, Now);
        Assert.Equal(1, await _sut.CountLibraryReadsInPeriodAsync(OwnerId, WeekStart, WeekStart.AddDays(7)));
    }

    [Fact]
    public async Task CountReads_OnlyInsidePeriod()
    {
        Session(1, 10, Now.AddTicks(-1));
        Session(1, 11, Now);
        Session(1, 12, Now.AddHours(1));
        Assert.Equal(1, await _sut.CountLibraryReadsInPeriodAsync(OwnerId, Now, Now.AddHours(1)));
    }

    [Fact]
    public async Task HasCountedToday_TrueOnlyForNonWaivedSessionStartedTodayVietnam()
    {
        var midnight = Now.Date.AddHours(-7);
        Session(1, 10, midnight.AddTicks(-1));
        Session(1, 10, midnight);
        WaiveLastSession();
        Session(1, 10, midnight, familyConfirmationId: 5);
        Assert.False(await _sut.HasCountedLibraryReadTodayAsync(OwnerId, 10, Now));
        Session(2, 10, midnight);
        Assert.True(await _sut.HasCountedLibraryReadTodayAsync(OwnerId, 10, Now));
    }

    [Fact]
    public async Task CountOpens_CountsEachSessionWithinPeriod()
    {
        var end = Now.AddHours(1);
        Session(1, 10, Now.AddTicks(-1));
        Session(1, 10, Now);
        Session(1, 10, Now.AddMinutes(1));
        Session(2, 10, Now.AddMinutes(1));
        Session(1, 10, end);

        Assert.Equal(3, await _sut.CountLibraryOpensInPeriodAsync(OwnerId, Now, end));
    }

    [Fact]
    public async Task CountOpens_ExcludesFamilyPackageWaiverNonLibraryAndOtherOwner()
    {
        Session(1, 10, Now);
        WaiveLastSession();
        Session(2, 11, Now, familyConfirmationId: 5);
        Session(1, 20, Now);
        Session(3, 12, Now);

        Assert.Equal(0, await _sut.CountLibraryOpensInPeriodAsync(OwnerId, Now, Now.AddHours(1)));
    }

    [Theory]
    [InlineData(SessionStatus.Started, true)]
    [InlineData(SessionStatus.Reading, true)]
    [InlineData(SessionStatus.Activity, true)]
    [InlineData(SessionStatus.Completed, false)]
    public async Task HasOpenLibrarySession_MatchesStartConditions(SessionStatus status, bool expected)
    {
        _uow.Seed(new ReadingSession
        {
            Id = 1, ChildProfileId = 1, StoryId = 10, StoryVersionId = 100, StartedAt = Now, Status = status
        });
        var session = _uow.Items<ReadingSession>().Single();

        Assert.Equal(expected, await _sut.HasOpenLibrarySessionAsync(1, 10, 100, Now));
        Assert.False(await _sut.HasOpenLibrarySessionAsync(2, 10, 100, Now));
        Assert.False(await _sut.HasOpenLibrarySessionAsync(1, 11, 100, Now));
        Assert.False(await _sut.HasOpenLibrarySessionAsync(1, 10, 101, Now));

        session.Status = SessionStatus.Reading;
        session.FamilyConfirmationId = 5;
        Assert.False(await _sut.HasOpenLibrarySessionAsync(1, 10, 100, Now));
        session.FamilyConfirmationId = null;
        session.ForceExitRequestedAt = Now;
        Assert.False(await _sut.HasOpenLibrarySessionAsync(1, 10, 100, Now));
        session.ForceExitRequestedAt = null;
        session.IsDeleted = true;
        Assert.False(await _sut.HasOpenLibrarySessionAsync(1, 10, 100, Now));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task HasOpenLibrarySession_UsesVietnamMidnight(int secondsFromMidnight, bool expected)
    {
        var midnight = new DateTime(2026, 11, 10, 17, 0, 0, DateTimeKind.Utc);
        _uow.Seed(new ReadingSession
        {
            Id = 1, ChildProfileId = 1, StoryId = 10, StoryVersionId = 100,
            StartedAt = midnight.AddSeconds(secondsFromMidnight), Status = SessionStatus.Reading
        });

        Assert.Equal(expected, await _sut.HasOpenLibrarySessionAsync(1, 10, 100, Now));
    }

    private void WaiveLastSession() => _uow.Seed(new TelemetryLog
    {
        Id = _nextId - 1,
        ReadingSessionId = _nextId - 1,
        EventType = TelemetryEventType.SessionStarted,
        EventPayload = "{\"eventWeeklyLimitWaived\":true}"
    });

    public PlanUsageServiceTests()
    {
        _uow.Seed(new ChildProfile { Id = 1, OwnerUserId = OwnerId, Status = ChildProfileStatus.Active });
        _uow.Seed(new ChildProfile { Id = 2, OwnerUserId = OwnerId, Status = ChildProfileStatus.Active });
        _uow.Seed(new ChildProfile { Id = 3, OwnerUserId = 99, Status = ChildProfileStatus.Active });
        foreach (var id in new[] { 10, 11, 12, 13 })
            _uow.Seed(new Story { Id = id, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready });
        _uow.Seed(new Story { Id = 20, Scope = StoryScope.Parent, Status = StoryStatus.Ready, ChildProfileId = 1 });
        _sut = new PlanUsageService(_uow);
    }

    private void Session(int childId, int storyId, DateTime startedAt, int? familyConfirmationId = null) =>
        _uow.Seed(new ReadingSession
        {
            Id = _nextId++, ChildProfileId = childId, StoryId = storyId, StartedAt = startedAt,
            FamilyConfirmationId = familyConfirmationId
        });

    [Fact]
    public async Task CountInPeriod_IgnoresFirstOpensBeforePeriodStart()
    {
        Session(1, 10, Now.AddMinutes(-1));
        Session(2, 10, Now);
        Session(1, 11, Now.AddMonths(1));

        Assert.Equal(0, await _sut.CountNewLibraryStoriesInPeriodAsync(OwnerId, Now, Now.AddMonths(1)));
    }

    [Fact]
    public async Task CountInPeriod_TwoChildrenSameStory_CountsOnce()
    {
        Session(1, 10, Now);
        Session(2, 10, Now.AddHours(1));

        Assert.Equal(1, await _sut.CountNewLibraryStoriesInPeriodAsync(OwnerId, Now, Now.AddMonths(1)));
    }

    [Fact]
    public async Task CountInPeriod_ExcludesEventWaiverAndFamilyPackageSessions()
    {
        Session(1, 10, Now);
        Session(2, 11, Now, familyConfirmationId: 5);
        _uow.Seed(new TelemetryLog
        {
            Id = 1, ReadingSessionId = 1, EventType = TelemetryEventType.SessionStarted,
            EventPayload = "{\"eventWeeklyLimitWaived\":true}"
        });

        Assert.Equal(0, await _sut.CountNewLibraryStoriesInPeriodAsync(OwnerId, Now, Now.AddMonths(1)));
    }

    [Fact]
    public async Task CountNewLibraryStories_CountsDistinctStoriesFirstOpenedThisWeek_AcrossChildren()
    {
        Session(1, 10, WeekStart.AddHours(1));
        Session(2, 10, WeekStart.AddHours(2));    // cùng truyện, trẻ khác: không tính thêm
        Session(2, 11, WeekStart.AddHours(3));
        Session(1, 11, WeekStart.AddHours(4));    // đọc lại

        Assert.Equal(2, await _sut.CountNewLibraryStoriesThisWeekAsync(OwnerId, Now));
        var ids = await _sut.ListNewLibraryStoryIdsThisWeekAsync(OwnerId, Now);
        Assert.Equal(new[] { 10, 11 }, ids.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task CountNewLibraryStories_OnlyTheFirstOpenCanWaiveTheStory()
    {
        Session(1, 10, WeekStart.AddHours(1));
        Session(2, 10, WeekStart.AddHours(2));
        Session(1, 11, WeekStart.AddHours(3));
        Session(2, 11, WeekStart.AddHours(4));
        _uow.Seed(new TelemetryLog { Id = 1, ReadingSessionId = 1, EventType = TelemetryEventType.SessionStarted,
            EventPayload = "{\"eventWeeklyLimitWaived\":true}" });
        _uow.Seed(new TelemetryLog { Id = 2, ReadingSessionId = 4, EventType = TelemetryEventType.SessionStarted,
            EventPayload = "{\"eventWeeklyLimitWaived\":true}" });

        Assert.Equal(1, await _sut.CountNewLibraryStoriesThisWeekAsync(OwnerId, Now));
        Assert.Equal(11, Assert.Single(await _sut.ListNewLibraryStoryIdsThisWeekAsync(OwnerId, Now)));
    }

    [Fact]
    public async Task CountNewLibraryStories_StoryFirstOpenedLastWeek_NotCounted()
    {
        Session(1, 10, WeekStart.AddMinutes(-1));
        Session(1, 10, WeekStart.AddHours(5));

        Assert.Equal(0, await _sut.CountNewLibraryStoriesThisWeekAsync(OwnerId, Now));
    }

    [Fact]
    public async Task CountNewLibraryStories_IgnoresParentStoriesFamilyConfirmationsAndOtherAccounts()
    {
        Session(1, 20, WeekStart.AddHours(1));
        Session(1, 12, WeekStart.AddHours(1), familyConfirmationId: 5);
        Session(3, 13, WeekStart.AddHours(1));

        Assert.Equal(0, await _sut.CountNewLibraryStoriesThisWeekAsync(OwnerId, Now));
    }

    [Fact]
    public async Task Count_ResetsAtMondayVietnam()
    {
        Session(1, 10, WeekStart.AddHours(1));

        Assert.Equal(1, await _sut.CountNewLibraryStoriesThisWeekAsync(OwnerId, WeekStart.AddDays(7).AddMinutes(-1)));
        Assert.Equal(0, await _sut.CountNewLibraryStoriesThisWeekAsync(OwnerId, WeekStart.AddDays(7)));
    }

    [Fact]
    public async Task HasOpenedLibraryStory_TrueWhenAnotherChildOpenedIt()
    {
        Session(2, 10, WeekStart.AddDays(-30));

        Assert.True(await _sut.HasOpenedLibraryStoryAsync(OwnerId, 10));
        Assert.False(await _sut.HasOpenedLibraryStoryAsync(OwnerId, 11));
    }

    [Fact]
    public async Task CountWritingAssistsToday_CountsTasksSinceVietnamMidnight()
    {
        var todayStart = new DateTime(2026, 11, 10, 17, 0, 0, DateTimeKind.Utc);
        _uow.Seed(new StoryAssistanceTask { Id = 1, OwnerUserId = OwnerId, CreatedAt = todayStart.AddMinutes(-1) });
        _uow.Seed(new StoryAssistanceTask { Id = 2, OwnerUserId = OwnerId, CreatedAt = todayStart });
        _uow.Seed(new StoryAssistanceTask { Id = 3, OwnerUserId = OwnerId, CreatedAt = Now });
        _uow.Seed(new StoryAssistanceTask { Id = 4, OwnerUserId = 99, CreatedAt = Now });

        Assert.Equal(2, await _sut.CountWritingAssistsTodayAsync(OwnerId, Now));
    }
}
