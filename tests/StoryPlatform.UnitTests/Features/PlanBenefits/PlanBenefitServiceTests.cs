using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ReadingSessions;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.PlanBenefits;

public sealed class PlanBenefitServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 3, 0, 0, DateTimeKind.Utc);
    private readonly InMemoryUnitOfWork _uow = new();
    private readonly PlanBenefitService _service;

    [Fact]
    public async Task GetForUser_CycleFromReadsTransaction_RuleReads()
    {
        GivenReadingCycle(Now.AddDays(-1), Now.AddDays(29), 60);
        _uow.Items<PaymentTransaction>().Single().LibraryLimitRule = LibraryLimitRule.Reads;
        Assert.Equal("Reads", (await _service.GetForUserAsync(10)).LibraryLimitRule);
    }

    [Fact]
    public async Task GetForUser_CycleFromLegacyTransaction_RuleNewStories()
    {
        GivenReadingCycle(Now.AddDays(-1), Now.AddDays(29), 24);
        Assert.Equal("NewStories", (await _service.GetForUserAsync(10)).LibraryLimitRule);
    }

    [Fact]
    public async Task GetForUser_Free_RuleOpens() =>
        Assert.Equal("Opens", (await _service.GetForUserAsync(10)).LibraryLimitRule);

    [Fact]
    public async Task GetForUser_Creator_RuleOpens() =>
        Assert.Equal("Opens", (await _service.GetForUserAsync(20)).LibraryLimitRule);

    [Fact]
    public async Task GetForUser_CycleFromOpensTransaction_RuleOpens()
    {
        GivenReadingCycle(Now.AddDays(-1), Now.AddDays(29), 60);
        _uow.Items<PaymentTransaction>().Single().LibraryLimitRule = LibraryLimitRule.Opens;
        Assert.Equal("Opens", (await _service.GetForUserAsync(10)).LibraryLimitRule);
    }

    public PlanBenefitServiceTests()
    {
        _service = new PlanBenefitService(_uow, new PlanSettingsProvider(_uow), new ManualTimeProvider(Now));
        _uow.Seed(new UserAccount { Id = 10, Role = UserRole.User });
        _uow.Seed(new UserAccount { Id = 20, Role = UserRole.ContentCreator });
    }

    internal static SubscriptionPlan CreativePlan() => new()
    {
        Id = 3, Name = "Gói Sáng tạo", PlanType = PlanType.Creative, PriceVnd = 99000, AiCredits = 4,
        MaxChildProfiles = 4, CanCopyRoadmapTemplates = true, ReadAloudPerMonth = 60, WritingAssistPerDay = 20
    };

    private SubscriptionPlan GivenCycle(SubscriptionStatus status, DateTime startAt, DateTime endAt)
    {
        var plan = _uow.Items<SubscriptionPlan>().FirstOrDefault() ?? _uow.Seed(CreativePlan());
        _uow.Seed(new UserSubscription { Id = _uow.Items<UserSubscription>().Count + 1, UserId = 10, PlanId = plan.Id, Plan = plan, Status = status, StartAt = startAt, EndAt = endAt });
        return plan;
    }

    private UserSubscription GivenReadingCycle(DateTime startAt, DateTime endAt, int? snapshotLimit,
        int currentPlanLimit = 24, SubscriptionStatus status = SubscriptionStatus.Active)
    {
        var plan = _uow.Items<SubscriptionPlan>().SingleOrDefault() ?? _uow.Seed(new SubscriptionPlan
        {
            Id = 2, Name = "Gói Đọc", PlanType = PlanType.Reading, WeeklyNewLibraryStories = currentPlanLimit
        });
        var id = _uow.Items<UserSubscription>().Count + 1;
        _uow.Seed(new PaymentTransaction { Id = id, PlanId = plan.Id, PayerUserId = 10, NewLibraryStoriesLimit = snapshotLimit });
        return _uow.Seed(new UserSubscription
        {
            Id = id, UserId = 10, PlanId = plan.Id, Plan = plan, PaymentId = id,
            Status = status, StartAt = startAt, EndAt = endAt
        });
    }

    [Fact]
    public async Task GetForUser_ActiveReadingCycle_UsesTransactionLimitAndCycleWindow()
    {
        var cycle = GivenReadingCycle(Now.AddDays(-3), Now.AddDays(27), 24, currentPlanLimit: 30);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal(24, benefits.WeeklyNewLibraryStories);
        Assert.Equal("Cycle", benefits.NewLibraryStoriesPeriod);
        Assert.Equal(cycle.StartAt, benefits.NewLibraryStoriesPeriodStart);
        Assert.Equal(cycle.EndAt, benefits.NewLibraryStoriesResetsAt);
    }

    [Fact]
    public async Task GetForUser_CycleFromLegacyTransaction_IsUnlimitedEvenIfPlanNowLimited()
    {
        GivenReadingCycle(Now.AddDays(-3), Now.AddDays(27), null);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Null(benefits.WeeklyNewLibraryStories);
        Assert.Equal("Cycle", benefits.NewLibraryStoriesPeriod);
    }

    [Fact]
    public async Task GetForUser_ScheduledCycleStarted_UsesItsOwnTransactionLimit()
    {
        GivenReadingCycle(Now.AddMonths(-1), Now, 24, status: SubscriptionStatus.Expired);
        GivenReadingCycle(Now, Now.AddMonths(1), null);

        Assert.Null((await _service.GetForUserAsync(10)).WeeklyNewLibraryStories);
    }

    [Fact]
    public async Task GetForUser_Free_ReturnsWeekWindow()
    {
        var benefits = await _service.GetForUserAsync(10);

        AssertWeekWindow(benefits);
        Assert.Equal(new PlanSettings().FreeWeeklyNewLibraryStories, benefits.WeeklyNewLibraryStories);
    }

    [Fact]
    public async Task GetForUser_Creator_ReturnsWeekWindow()
    {
        AssertWeekWindow(await _service.GetForUserAsync(20));
    }

    [Fact]
    public async Task GetForUser_OverrideRaisesCycleLimit()
    {
        GivenReadingCycle(Now.AddDays(-3), Now.AddDays(27), 24);
        _uow.Items<UserAccount>().Single(user => user.Id == 10).WeeklyNewLibraryStoriesOverride = 40;

        Assert.Equal(40, (await _service.GetForUserAsync(10)).WeeklyNewLibraryStories);
    }

    private static void AssertWeekWindow(PlanBenefitsDto benefits)
    {
        Assert.Equal("Week", benefits.NewLibraryStoriesPeriod);
        Assert.Equal(VietnamTime.StartOfWeekUtc(Now), benefits.NewLibraryStoriesPeriodStart);
        Assert.Equal(VietnamTime.StartOfNextWeekUtc(Now), benefits.NewLibraryStoriesResetsAt);
    }

    [Fact]
    public async Task GetForUser_ActiveCreativeCycle_ReturnsPlanBenefits()
    {
        GivenCycle(SubscriptionStatus.Active, Now.AddDays(-3), Now.AddDays(27));

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal(("Gói Sáng tạo", (int?)3, 4, (int?)null, true, (int?)60, 20),
            (benefits.Tier, benefits.PlanId, benefits.MaxChildProfiles, benefits.WeeklyNewLibraryStories,
                benefits.CanCopyRoadmapTemplates, benefits.ReadAloudPerMonth, benefits.WritingAssistPerDay));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Expired)]
    [InlineData(SubscriptionStatus.Superseded)]
    [InlineData(SubscriptionStatus.Scheduled)]
    public async Task GetForUser_NoActiveCycle_ReturnsFreeSettings(SubscriptionStatus status)
    {
        GivenCycle(status, Now.AddDays(-3), Now.AddDays(27));

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((PlanBenefitsDto.FreeTier, (int?)null, 1, (int?)7, false, (int?)5, 5),
            (benefits.Tier, benefits.PlanId, benefits.MaxChildProfiles, benefits.WeeklyNewLibraryStories,
                benefits.CanCopyRoadmapTemplates, benefits.ReadAloudPerMonth, benefits.WritingAssistPerDay));
    }

    [Fact]
    public async Task GetForUser_ActiveCycleAlreadyEnded_ReturnsFree()
    {
        GivenCycle(SubscriptionStatus.Active, Now.AddDays(-31), Now.AddMinutes(-1));

        Assert.Equal(PlanBenefitsDto.FreeTier, (await _service.GetForUserAsync(10)).Tier);
    }

    [Fact]
    public async Task GetForUser_Creator_ReturnsCreatorWritingLimit()
    {
        var benefits = await _service.GetForUserAsync(20);

        Assert.Equal((PlanBenefitsDto.CreatorTier, 20), (benefits.Tier, benefits.WritingAssistPerDay));
    }

    [Fact]
    public async Task GetForUser_Creator_KeepsFreeReadingBenefits_SoOwnChildrenAreNotViewOnly()
    {
        var benefits = await _service.GetForUserAsync(20);

        Assert.Equal((1, (int?)7, false), (benefits.MaxChildProfiles, benefits.WeeklyNewLibraryStories, benefits.CanCopyRoadmapTemplates));
    }

    [Fact]
    public async Task GetForUser_UsesCurrentPlanRow_AfterAdminEdit()
    {
        var plan = GivenCycle(SubscriptionStatus.Active, Now.AddDays(-3), Now.AddDays(27));
        plan.MaxChildProfiles = 2;

        Assert.Equal(2, (await _service.GetForUserAsync(10)).MaxChildProfiles);
    }

    [Fact]
    public async Task GetForUser_ReadingOverride_RaisesOnlyTheTargetAccountLimit()
    {
        _uow.Items<UserAccount>().Single(user => user.Id == 10).WeeklyNewLibraryStoriesOverride = 99;
        _uow.Seed(new UserAccount { Id = 11, Role = UserRole.User });

        Assert.Equal(99, (await _service.GetForUserAsync(10)).WeeklyNewLibraryStories);
        Assert.Equal(7, (await _service.GetForUserAsync(11)).WeeklyNewLibraryStories);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(120)]
    public async Task GetForUser_ReadingOverride_PreservesMoreGenerousPaidLimits(int? planLimit)
    {
        _uow.Items<UserAccount>().Single(user => user.Id == 10).WeeklyNewLibraryStoriesOverride = 99;
        GivenReadingCycle(Now.AddDays(-3), Now.AddDays(27), planLimit);

        Assert.Equal(planLimit, (await _service.GetForUserAsync(10)).WeeklyNewLibraryStories);
    }

    [Fact]
    public async Task GetForUser_FreeUsesConfiguredSettings()
    {
        _uow.Seed(new PlanSettings { Id = PlanSettings.SingletonId, FreeMaxChildProfiles = 2, FreeWeeklyNewLibraryStories = null });

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((2, (int?)null), (benefits.MaxChildProfiles, benefits.WeeklyNewLibraryStories));
    }

    // ---------- Chốt quyền lợi theo giao dịch và cộng Gói bổ sung (spec 2026-12-12, mục 5.6) ----------

    private (UserSubscription Cycle, PaymentTransaction Payment) GivenSnapshottedCreativeCycle(
        int maxChildProfiles = 4, int? readAloud = 60, int writingAssist = 20, int? libraryLimit = 60)
    {
        var plan = _uow.Seed(CreativePlan());
        var payment = _uow.Seed(new PaymentTransaction
        {
            Id = 50, PlanId = plan.Id, PayerUserId = 10, NewLibraryStoriesLimit = libraryLimit, LibraryLimitRule = LibraryLimitRule.Opens,
            BenefitsSnapshotted = true, MaxChildProfiles = maxChildProfiles, CanCopyRoadmapTemplates = true,
            ReadAloudPerMonth = readAloud, WritingAssistPerDay = writingAssist
        });
        var cycle = _uow.Seed(new UserSubscription
        {
            Id = 7, UserId = 10, PlanId = plan.Id, Plan = plan, PaymentId = payment.Id,
            Status = SubscriptionStatus.Active, StartAt = Now.AddDays(-3), EndAt = Now.AddDays(27)
        });
        return (cycle, payment);
    }

    private UserAddOn GivenAddOn(int? subscriptionId, int childProfiles = 0, int libraryStories = 0, int writingAssist = 0,
        DateTime? startAt = null, DateTime? expiresAt = null, int userId = 10) => _uow.Seed(new UserAddOn
    {
        UserId = userId, PaymentId = 900 + _uow.Items<UserAddOn>().Count, SubscriptionId = subscriptionId,
        ChildProfiles = childProfiles, LibraryStories = libraryStories, WritingAssistPerDay = writingAssist,
        StartAt = startAt ?? Now.AddDays(-1), ExpiresAt = expiresAt ?? Now.AddDays(27)
    });

    [Fact]
    public async Task GetForUser_PlanEditedAfterPurchase_UsesSnapshot()
    {
        GivenSnapshottedCreativeCycle(maxChildProfiles: 4);
        var plan = _uow.Items<SubscriptionPlan>().Single();
        (plan.MaxChildProfiles, plan.WritingAssistPerDay, plan.CanCopyRoadmapTemplates, plan.ReadAloudPerMonth) = (2, 1, false, 5);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((4, 20, true, (int?)60),
            (benefits.MaxChildProfiles, benefits.WritingAssistPerDay, benefits.CanCopyRoadmapTemplates, benefits.ReadAloudPerMonth));
    }

    [Fact]
    public async Task GetForUser_LegacyTransaction_ReadsPlan()
    {
        var (_, payment) = GivenSnapshottedCreativeCycle(maxChildProfiles: 9);
        payment.BenefitsSnapshotted = false;

        Assert.Equal(4, (await _service.GetForUserAsync(10)).MaxChildProfiles);
    }

    [Fact]
    public async Task GetForUser_SnapshotReadAloudNull_StaysUnlimited()
    {
        GivenSnapshottedCreativeCycle(readAloud: null);
        _uow.Items<SubscriptionPlan>().Single().ReadAloudPerMonth = 10;

        Assert.Null((await _service.GetForUserAsync(10)).ReadAloudPerMonth);
    }

    [Fact]
    public async Task GetForUser_TwoActiveAddOns_SumsChildProfiles()
    {
        var (cycle, _) = GivenSnapshottedCreativeCycle(maxChildProfiles: 4);
        GivenAddOn(cycle.Id, childProfiles: 1);
        GivenAddOn(cycle.Id, childProfiles: 1);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((6, 2), (benefits.MaxChildProfiles, benefits.AddOnChildProfiles));
    }

    [Fact]
    public async Task GetForUser_ExpiredOrFutureOrOtherUserAddOn_Ignored()
    {
        var (cycle, _) = GivenSnapshottedCreativeCycle(maxChildProfiles: 4);
        GivenAddOn(cycle.Id, childProfiles: 1, startAt: Now.AddDays(-40), expiresAt: Now);
        GivenAddOn(cycle.Id, childProfiles: 1, startAt: Now.AddMinutes(1));
        GivenAddOn(cycle.Id, childProfiles: 1, userId: 11);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((4, 0), (benefits.MaxChildProfiles, benefits.AddOnChildProfiles));
    }

    [Fact]
    public async Task GetForUser_AddOnLibrary_AddsToCycleLimit()
    {
        var (cycle, _) = GivenSnapshottedCreativeCycle(libraryLimit: 60);
        GivenAddOn(cycle.Id, libraryStories: 20);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal(((int?)80, 20), (benefits.WeeklyNewLibraryStories, benefits.AddOnLibraryStories));
    }

    [Fact]
    public async Task GetForUser_AddOnLibraryOtherCycle_NotAdded()
    {
        GivenSnapshottedCreativeCycle(libraryLimit: 60);
        GivenAddOn(subscriptionId: 99, libraryStories: 20, childProfiles: 1);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal(((int?)60, 0, 5), (benefits.WeeklyNewLibraryStories, benefits.AddOnLibraryStories, benefits.MaxChildProfiles));
    }

    [Fact]
    public async Task GetForUser_AddOnLibraryUnlimitedBase_StaysNull()
    {
        var (cycle, _) = GivenSnapshottedCreativeCycle(libraryLimit: null);
        GivenAddOn(cycle.Id, libraryStories: 20);

        Assert.Null((await _service.GetForUserAsync(10)).WeeklyNewLibraryStories);
    }

    [Fact]
    public async Task GetForUser_AddOnWritingAssist_Adds()
    {
        var (cycle, _) = GivenSnapshottedCreativeCycle(writingAssist: 5);
        GivenAddOn(cycle.Id, writingAssist: 5);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((10, 5), (benefits.WritingAssistPerDay, benefits.AddOnWritingAssistPerDay));
    }

    [Fact]
    public async Task GetForUser_FreeTierWithAddOnNoCycle_AddsChildNotLibrary()
    {
        GivenAddOn(subscriptionId: null, childProfiles: 1, libraryStories: 20, writingAssist: 2);

        var benefits = await _service.GetForUserAsync(10);

        Assert.Equal((PlanBenefitsDto.FreeTier, 2, (int?)7, 7),
            (benefits.Tier, benefits.MaxChildProfiles, benefits.WeeklyNewLibraryStories, benefits.WritingAssistPerDay));
    }

    [Fact]
    public async Task GetForUser_Creator_IgnoresAddOns()
    {
        GivenAddOn(subscriptionId: null, childProfiles: 3, writingAssist: 5, userId: 20);

        var benefits = await _service.GetForUserAsync(20);

        Assert.Equal((1, 20, 0), (benefits.MaxChildProfiles, benefits.WritingAssistPerDay, benefits.AddOnChildProfiles));
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(70, 80)]
    public async Task GetForUser_OverrideAppliedAfterAddOn(int overrideLimit, int expected)
    {
        var (cycle, _) = GivenSnapshottedCreativeCycle(libraryLimit: 60);
        GivenAddOn(cycle.Id, libraryStories: 20);
        _uow.Items<UserAccount>().Single(user => user.Id == 10).WeeklyNewLibraryStoriesOverride = overrideLimit;

        Assert.Equal(expected, (await _service.GetForUserAsync(10)).WeeklyNewLibraryStories);
    }
}
