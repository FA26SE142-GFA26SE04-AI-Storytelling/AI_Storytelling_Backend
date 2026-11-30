using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.Events.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.Payments.Services;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>F-17: mức Miễn phí mở tối đa N truyện thư viện mới mỗi tuần, tính theo tài khoản (Luồng 2, 2h; Luồng 4).</summary>
public sealed class ChildReadingLibraryLimitTests
{
    private const int OwnerId = 7;
    private const int LibraryStory = 30;
    private const int LibraryVersion = 300;
    private static readonly DateTime CycleEnd = new(2026, 12, 15, 17, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime CycleStart = CycleEnd.AddMonths(-1);
    private static readonly DateTime Now = CycleEnd.AddDays(-2);

    private readonly ReadingHarness _h = new();
    private readonly InMemoryUnitOfWork _plans = new();
    private readonly Mock<IPlanBenefitService> _benefits = new();
    private readonly Mock<IPlanUsageService> _usage = new();
    private readonly Mock<IEventIntegrationHooks> _eventHooks = new();
    private readonly ChildReadingService _sut;

    public ChildReadingLibraryLimitTests()
    {
        _h.AddLibraryStory(LibraryStory, "Truyện thư viện");
        _h.Versions.Add(new StoryVersion { Id = LibraryVersion, StoryId = LibraryStory, VersionNo = 1, Title = "Truyện thư viện", IsCurrent = true });
        WeeklyLimit(3);
        NewThisWeek(3);
        _usage.Setup(u => u.HasOpenedLibraryStoryAsync(OwnerId, It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _eventHooks.Setup(h => h.IsStoryExemptFromWeeklyLimitAsync(OwnerId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _sut = CreateService(_benefits.Object, _usage.Object);
        _plans.Seed(new UserAccount { Id = OwnerId, Role = UserRole.User });
    }

    private ChildReadingService CreateService(IPlanBenefitService benefits, IPlanUsageService usage, TimeProvider? clock = null,
        ISubscriptionService? subscriptions = null)
    {
        var eligibility = new Mock<IChildRoadmapEligibility>();
        eligibility.Setup(e => e.EvaluateAsync(It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChildRoadmapSkipReason?)null);
        return new ChildReadingService(_h.UnitOfWork.Object, eligibility.Object,
            new Mock<IChildRoadmapProgressRecorder>().Object, new Mock<IChildRewardService>().Object,
            planBenefits: benefits, planUsage: usage, eventHooks: _eventHooks.Object, clock: clock,
            subscriptions: subscriptions);
    }

    private void WeeklyLimit(int? limit) => _benefits
        .Setup(b => b.GetForUserAsync(OwnerId, It.IsAny<CancellationToken>()))
        .ReturnsAsync(new PlanBenefitsDto
        {
            MaxChildProfiles = 4, WeeklyNewLibraryStories = limit,
            NewLibraryStoriesPeriodStart = VietnamTime.StartOfWeekUtc(Now),
            NewLibraryStoriesResetsAt = VietnamTime.StartOfNextWeekUtc(Now)
        });

    private void NewThisWeek(int count)
    {
        _usage
            .Setup(u => u.CountNewLibraryStoriesInPeriodAsync(
                OwnerId, VietnamTime.StartOfWeekUtc(Now), VietnamTime.StartOfNextWeekUtc(Now), It.IsAny<CancellationToken>()))
            .ReturnsAsync(count);
    }

    private Task<ReadingSessionStartedDto> StartAsync(int storyId = LibraryStory) =>
        _sut.StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey, new StartReadingRequestDto { StoryId = storyId });

    private Task<ReadingSessionStartedDto> StartWithPlanAsync(int storyId = LibraryStory, TimeProvider? clock = null)
    {
        var service = CreateService(
            new PlanBenefitService(_plans, new PlanSettingsProvider(_plans), new ManualTimeProvider(Now)),
            new PlanUsageService(_h.UnitOfWork.Object), clock);
        return service.StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey, new StartReadingRequestDto { StoryId = storyId });
    }

    private void AddCycle(DateTime start, DateTime end, SubscriptionStatus status = SubscriptionStatus.Active,
        PlanType type = PlanType.Reading)
    {
        var id = _plans.Items<UserSubscription>().Count + 1;
        var plan = _plans.Seed(new SubscriptionPlan { Id = id, PlanType = type, MaxChildProfiles = 4 });
        _plans.Seed(new PaymentTransaction
        {
            Id = id, PlanId = plan.Id, PayerUserId = OwnerId,
            NewLibraryStoriesLimit = type == PlanType.Reading ? 24 : null
        });
        _plans.Seed(new UserSubscription
        {
            Id = id, UserId = OwnerId, PlanId = plan.Id, Plan = plan, PaymentId = id,
            StartAt = start, EndAt = end, Status = status
        });
    }

    private void AddFirstOpens(int count, DateTime startedAt, int firstStoryId = 1000)
    {
        for (var offset = 0; offset < count; offset++)
        {
            var storyId = firstStoryId + offset;
            if (storyId != LibraryStory)
                _h.AddLibraryStory(storyId, "Truyện đã mở");
            _h.Sessions.Add(new ReadingSession
            {
                Id = _h.Sessions.Count + 1, ChildProfileId = ReadingHarness.Child, StoryId = storyId,
                Status = SessionStatus.Completed, StartedAt = startedAt
            });
        }
    }

    [Fact]
    public async Task Start_LibraryExhausted_WithScheduledCycle_ActivatesAndOpens()
    {
        AddCycle(CycleStart, CycleEnd);
        AddCycle(CycleEnd, CycleEnd.AddMonths(1), SubscriptionStatus.Scheduled);
        AddFirstOpens(24, CycleStart);
        var (service, benefits, usage) = CreateServiceWithActivation();

        var opened = await service.StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey,
            new StartReadingRequestDto { StoryId = LibraryStory });

        Assert.False(opened.Resumed);
        Assert.Equal(new[] { SubscriptionStatus.Superseded, SubscriptionStatus.Active },
            _plans.Items<UserSubscription>().Select(cycle => cycle.Status));
        var currentBenefits = await benefits.GetForUserAsync(OwnerId);
        Assert.Equal(Now, currentBenefits.NewLibraryStoriesPeriodStart);
        Assert.Equal(1, await usage.CountLibraryUsageAsync(OwnerId, currentBenefits));
    }

    [Fact]
    public async Task Start_LibraryExhausted_WithoutScheduledCycle_StillBlocked()
    {
        AddCycle(CycleStart, CycleEnd);
        AddFirstOpens(24, CycleStart);
        var (service, _, _) = CreateServiceWithActivation();

        var error = await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey,
                new StartReadingRequestDto { StoryId = LibraryStory }));

        Assert.Equal(string.Format(ChildReadingService.CycleLibraryLimitMessageFormat, 24,
            VietnamTime.LocalDate(CycleEnd)), error.Message);
        Assert.Equal(24, _h.Sessions.Count);
    }

    [Fact]
    public async Task Start_LibraryNotExhausted_DoesNotActivate()
    {
        AddCycle(CycleStart, CycleEnd);
        AddCycle(CycleEnd, CycleEnd.AddMonths(1), SubscriptionStatus.Scheduled);
        AddFirstOpens(23, CycleStart);
        var (service, _, _) = CreateServiceWithActivation();

        await service.StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey,
            new StartReadingRequestDto { StoryId = LibraryStory });

        Assert.Equal(new[] { SubscriptionStatus.Active, SubscriptionStatus.Scheduled },
            _plans.Items<UserSubscription>().Select(cycle => cycle.Status));
        Assert.Empty(_plans.Calls);
        Assert.Equal(24, _h.Sessions.Count);
    }

    private (ChildReadingService Service, PlanBenefitService Benefits, PlanUsageService Usage) CreateServiceWithActivation()
    {
        var clock = new ManualTimeProvider(Now);
        var benefits = new PlanBenefitService(_plans, new PlanSettingsProvider(_plans), clock);
        var usage = new PlanUsageService(_h.UnitOfWork.Object);
        var subscriptions = new SubscriptionService(_plans, new TokenQuotaService(_plans),
            Mock.Of<INotificationService>(), NullLogger<SubscriptionService>.Instance, benefits, usage);
        return (CreateService(benefits, usage, clock, subscriptions), benefits, usage);
    }

    [Fact]
    public async Task StartReading_CycleLimit_TwentyFourthAllowed_TwentyFifthForbidden()
    {
        AddCycle(CycleStart, CycleEnd);
        AddFirstOpens(23, CycleStart);
        const int nextStory = 31;
        _h.AddLibraryStory(nextStory, "Truyện tiếp theo");
        _h.Versions.Add(new StoryVersion { Id = nextStory * 10, StoryId = nextStory, VersionNo = 1, IsCurrent = true });

        var opened = await StartWithPlanAsync();
        var session = Assert.Single(_h.Sessions, s => s.Id == opened.SessionId);
        session.StartedAt = Now;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartWithPlanAsync(nextStory));
        Assert.Equal(string.Format(ChildReadingService.CycleLibraryLimitMessageFormat, 24, VietnamTime.LocalDate(CycleEnd)), error.Message);
        Assert.Equal(24, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_CycleLimitReached_MessageUsesVietnamDateOfCycleEnd()
    {
        AddCycle(CycleStart, CycleEnd);
        AddFirstOpens(24, CycleStart);

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartWithPlanAsync());

        Assert.Contains("16/12/2026", error.Message);
    }

    [Fact]
    public async Task StartReading_CycleLimitReached_ReopenAlreadyOpenedStory_Allowed()
    {
        AddCycle(CycleStart, CycleEnd);
        AddFirstOpens(23, CycleStart);
        AddFirstOpens(1, CycleStart, LibraryStory);

        await StartWithPlanAsync();

        Assert.Equal(25, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_CycleLimitReached_EventExemptStory_Allowed()
    {
        AddCycle(CycleStart, CycleEnd);
        AddFirstOpens(24, CycleStart);
        _eventHooks.Setup(h => h.IsStoryExemptFromWeeklyLimitAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await StartWithPlanAsync();

        var waiver = Assert.Single(_h.Telemetry);
        Assert.Equal(result.SessionId, waiver.ReadingSessionId);
        Assert.Equal("{\"eventWeeklyLimitWaived\":true}", waiver.EventPayload);
    }

    [Fact]
    public async Task StartReading_NewCycleStarted_CountResets()
    {
        AddCycle(CycleStart.AddMonths(-1), CycleStart, SubscriptionStatus.Expired);
        AddFirstOpens(24, CycleStart.AddMinutes(-1));
        AddCycle(CycleStart, CycleEnd);

        await StartWithPlanAsync();

        Assert.Equal(25, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_UpgradedToCreativeAfterLimit_Allowed()
    {
        AddCycle(CycleStart, Now, SubscriptionStatus.Superseded);
        AddFirstOpens(24, CycleStart);
        AddCycle(Now, Now.AddMonths(1), type: PlanType.Creative);

        await StartWithPlanAsync();

        Assert.Equal(25, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_FreeOpens_EighthForbidden_WithWeekMessage()
    {
        AddCompletedLibrarySessions(7, VietnamTime.StartOfWeekUtc(Now));

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartOpensAsync());

        Assert.Equal("Đã dùng hết 7 lượt đọc thư viện trong tuần. Lượt đọc mới có lại vào thứ Hai.", error.Message);
    }

    [Fact]
    public async Task StartReading_Reads_SixtiethAllowed_SixtyFirstForbidden_WithCycleMessage()
    {
        AddReadsCycle();
        AddFirstOpens(59, CycleStart);
        AddNextLibraryStory();

        await StartReadsAsync();
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartReadsAsync(31));
        Assert.Equal("Đã dùng hết 60 lượt đọc thư viện trong chu kỳ. Lượt đọc mới có lại từ ngày 16/12/2026 nếu gia hạn gói.", error.Message);
        Assert.Equal(60, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_ReadsExhausted_StoryCountedToday_Allowed()
    {
        AddReadsCycle();
        AddFirstOpens(59, CycleStart);
        AddFirstOpens(1, Now.AddMinutes(-1), LibraryStory);

        await StartReadsAsync();

        Assert.Equal(61, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_ReadsExhausted_StoryReadYesterday_Forbidden()
    {
        AddReadsCycle();
        AddFirstOpens(59, CycleStart);
        AddFirstOpens(1, Now.AddDays(-1), LibraryStory);

        await Assert.ThrowsAsync<ForbiddenException>(() => StartReadsAsync());
        Assert.Equal(60, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_ReadsExhausted_ResumeOpenSessionNotCountedToday_Forbidden()
    {
        AddReadsCycle();
        AddFirstOpens(59, CycleStart);
        _h.Sessions.Add(new ReadingSession
        {
            Id = 60, ChildProfileId = ReadingHarness.Child, StoryId = LibraryStory,
            StoryVersionId = LibraryVersion, Status = SessionStatus.Reading, StartedAt = Now.AddDays(-1)
        });

        await Assert.ThrowsAsync<ForbiddenException>(() => StartReadsAsync());
        Assert.Equal(60, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_ReadsExhausted_EventExemptStory_AllowedAndNotCounted()
    {
        AddReadsCycle();
        AddFirstOpens(60, CycleStart);
        _eventHooks.Setup(h => h.IsStoryExemptFromWeeklyLimitAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var opened = await StartReadsAsync();

        Assert.Equal(opened.SessionId, Assert.Single(_h.Telemetry).ReadingSessionId);
        var usage = new PlanUsageService(_h.UnitOfWork.Object);
        Assert.Equal(60, await usage.CountLibraryReadsInPeriodAsync(OwnerId, CycleStart, CycleEnd));
        Assert.False(await usage.HasCountedLibraryReadTodayAsync(OwnerId, LibraryStory, Now));
    }

    [Fact]
    public async Task StartReading_LegacyNewStoriesCycle_RereadStillFree()
    {
        AddCycle(CycleStart, CycleEnd);
        AddFirstOpens(24, CycleStart);
        AddFirstOpens(1, CycleStart.AddMinutes(-1), LibraryStory);
        AddNextLibraryStory();

        await StartReadsAsync();
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartReadsAsync(31));
        Assert.Equal("Đã mở đủ 24 truyện thư viện mới trong chu kỳ. Truyện mới mở lại từ ngày 16/12/2026 nếu gia hạn gói.", error.Message);
    }

    [Fact]
    public async Task StartReading_CreativeReadsUnlimited_Allowed()
    {
        AddReadsCycle(PlanType.Creative);
        AddFirstOpens(60, CycleStart);

        await StartReadsAsync();

        Assert.Equal(61, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_OpensCycle_AllowsSixtiethButRejectsReopeningCompletedStory()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(59, Now);

        var sixtieth = await StartOpensAsync();
        Assert.False(sixtieth.Resumed);
        _h.Sessions.Single(session => session.Id == sixtieth.SessionId).Status = SessionStatus.Completed;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartOpensAsync());
        Assert.Equal(string.Format(ChildReadingService.CycleLibraryReadLimitMessageFormat, 60,
            VietnamTime.LocalDate(CycleEnd)), error.Message);
        Assert.Equal(60, _h.Sessions.Count);
        Assert.Equal(60, await new PlanUsageService(_h.UnitOfWork.Object)
            .CountLibraryOpensInPeriodAsync(OwnerId, CycleStart, CycleEnd));
    }

    [Fact]
    public async Task StartReading_OpensCycle_CompletedAndReopenedSameDay_CountsTwice()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(1, Now);

        Assert.False((await StartOpensAsync()).Resumed);
        Assert.Equal(2, await new PlanUsageService(_h.UnitOfWork.Object)
            .CountLibraryOpensInPeriodAsync(OwnerId, CycleStart, CycleEnd));
    }

    [Fact]
    public async Task StartReading_OpensCycle_StaleSessionFromTwoDaysAgo_BlockedAtLimit()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(59, Now.AddDays(-2));
        var opened = await StartWithPlanAsync(clock: new ManualTimeProvider(Now.AddDays(-2)));

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartOpensAsync());

        Assert.Equal(string.Format(ChildReadingService.CycleLibraryReadLimitMessageFormat, 60,
            VietnamTime.LocalDate(CycleEnd)), error.Message);
        var stale = Assert.Single(_h.Sessions, session => session.Id == opened.SessionId);
        Assert.Equal(SessionStatus.Abandoned, stale.Status);
        Assert.Null(stale.CompletedAt);
        Assert.Equal(60, _h.Sessions.Count);
        Assert.Equal(60, await new PlanUsageService(_h.UnitOfWork.Object)
            .CountLibraryOpensInPeriodAsync(OwnerId, CycleStart, CycleEnd));
    }

    [Fact]
    public async Task StartReading_OpensCycle_EventExemptionIsRecordedAndAllowsStartAtLimit()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(60, Now);
        _eventHooks.Setup(h => h.IsStoryExemptFromWeeklyLimitAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var opened = await StartOpensAsync();

        var waiver = Assert.Single(_h.Telemetry);
        Assert.Equal(opened.SessionId, waiver.ReadingSessionId);
        Assert.Equal("{\"eventWeeklyLimitWaived\":true}", waiver.EventPayload);
        Assert.Equal(60, await new PlanUsageService(_h.UnitOfWork.Object)
            .CountLibraryOpensInPeriodAsync(OwnerId, CycleStart, CycleEnd));
    }

    [Fact]
    public async Task StartReading_OpensCycle_SessionStopsBeingResumable_DoesNotBypassLimit()
    {
        _benefits.Setup(service => service.GetForUserAsync(OwnerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanBenefitsDto
            {
                LibraryLimitRule = PlanBenefitsDto.OpensRule,
                NewLibraryStoriesPeriod = PlanBenefitsDto.CyclePeriod,
                NewLibraryStoriesPeriodStart = CycleStart,
                NewLibraryStoriesResetsAt = CycleEnd,
                WeeklyNewLibraryStories = 60
            });
        // Mô phỏng phiên bị buộc thoát sau khi kiểm tra nhưng trước lúc lấy phiên để tiếp tục.
        _usage.Setup(usage => usage.HasOpenLibrarySessionAsync(
            ReadingHarness.Child, LibraryStory, LibraryVersion, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _usage.Setup(usage => usage.CountLibraryOpensInPeriodAsync(
            OwnerId, CycleStart, CycleEnd, It.IsAny<CancellationToken>())).ReturnsAsync(60);

        await Assert.ThrowsAsync<ForbiddenException>(() => StartAsync());
        Assert.Empty(_h.Sessions);
    }

    [Fact]
    public async Task StartReading_StaleSessionWithOpensRemaining_AbandonsAndChargesNewOpen()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(58, Now);
        var stale = AddOpenSession(Now.AddDays(-1));

        var opened = await StartOpensAsync();

        Assert.Equal(SessionStatus.Abandoned, stale.Status);
        Assert.Equal(Now, stale.UpdatedAt);
        Assert.Null(stale.CompletedAt);
        Assert.False(opened.Resumed);
        Assert.NotEqual(stale.Id, opened.SessionId);
        Assert.Equal(60, await new PlanUsageService(_h.UnitOfWork.Object)
            .CountLibraryOpensInPeriodAsync(OwnerId, CycleStart, CycleEnd));
    }

    [Fact]
    public async Task StartReading_StaleSessionAtOpensLimit_AbandonsAndRejectsNewOpen()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(59, Now);
        var stale = AddOpenSession(Now.AddDays(-1));

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartOpensAsync());

        Assert.Equal(string.Format(ChildReadingService.CycleLibraryReadLimitMessageFormat, 60,
            VietnamTime.LocalDate(CycleEnd)), error.Message);
        Assert.Equal(SessionStatus.Abandoned, stale.Status);
        Assert.Equal(Now, stale.UpdatedAt);
        Assert.Null(stale.CompletedAt);
        Assert.Equal(60, _h.Sessions.Count);
        _h.UnitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartReading_TodaysSessionAtOpensLimit_Resumes()
    {
        AddOpensCycle();
        AddCompletedLibrarySessions(59, Now);
        var today = AddOpenSession(VietnamTime.StartOfDayUtc(Now));

        var opened = await StartOpensAsync();

        Assert.True(opened.Resumed);
        Assert.Equal(today.Id, opened.SessionId);
        Assert.Equal(60, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_UnlimitedPlan_AbandonsStaleSessionAndKeepsProgress()
    {
        AddReadsCycle(PlanType.Creative);
        var stale = AddOpenSession(Now.AddDays(-1));
        _h.Progress.Add(new ReadingProgress
        {
            Id = 1, ChildProfileId = ReadingHarness.Child, StoryId = LibraryStory, LastPageRead = 3
        });

        var opened = await StartOpensAsync();

        Assert.Equal(SessionStatus.Abandoned, stale.Status);
        Assert.False(opened.Resumed);
        Assert.NotEqual(stale.Id, opened.SessionId);
        Assert.Equal(3, opened.LastPage);
        Assert.Equal(2, _h.Sessions.Count);
    }

    [Fact]
    public async Task StartReading_OnlyAbandonsStaleOpenSessionsForMatchingTarget()
    {
        AddOpensCycle();
        var first = AddOpenSession(Now.AddDays(-2));
        var second = AddOpenSession(Now.AddDays(-1));
        var otherStory = AddOpenSession(Now.AddDays(-1));
        otherStory.StoryId = 31;
        var otherChild = AddOpenSession(Now.AddDays(-1));
        otherChild.ChildProfileId = ReadingHarness.OtherChild;
        var otherVersion = AddOpenSession(Now.AddDays(-1));
        otherVersion.StoryVersionId = LibraryVersion + 1;
        var otherConfirmation = AddOpenSession(Now.AddDays(-1));
        otherConfirmation.FamilyConfirmationId = 1;
        var interrupted = AddOpenSession(Now.AddDays(-1));
        interrupted.ForceExitRequestedAt = Now;
        var deleted = AddOpenSession(Now.AddDays(-1));
        deleted.IsDeleted = true;

        await StartOpensAsync();

        Assert.Equal(SessionStatus.Abandoned, first.Status);
        Assert.Equal(SessionStatus.Abandoned, second.Status);
        Assert.All(new[] { otherStory, otherChild, otherVersion, otherConfirmation, interrupted, deleted },
            session => Assert.Equal(SessionStatus.Reading, session.Status));
    }

    private ReadingSession AddOpenSession(DateTime startedAt)
    {
        var session = new ReadingSession
        {
            Id = _h.Sessions.Count + 1, ChildProfileId = ReadingHarness.Child, StoryId = LibraryStory,
            StoryVersionId = LibraryVersion, Status = SessionStatus.Reading, StartedAt = startedAt
        };
        _h.Sessions.Add(session);
        return session;
    }

    private void AddOpensCycle()
    {
        AddCycle(CycleStart, CycleEnd);
        var payment = _plans.Items<PaymentTransaction>().Single();
        payment.LibraryLimitRule = LibraryLimitRule.Opens;
        payment.NewLibraryStoriesLimit = 60;
    }

    private void AddCompletedLibrarySessions(int count, DateTime startedAt)
    {
        for (var index = 0; index < count; index++)
        {
            _h.Sessions.Add(new ReadingSession
            {
                Id = index + 1, ChildProfileId = ReadingHarness.Child, StoryId = LibraryStory,
                StoryVersionId = LibraryVersion, Status = SessionStatus.Completed, StartedAt = startedAt
            });
        }
    }

    private Task<ReadingSessionStartedDto> StartOpensAsync() =>
        StartWithPlanAsync(clock: new ManualTimeProvider(Now));

    private void AddReadsCycle(PlanType type = PlanType.Reading)
    {
        AddCycle(CycleStart, CycleEnd, type: type);
        var payment = _plans.Items<PaymentTransaction>().Single();
        payment.LibraryLimitRule = LibraryLimitRule.Reads;
        payment.NewLibraryStoriesLimit = type == PlanType.Reading ? 60 : null;
    }

    private void AddNextLibraryStory()
    {
        _h.AddLibraryStory(31, "Truyện tiếp theo");
        _h.Versions.Add(new StoryVersion { Id = 310, StoryId = 31, VersionNo = 1, IsCurrent = true });
    }

    private Task<ReadingSessionStartedDto> StartReadsAsync(int storyId = LibraryStory) =>
        StartWithPlanAsync(storyId, new ManualTimeProvider(Now));

    [Fact]
    public async Task StartAsync_FreeFourthNewLibraryStoryInWeek_ThrowsForbidden()
    {
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => StartAsync());

        Assert.Contains("3 truyện", error.Message);
        Assert.Contains("thứ Hai", error.Message);
        Assert.Empty(_h.Sessions);
    }

    [Fact]
    public async Task StartAsync_ThirdNewLibraryStory_Allowed()
    {
        NewThisWeek(2);

        await StartAsync();

        Assert.Single(_h.Sessions);
    }

    [Fact]
    public async Task StartAsync_ReopeningAStoryAnotherChildOpened_IsNotCounted()
    {
        _usage.Setup(u => u.HasOpenedLibraryStoryAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await StartAsync();

        Assert.Single(_h.Sessions);
    }

    [Fact]
    public async Task StartAsync_ParentStory_NotLimited()
    {
        await StartAsync(ReadingHarness.Story);

        Assert.Single(_h.Sessions);
    }

    [Fact]
    public async Task StartAsync_ResumingOpenSession_Allowed()
    {
        _h.Sessions.Add(new ReadingSession
        {
            Id = 1, ChildProfileId = ReadingHarness.Child, StoryId = LibraryStory, StoryVersionId = LibraryVersion,
            Status = SessionStatus.Reading, StartedAt = DateTime.UtcNow.AddMinutes(-5)
        });
        _usage.Setup(u => u.HasOpenedLibraryStoryAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await StartAsync();

        Assert.True(result.Resumed);
    }

    [Fact]
    public async Task StartAsync_PaidPlan_Unlimited()
    {
        WeeklyLimit(null);
        NewThisWeek(50);

        await StartAsync();

        Assert.Single(_h.Sessions);
    }

    [Fact]
    public async Task StartAsync_LibraryStory_LocksTheAccountBeforeCounting()
    {
        NewThisWeek(0);

        await StartAsync();

        _h.UnitOfWork.Verify(u => u.AcquireTransactionLockAsync(-(1_000_000_000 + OwnerId), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartReading_EventExemptionIsRecordedOnSessionStart()
    {
        _eventHooks
            .Setup(h => h.IsStoryExemptFromWeeklyLimitAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await StartAsync();

        var log = Assert.Single(_h.Telemetry);
        Assert.Equal(result.SessionId, log.ReadingSessionId);
        Assert.Equal("{\"eventWeeklyLimitWaived\":true}", log.EventPayload);
        _usage.Verify(u => u.CountNewLibraryStoriesInPeriodAsync(
            OwnerId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartReading_UnlimitedPlan_DoesNotRecordEventWaiver()
    {
        WeeklyLimit(null);
        _eventHooks
            .Setup(h => h.IsStoryExemptFromWeeklyLimitAsync(OwnerId, LibraryStory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await StartAsync();

        Assert.DoesNotContain(_h.Telemetry, t => t.EventPayload != null && t.EventPayload.Contains("eventWeeklyLimitWaived"));
    }
}
