using System.Text.Json;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.CreatorStatistics;

public class CreatorStatisticsServiceTests
{
    [Fact]
    public void CreatorRevenueStatisticsDto_DoesNotExposeCreatorFundOrTotalValidReads()
    {
        var type = typeof(CreatorRevenueStatisticsDto);
        Assert.Null(type.GetProperty("CreatorFundVnd"));
        Assert.Null(type.GetProperty("TotalValidReadsAllCreators"));
        Assert.NotNull(type.GetProperty("ClosedEarningsVnd"));
        Assert.NotNull(type.GetProperty("UnclosedEstimatedEarningsVnd"));
        Assert.NotNull(type.GetProperty("ClosedThrough"));
    }

    [Fact]
    public void RevenueStory_ArchivedReason_SerializesAsEnumName()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var withReason = JsonSerializer.SerializeToElement(
            new CreatorStoryRevenueDto { ArchivedReason = ArchivedReason.Inappropriate }, options);
        var withoutReason = JsonSerializer.SerializeToElement(
            new CreatorStoryRevenueDto { ArchivedReason = null }, options);

        Assert.Equal("Inappropriate", withReason.GetProperty("archivedReason").GetString());
        Assert.Equal(JsonValueKind.Null, withoutReason.GetProperty("archivedReason").ValueKind);
    }

    private const int CreatorId = 50;
    private const int OtherCreatorId = 51;
    private const int PaidParentId = 1;
    private const int FreeParentId = 2;
    private const int PaidChildId = 10;
    private const int SecondPaidChildId = 11;
    private const int FreeChildId = 20;
    private const int CreatorsOwnChildId = 30;
    private const int StoryId = 100;
    private const int SecondStoryId = 101;
    private const int OtherCreatorStoryId = 200;

    // Nhãn ngày Việt Nam của kỳ, gồm cả ngày kết thúc.
    private static readonly DateTime PeriodStart = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime PeriodEnd = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime BeforePeriod = PeriodStart.AddDays(-40);
    // 02:00 UTC = 09:00 giờ Việt Nam.
    private static readonly DateTime Morning = new(2026, 11, 15, 2, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _store = new();
    private readonly CreatorStatisticsService _sut;
    private int _nextSessionId = 1;
    private int _nextPaymentId = 1;
    private int _nextSceneId = 1;
    private int _nextTelemetryId = 1;

    public CreatorStatisticsServiceTests()
    {
        _store.Seed(new UserAccount { Id = CreatorId, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        _store.Seed(new UserAccount { Id = OtherCreatorId, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        _store.Seed(new UserAccount { Id = PaidParentId, Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new UserAccount { Id = FreeParentId, Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new SubscriptionPlan { Id = 2, Name = "Gói Đọc", PlanType = PlanType.Reading, PriceVnd = 49000 });
        _store.Seed(new SubscriptionPlan { Id = 3, Name = "Gói Sáng tạo", PlanType = PlanType.Creative, PriceVnd = 99000, AiCredits = 4 });

        Child(PaidChildId, PaidParentId);
        Child(SecondPaidChildId, PaidParentId);
        Child(FreeChildId, FreeParentId);
        Child(CreatorsOwnChildId, CreatorId);
        // Phụ huynh 1 có gói trả phí phủ hết kỳ; cả Creator cũng có gói (để loại trừ "con của Creator" không do thiếu gói).
        Subscription(PaidParentId, BeforePeriod, PeriodEnd.AddDays(30));
        Subscription(CreatorId, BeforePeriod, PeriodEnd.AddDays(30));

        PublishedStory(StoryId, CreatorId, "Chú ếch nhỏ");
        PublishedStory(SecondStoryId, CreatorId, "Đầm sen");
        PublishedStory(OtherCreatorStoryId, OtherCreatorId, "Truyện của người khác");

        _sut = new CreatorStatisticsService(_store, new RevenueStatisticsService(_store));
    }

    private void Child(int id, int ownerUserId) =>
        _store.Seed(new ChildProfile { Id = id, OwnerUserId = ownerUserId, Status = ChildProfileStatus.Active, CreatedAt = BeforePeriod });

    private void Subscription(int userId, DateTime startAt, DateTime endAt) => _store.Seed(new UserSubscription
    {
        UserId = userId, PlanId = 2, Status = SubscriptionStatus.Active, StartAt = startAt, EndAt = endAt, PaymentId = 9000 + _nextPaymentId++
    });

    private Story PublishedStory(int id, int authorUserId, string title, int pageCount = 3)
    {
        var story = _store.Seed(new Story
        {
            Id = id, AuthorUserId = authorUserId, Title = title, Scope = StoryScope.Creator, Status = StoryStatus.Ready,
            IsPublished = true, PublishedAt = BeforePeriod, CreatedAt = BeforePeriod
        });
        SeedStoryVersion(id, pageCount);
        return story;
    }

    private StoryVersion SeedStoryVersion(int storyId, int pageCount)
    {
        var version = _store.Seed(new StoryVersion { Id = storyId, StoryId = storyId, VersionNo = 1, IsCurrent = true });
        for (var index = 0; index < pageCount; index++)
        {
            _store.Seed(new StoryScene { Id = _nextSceneId++, StoryVersionId = version.Id, SceneIndex = index });
        }
        return version;
    }

    private Story StoryOf(int id) => _store.Items<Story>().Single(story => story.Id == id);

    /// <summary>Phiên Completed đã đọc hết truyện ba trang, trừ khi chỉ định khác.</summary>
    private ReadingSession Completed(int storyId, int childId, DateTime completedAt, int seconds = 180, int[]? viewedPages = null)
    {
        var version = _store.Items<StoryVersion>().SingleOrDefault(version => version.StoryId == storyId)
            ?? SeedStoryVersion(storyId, pageCount: 3);
        var session = _store.Seed(new ReadingSession
        {
            Id = _nextSessionId++, StoryId = storyId, StoryVersionId = version.Id, ChildProfileId = childId,
            Status = SessionStatus.Completed, StartedAt = completedAt.AddSeconds(-seconds), CompletedAt = completedAt,
            TimeSpentSeconds = seconds
        });
        foreach (var page in viewedPages ?? [2, 3])
        {
            SeedPageViewed(session, $$"""{"page":{{page}}}""");
        }
        return session;
    }

    private void SeedPageViewed(ReadingSession session, string payload) =>
        _store.Seed(new TelemetryLog
        {
            Id = _nextTelemetryId++, ReadingSessionId = session.Id, EventType = TelemetryEventType.PageViewed,
            EventPayload = payload, OccurredAt = session.CompletedAt!.Value
        });

    private ReadingSession Opened(int storyId, int childId, DateTime startedAt, SessionStatus status = SessionStatus.Abandoned) =>
        _store.Seed(new ReadingSession
        {
            Id = _nextSessionId++, StoryId = storyId, ChildProfileId = childId, Status = status, StartedAt = startedAt
        });

    private PaymentTransaction PaidRevenue(int planId, int amount, DateTime paidAt, bool addCycleInReportPeriod = true)
    {
        var payment = _store.Seed(new PaymentTransaction
        {
            Id = _nextPaymentId++, PlanId = planId, PayerUserId = PaidParentId, TransactionCode = $"SEPAYCRS{_nextPaymentId:D7}",
            Amount = amount, Status = PaymentStatus.Paid, PaidAt = paidAt, CreatedAt = paidAt, ExpiresAt = paidAt.AddMinutes(15)
        });
        if (addCycleInReportPeriod && paidAt >= PeriodStart && paidAt < PeriodEnd.AddDays(1))
            _store.Seed(new UserSubscription
            {
                UserId = PaidParentId, PlanId = planId, PaymentId = payment.Id, Status = SubscriptionStatus.Active,
                StartAt = PeriodStart, EndAt = PeriodEnd.AddDays(1)
            });
        return payment;
    }

    private async Task<int> ValidReadsAsync(int storyId = StoryId) =>
        (await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, storyId)).Stories.Single().ValidReads;

    [Fact]
    public async Task GetReading_MissingPeriod_ThrowsBadRequestInsteadOfOutOfRange()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.GetReadingAsync(CreatorId, default, default, null));

        Assert.Equal(
            "Vui lòng chọn ngày bắt đầu và ngày kết thúc hợp lệ cho kỳ báo cáo (từ năm 2000 đến năm 2100).",
            error.Message);
    }

    // ---------- Lượt đọc hợp lệ ----------

    [Fact]
    public async Task ValidRead_RepeatReadsOfSameStorySameDay_CountUpToDefaultThree()
    {
        for (var index = 0; index < 5; index++)
        {
            Completed(StoryId, PaidChildId, Morning.AddMinutes(index));
        }

        Assert.Equal(3, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_RepeatLimitPerStory_FollowsAdminSetting()
    {
        var sut = WithValidReadLimits(perStory: 5);
        for (var index = 0; index < 5; index++)
        {
            Completed(StoryId, PaidChildId, Morning.AddMinutes(index));
        }

        var result = await sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);

        Assert.Equal(5, result.ValidReads);
    }

    [Fact]
    public async Task ValidRead_PerChildDailyLimit_FollowsAdminSetting()
    {
        var sut = WithValidReadLimits(perChild: 2);
        const int thirdStoryId = 102;
        PublishedStory(thirdStoryId, CreatorId, "Truyện thứ ba");
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, PaidChildId, Morning.AddMinutes(5));
        Completed(thirdStoryId, PaidChildId, Morning.AddMinutes(10));

        var result = await sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(2, result.ValidReads);
    }

    [Fact]
    public async Task ValidRead_PerFamilyMonthlyLimit_FollowsAdminSetting()
    {
        var sut = WithValidReadLimits(perFamily: 5);
        for (var day = 0; day < 8; day++)
        {
            Completed(StoryId, PaidChildId, Morning.AddDays(day));
        }

        var result = await sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);

        Assert.Equal(5, result.ValidReads);
    }

    [Fact]
    public async Task ValidRead_SkippingPages_DoesNotCount()
    {
        Completed(StoryId, PaidChildId, Morning, viewedPages: [3]);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_MissingLastPage_DoesNotCount()
    {
        Completed(StoryId, PaidChildId, Morning, viewedPages: [2]);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_SinglePageStory_CountsWithoutPageViews()
    {
        const int singlePageStoryId = 102;
        PublishedStory(singlePageStoryId, CreatorId, "Truyện một trang", pageCount: 1);
        Completed(singlePageStoryId, PaidChildId, Morning, viewedPages: []);

        Assert.Equal(1, await ValidReadsAsync(singlePageStoryId));
    }

    [Fact]
    public async Task ValidRead_WithoutStoryVersion_DoesNotCount()
    {
        Completed(StoryId, PaidChildId, Morning).StoryVersionId = null;

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_MalformedPageViewedPayload_IsIgnored()
    {
        var session = Completed(StoryId, PaidChildId, Morning, viewedPages: [3]);
        SeedPageViewed(session, """{"page":2""");

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ValidRead_BlankPageViewedPayload_IsIgnored(string payload)
    {
        var session = Completed(StoryId, PaidChildId, Morning, viewedPages: [3]);
        SeedPageViewed(session, payload);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task Revenue_ExposesValidReadLimits()
    {
        var sut = WithValidReadLimits(perStory: 4, perChild: 7, perFamily: 50);

        var result = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);
        var json = JsonSerializer.SerializeToElement(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(4, json.GetProperty("validReadsPerStoryPerChildPerDay").GetInt32());
        Assert.Equal(7, json.GetProperty("validReadsPerChildPerDay").GetInt32());
        Assert.Equal(50, json.GetProperty("validReadsPerFamilyPerMonth").GetInt32());
    }

    private CreatorStatisticsService WithValidReadLimits(
        int perStory = PlanSettings.DefaultValidReadsPerStoryPerChildPerDay,
        int perChild = PlanSettings.DefaultValidReadsPerChildPerDay,
        int perFamily = PlanSettings.DefaultValidReadsPerFamilyPerMonth)
    {
        _store.Seed(new PlanSettings
        {
            Id = PlanSettings.SingletonId,
            ValidReadsPerStoryPerChildPerDay = perStory,
            ValidReadsPerChildPerDay = perChild,
            ValidReadsPerFamilyPerMonth = perFamily
        });
        var settings = new PlanSettingsProvider(_store);
        return new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings);
    }

    [Fact]
    public async Task ValidRead_AtMostSixtyPerFamilyPerMonth_AcrossChildrenAndStories()
    {
        var sut = WithValidReadLimits(perFamily: 60);
        Child(12, PaidParentId);
        Child(13, PaidParentId);
        PublishedStory(102, CreatorId, "Fourth early story");
        int[] childIds = [PaidChildId, SecondPaidChildId, 12, 13];
        int[] earlyStoryIds = [StoryId, SecondStoryId, OtherCreatorStoryId, 102];
        int[] lateStoryIds = [103, 104, 105, 106];
        foreach (var storyId in lateStoryIds)
        {
            PublishedStory(storyId, CreatorId, $"Story {storyId}");
        }

        for (var day = 29; day >= 0; day--)
        {
            for (var index = 0; index < childIds.Length; index++)
            {
                var storyId = day < 15 ? earlyStoryIds[index] : lateStoryIds[index];
                Completed(storyId, childIds[index], PeriodStart.AddDays(day).AddHours(2));
            }
        }

        var result = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(60, (await sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
        Assert.All(result.Stories, story =>
            Assert.Equal(earlyStoryIds.Contains(story.StoryId) ? 15 : 0, story.ValidReads));
    }

    [Fact]
    public async Task ValidRead_FamilyCap_IsPerFamily()
    {
        var sut = WithValidReadLimits(perFamily: 60);
        SeedDailyReads(PeriodStart.AddHours(2), 15, 4, PaidChildId, CreatorId);
        Subscription(FreeParentId, BeforePeriod, PeriodEnd.AddDays(30));
        Completed(StoryId, FreeChildId, Morning);

        var result = await sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);

        Assert.Equal(61, result.TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_FamilyCap_ResetsEachVietnamMonth()
    {
        var sut = WithValidReadLimits(perFamily: 60);
        SeedDailyReads(PeriodStart.AddHours(2), 15, 4, PaidChildId, CreatorId);
        var decemberStart = PeriodStart.AddMonths(1);
        Completed(StoryId, PaidChildId, decemberStart.AddHours(2));

        Assert.Equal(60, (await sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
        Assert.Equal(1, (await sut.GetPeriodEarningsAsync(decemberStart, decemberStart.AddDays(30))).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_FamilyCap_EarlyMorningOfDay1_BelongsToTheNewVietnamMonth()
    {
        var sut = WithValidReadLimits(perFamily: 60);
        SeedDailyReads(PeriodStart.AddHours(2), 15, 4, PaidChildId, CreatorId);
        Completed(StoryId, PaidChildId, PeriodEnd.AddHours(18));
        var decemberStart = PeriodStart.AddMonths(1);
        var decemberEnd = decemberStart.AddDays(30);

        Assert.Equal(60, (await sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
        Assert.Equal(1, (await sut.GetPeriodEarningsAsync(decemberStart, decemberEnd)).TotalValidReads);

        SeedDailyReads(decemberStart.AddHours(2), 15, 4, PaidChildId, CreatorId);

        Assert.Equal(60, (await sut.GetPeriodEarningsAsync(decemberStart, decemberEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_FamilyCap_HoldsWhenTheMonthIsClosedInTwoPeriods()
    {
        var sut = WithValidReadLimits(perFamily: 60);
        SeedDailyReads(PeriodStart.AddHours(2), 10, 4, PaidChildId, CreatorId);
        var secondPeriodStart = PeriodStart.AddDays(15);
        SeedDailyReads(secondPeriodStart.AddHours(2), 10, 4, PaidChildId, CreatorId);

        Assert.Equal(40, (await sut.GetPeriodEarningsAsync(PeriodStart, secondPeriodStart.AddDays(-1))).TotalValidReads);
        Assert.Equal(20, (await sut.GetPeriodEarningsAsync(secondPeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_FamilyCap_DoesNotDiluteOtherCreators()
    {
        var sut = WithValidReadLimits(perFamily: 60);
        Subscription(FreeParentId, BeforePeriod, PeriodEnd.AddDays(30));
        SeedDailyReads(PeriodStart.AddHours(2), 30, 10, FreeChildId, OtherCreatorId);
        for (var day = 0; day < 30; day++)
        {
            Completed(StoryId, PaidChildId, PeriodStart.AddDays(day).AddHours(2));
        }

        PaidRevenue(2, 49000, Morning);
        var result = await sut.GetRevenueAsync(OtherCreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(90, (await sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
        Assert.Equal(9800L, result.EstimatedEarningsVnd);
    }

    [Fact]
    public async Task ValidRead_DefaultFamilyLimitIs200()
    {
        Child(12, PaidParentId);
        Child(13, PaidParentId);
        int[] childIds = [PaidChildId, SecondPaidChildId, 12, 13];
        foreach (var childId in childIds)
        {
            for (var day = 0; day < 30; day++)
            {
                var completedAt = PeriodStart.AddDays(day).AddHours(2);
                Completed(StoryId, childId, completedAt);
                Completed(SecondStoryId, childId, completedAt.AddMinutes(1));
            }
        }

        var result = await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);

        Assert.Equal(200, result.TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_PerChildDailyLimit_EarlyMorningCountsInTheSameVietnamDay()
    {
        var decemberStart = PeriodStart.AddMonths(1);
        SeedDailyReads(PeriodEnd.AddHours(18), 1, 3, PaidChildId, CreatorId);
        for (var index = 3; index < 11; index++)
        {
            var storyId = CreatorId * 100 + index;
            PublishedStory(storyId, CreatorId, $"Story {storyId}");
            Completed(storyId, PaidChildId, decemberStart.AddHours(2).AddMinutes(index));
        }

        Assert.Equal(0, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
        Assert.Equal(10, (await _sut.GetPeriodEarningsAsync(decemberStart, decemberStart.AddDays(30))).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_FourChildren_EachCappedAtPerChildDailyLimit()
    {
        Child(12, PaidParentId);
        Child(13, PaidParentId);
        int[] childIds = [PaidChildId, SecondPaidChildId, 12, 13];
        foreach (var childId in childIds)
        {
            SeedDailyReads(Morning, 1, 12, childId, CreatorId);
        }

        Assert.Equal(40, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_MonthClosedInTwoPeriods_CountsEachReadOnce()
    {
        SeedDailyReads(PeriodStart.AddHours(2), 10, 4, PaidChildId, CreatorId);
        var secondPeriodStart = PeriodStart.AddDays(15);
        SeedDailyReads(secondPeriodStart.AddHours(2), 10, 4, PaidChildId, CreatorId);

        Assert.Equal(40, (await _sut.GetPeriodEarningsAsync(PeriodStart, secondPeriodStart.AddDays(-1))).TotalValidReads);
        Assert.Equal(40, (await _sut.GetPeriodEarningsAsync(secondPeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_ReadingTimeIsCappedByWallClock()
    {
        Completed(StoryId, PaidChildId, Morning, seconds: 600).StartedAt = Morning.AddSeconds(-5);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_ReadingTimeWithinWallClock_StillCounts()
    {
        Completed(StoryId, PaidChildId, Morning, seconds: 120).StartedAt = Morning.AddMinutes(-10);

        Assert.Equal(1, await ValidReadsAsync());
    }

    // ---------- Ngày Việt Nam và điểm nối kỳ (spec 2026-12-23-creator-statistics-vietnam-day-design.md) ----------

    private static DateTime Label(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Thời điểm UTC của một giờ Việt Nam.</summary>
    private static DateTime Vn(int month, int day, int hour, int minute = 0) =>
        Label(month, day).AddHours(hour - 7).AddMinutes(minute);

    private CreatorStatisticsService At(DateTime utcNow) =>
        new(_store, new RevenueStatisticsService(_store), clock: new FixedClock(utcNow));

    private void SeedClosed(DateTime start, DateTime end, DateTime closedAt, DateTime? countedUntil = null) =>
        _store.Seed(new CreatorEarningPeriod
        {
            Id = 900 + _store.Items<CreatorEarningPeriod>().Count(), PeriodMonth = start, PeriodStart = start, PeriodEnd = end,
            FundBasis = CreatorFundBasis.CycleDays, ClosedAt = closedAt, ReadsCountedUntil = countedUntil
        });

    [Theory]
    [InlineData(0, 0)]
    [InlineData(6, 30)]
    [InlineData(6, 59)]
    [InlineData(7, 0)]
    [InlineData(23, 59)]
    public async Task ValidRead_BelongsToOneVietnamDay_InReadingIncomeAndPayout(int hour, int minute)
    {
        Completed(StoryId, PaidChildId, Vn(11, 15, hour, minute));
        var sut = At(Vn(11, 20, 12));

        foreach (var (day, expected) in new[] { (14, 0), (15, 1), (16, 0) })
        {
            var label = Label(11, day);
            var reading = await sut.GetReadingAsync(CreatorId, label, label, null);
            Assert.Equal(expected, reading.ValidReads);
            Assert.Equal((label, label), (reading.PeriodStart, reading.PeriodEnd));
            Assert.Equal(expected, (await sut.GetRevenueAsync(CreatorId, label, label, null)).MyValidReads);
            var payout = await sut.GetPeriodEarningsAsync(label, label);
            Assert.Equal(expected, payout.TotalValidReads);
            Assert.Equal((label, label), (payout.PeriodStart, payout.PeriodEnd));
        }
    }

    [Fact]
    public async Task ReadingViews_UseTheSameVietnamDayAsValidReads()
    {
        Completed(StoryId, PaidChildId, Vn(11, 15, 3));

        var reading = await _sut.GetReadingAsync(CreatorId, Label(11, 15), Label(11, 15), null);

        Assert.Equal((1, 1, 1), (reading.Views, reading.CompletedReadings, reading.ValidReads));
    }

    [Fact]
    public async Task ValidRead_ConsecutivePeriods_AddUpToTheCombinedPeriod()
    {
        foreach (var hour in new[] { 0, 3, 6, 7, 12, 23 })
        {
            Completed(hour % 2 == 0 ? StoryId : SecondStoryId, hour < 7 ? PaidChildId : SecondPaidChildId, Vn(11, 16, hour));
        }

        var first = await _sut.GetPeriodEarningsAsync(PeriodStart, Label(11, 15));
        var second = await _sut.GetPeriodEarningsAsync(Label(11, 16), PeriodEnd);

        Assert.Equal((0, 6), (first.TotalValidReads, second.TotalValidReads));
        Assert.Equal(6, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Theory]
    [InlineData(3, 0)]   // đã trả ở kỳ cũ cắt lúc 07:00
    [InlineData(8, 1)]
    public async Task Seam_OldMonthlyPeriod_ReadAlreadyPaidIsNotPaidAgain(int hour, int expected)
    {
        PaidRevenue(3, 100_000, Vn(11, 20, 12), addCycleInReportPeriod: false);
        SeedClosed(PeriodStart, PeriodEnd, Vn(12, 8, 1));
        Completed(StoryId, PaidChildId, Vn(12, 1, hour));

        Assert.Equal(expected, (await _sut.GetPeriodEarningsAsync(Label(12, 1), Label(12, 31))).TotalValidReads);
        // Chỉ xem tháng 12: kỳ tháng 11 nằm ngoài khoảng xem nhưng vẫn phải lấy mốc của nó.
        var income = await At(Vn(12, 10, 12)).GetRevenueAsync(CreatorId, Label(12, 1), Label(12, 31), null);
        Assert.Equal(expected == 1, income.UnclosedEstimatedEarningsVnd > 0);
        Assert.Equal(expected == 1, income.Stories.Sum(story => story.EstimatedEarningsVnd) > 0);
        Assert.Null(income.ClosedThrough);
    }

    [Theory]
    [InlineData(23, 3, 1)]    // chưa trả vì kỳ chốt lúc 20:00
    [InlineData(22, 22, 0)]   // ngày đã chốt theo quy tắc cũ
    public async Task Seam_OldPeriodClosedDuringTheDay(int day, int hour, int expected)
    {
        SeedClosed(PeriodStart, Label(11, 22), Vn(11, 22, 20));
        Completed(StoryId, PaidChildId, Vn(11, day, hour));

        Assert.Equal(expected, (await _sut.GetPeriodEarningsAsync(Label(11, 23), PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task Seam_NewPeriod_CountsFromVietnamMidnight()
    {
        SeedClosed(PeriodStart, Label(11, 22), Vn(11, 23, 9), Vn(11, 23, 0));
        Completed(StoryId, PaidChildId, Vn(11, 23, 0));

        Assert.Equal(1, (await _sut.GetPeriodEarningsAsync(Label(11, 23), PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task Seam_ReadPaidInTheOldPeriod_StillUsesTheDailyLimit()
    {
        var sut = WithValidReadLimits(perStory: 1);
        SeedClosed(PeriodStart, PeriodEnd, Vn(12, 8, 1));
        Completed(StoryId, PaidChildId, Vn(12, 1, 3));
        Completed(StoryId, PaidChildId, Vn(12, 1, 9));

        Assert.Equal(0, (await sut.GetPeriodEarningsAsync(Label(12, 1), Label(12, 31))).TotalValidReads);
    }

    [Fact]
    public async Task AdminActivity_ValidReadEventsMatchTheTotal_ForEarlyMorningReads()
    {
        Completed(StoryId, PaidChildId, Vn(11, 15, 3));

        var activity = await At(Vn(11, 20, 12)).GetAdminActivityAsync(Label(11, 15), Label(11, 15));

        Assert.Equal(1, activity.Overview.ValidReads);
        Assert.Equal(Label(11, 15), Assert.Single(activity.Events, item => item.Kind == CreatorActivityKind.ValidRead).At.Date);
    }

    private void SeedDailyReads(DateTime firstRead, int days, int storiesPerDay, int childId, int authorId)
    {
        for (var index = 0; index < storiesPerDay; index++)
        {
            var storyId = authorId * 100 + index;
            if (!_store.Items<Story>().Any(story => story.Id == storyId))
            {
                PublishedStory(storyId, authorId, $"Story {storyId}");
            }

            for (var day = 0; day < days; day++)
            {
                Completed(storyId, childId, firstRead.AddDays(day).AddMinutes(index));
            }
        }
    }

    [Fact]
    public async Task ValidRead_CompletedReadOfPublishedCreatorStoryByPaidAccountChild_Counts()
    {
        Completed(StoryId, PaidChildId, Morning);

        Assert.Equal(1, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_RequiresCompletedSession()
    {
        Opened(StoryId, PaidChildId, Morning, SessionStatus.Reading);
        Opened(StoryId, PaidChildId, Morning.AddDays(1), SessionStatus.Abandoned);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_RequiresAnActivePaidPlanAtTheTimeOfReading()
    {
        Completed(StoryId, FreeChildId, Morning);                         // tài khoản Miễn phí
        Subscription(FreeParentId, Morning.AddDays(5), Morning.AddDays(35));
        Completed(StoryId, FreeChildId, Morning.AddDays(4));              // trước khi gói bắt đầu
        Completed(StoryId, FreeChildId, Morning.AddDays(6));              // gói đang hiệu lực

        Assert.Equal(1, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_PlanExpiredBeforeTheRead_DoesNotCount()
    {
        Subscription(FreeParentId, BeforePeriod, Morning.AddDays(-1));
        Completed(StoryId, FreeChildId, Morning);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Theory]
    [InlineData(59, 0)]
    [InlineData(60, 1)]
    [InlineData(600, 1)]
    public async Task ValidRead_RequiresMinimumReadingTime(int seconds, int expected)
    {
        Completed(StoryId, PaidChildId, Morning, seconds);

        Assert.Equal(expected, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_SameChildSameStorySameDay_CountsOnce_ButAgainTheNextDay()
    {
        // Cấu hình 1 lượt/truyện/ngày để kiểm ranh giới ngày.
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ValidReadsPerStoryPerChildPerDay = 1 });
        var settings = new PlanSettingsProvider(_store);
        var sut = new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings);

        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, PaidChildId, Morning.AddHours(3));
        Completed(StoryId, PaidChildId, Morning.AddDays(1));
        Completed(StoryId, SecondPaidChildId, Morning);                   // trẻ khác: tính riêng

        var reading = await sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);

        Assert.Equal(3, reading.Stories.Single().ValidReads);
    }

    [Fact]
    public async Task ValidRead_DayIsTheVietnamDay_NotTheUtcDay()
    {
        // Cấu hình 1 lượt/truyện/ngày để kiểm ranh giới ngày.
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ValidReadsPerStoryPerChildPerDay = 1 });
        var settings = new PlanSettingsProvider(_store);
        var sut = new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings);

        // 23:30 UTC ngày 14 = 06:30 ngày 15 giờ Việt Nam; 12:00 UTC ngày 15 = 19:00 ngày 15: cùng một ngày với trẻ.
        Completed(StoryId, PaidChildId, new DateTime(2026, 11, 14, 23, 30, 0, DateTimeKind.Utc));
        Completed(StoryId, PaidChildId, new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc));

        var reading = await sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);

        Assert.Equal(1, reading.Stories.Single().ValidReads);
    }

    [Fact]
    public async Task ValidRead_AtMostTenPerChildPerDay_AcrossStories()
    {
        for (var index = 0; index < 12; index++)
        {
            PublishedStory(300 + index, OtherCreatorId, $"Truyện {index}");
            Completed(300 + index, PaidChildId, Morning.AddMinutes(index * 10));
        }
        Completed(StoryId, PaidChildId, Morning.AddHours(5));             // lượt thứ 13 trong ngày của trẻ này
        Completed(StoryId, SecondPaidChildId, Morning.AddHours(5));       // trẻ khác chưa chạm trần

        var mine = await ValidReadsAsync();
        var revenue = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(1, mine);
        Assert.Equal(11, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_ExcludesTheCreatorsOwnChildren()
    {
        Completed(StoryId, CreatorsOwnChildId, Morning);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_StoryRemovedForViolationInThePeriod_LosesAllItsValidReadsOfThePeriod()
    {
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, PaidChildId, Morning);
        var removed = StoryOf(StoryId);
        removed.Status = StoryStatus.Rejected;
        removed.IsPublished = false;
        removed.ArchivedAt = Morning.AddDays(5);
        removed.ArchivedReason = ArchivedReason.Inappropriate;

        var revenue = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(1, revenue.MyValidReads);
        Assert.Equal(1, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
        Assert.DoesNotContain(revenue.Stories, story => story.StoryId == StoryId && story.ValidReads > 0);
    }

    [Fact]
    public async Task ValidRead_StoryUnpublishedForEdit_KeepsReadsBeforeUnpublishedAt()
    {
        var story = StoryOf(StoryId);
        story.IsPublished = false;
        story.UnpublishedAt = Morning.AddDays(1);
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, SecondPaidChildId, story.UnpublishedAt.Value.AddMinutes(1));

        Assert.Equal(1, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_StoryRepublishedAfterEdit_KeepsReadsOfThePeriod()
    {
        var story = StoryOf(StoryId);
        story.IsPublished = true;
        story.UnpublishedAt = null;
        Completed(StoryId, PaidChildId, Morning);

        Assert.Equal(1, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_UnpublishedWithoutTimestamp_StillDoesNotCount()
    {
        StoryOf(StoryId).IsPublished = false;
        Completed(StoryId, PaidChildId, Morning);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task ValidRead_UnpublishedForEditThenRemovedForViolation_LosesAllReadsOfThePeriod()
    {
        var story = StoryOf(StoryId);
        story.IsPublished = false;
        story.Status = StoryStatus.Rejected;
        story.UnpublishedAt = Morning.AddDays(1);
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.Inappropriate;
        Completed(StoryId, PaidChildId, Morning);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task Revenue_StoryRemovedForViolation_ReportsForfeitedReadsAndEstimate()
    {
        PaidRevenue(2, 49000, Morning);
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, SecondPaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);
        var row = Assert.Single(result.Stories, item => item.StoryId == StoryId);

        Assert.Equal(1, result.ForfeitedValidReads);
        Assert.Equal(14700L, result.ForfeitedEarningsVnd);
        Assert.Equal(1, result.MyValidReads);
        Assert.Equal(14700L, result.EstimatedEarningsVnd);
        Assert.Equal(0, row.ValidReads);
        Assert.Equal(1, row.ForfeitedValidReads);
        Assert.Equal(14700L, row.ForfeitedEarningsVnd);
        Assert.Equal(story.ArchivedAt, row.RemovedForViolationAt);
        Assert.Equal(ArchivedReason.Inappropriate, row.ArchivedReason);
    }

    [Fact]
    public async Task Revenue_StoryRemovedAfterThePeriod_HasNoForfeit()
    {
        Completed(StoryId, PaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = PeriodEnd.AddDays(10);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(0, result.ForfeitedValidReads);
        Assert.Equal(0L, result.ForfeitedEarningsVnd);
        Assert.Equal(1, result.MyValidReads);
    }

    [Fact]
    public async Task Revenue_SupervisorPreferenceRemoval_HasNoForfeit()
    {
        Completed(StoryId, PaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.SupervisorPreference;

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(0, result.ForfeitedValidReads);
        Assert.Equal(1, result.MyValidReads);
    }

    [Fact]
    public async Task ValidRead_RemovedAndLockedAfterThePeriod_KeepsItsValidReads()
    {
        Completed(StoryId, PaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = PeriodEnd.AddDays(10);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(1, result.MyValidReads);
    }

    [Fact]
    public async Task Revenue_RemovedAndLockedInThePeriod_ReportsForfeit()
    {
        PaidRevenue(2, 49000, Morning);
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, SecondPaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(1, result.ForfeitedValidReads);
        Assert.Equal(14700L, result.ForfeitedEarningsVnd);
        Assert.Equal(1, result.MyValidReads);
    }

    [Fact]
    public async Task ValidRead_RejectedWithoutArchive_DoesNotCount()
    {
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = null;
        Completed(StoryId, PaidChildId, Morning);

        Assert.Equal(0, await ValidReadsAsync());
    }

    [Fact]
    public async Task Revenue_ForfeitInClosedPeriod_UsesThePeriodFundAndTotalReads()
    {
        ClosedPeriod(9, PeriodStart, PeriodEnd, 900);
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, SecondPaidChildId, Morning);
        var period = _store.Items<CreatorEarningPeriod>().Single();
        period.CreatorFundVnd = 1800;
        period.TotalValidReads = 4;
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        var result = await RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc))
            .GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal((900L, 450L), (result.ClosedEarningsVnd, result.ForfeitedEarningsVnd));
        Assert.Equal(1, result.ForfeitedValidReads);
    }

    [Fact]
    public async Task Revenue_WithStoryId_ForfeitOnlyForThatStory()
    {
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, SecondPaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, SecondStoryId);

        Assert.Equal(0, result.ForfeitedValidReads);
        Assert.DoesNotContain(result.Stories, row => row.StoryId == StoryId);
    }

    [Fact]
    public async Task PeriodEarnings_IgnoresHypotheticalReads()
    {
        Completed(StoryId, PaidChildId, Morning);
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(5);
        story.ArchivedReason = ArchivedReason.Inappropriate;

        Assert.Equal(0, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    private static readonly DateTime December = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private void RemoveForViolation(DateTime archivedAt)
    {
        var story = StoryOf(StoryId);
        story.Status = StoryStatus.Rejected;
        story.IsPublished = false;
        story.ArchivedAt = archivedAt;
        story.ArchivedReason = ArchivedReason.Inappropriate;
    }

    [Fact]
    public async Task Revenue_RangeAcrossMonths_KeepsReadsBeforeTheRemovalMonth()
    {
        ClosedPeriod(9, PeriodStart, PeriodEnd, 900);
        Completed(StoryId, PaidChildId, Morning);
        RemoveForViolation(December.AddDays(4));

        var result = await RevenueSut(December.AddDays(8))
            .GetRevenueAsync(CreatorId, PeriodStart, December.AddDays(27), null);

        Assert.Equal((1, 0), (result.MyValidReads, result.ForfeitedValidReads));
        Assert.Equal((900L, 900L), (result.EstimatedEarningsVnd, result.Stories.Sum(row => row.EstimatedEarningsVnd)));
    }

    [Fact]
    public async Task Revenue_RangeAcrossMonths_ForfeitsOnlyTheRemovalMonth()
    {
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, PaidChildId, December.AddDays(1).AddHours(2));
        RemoveForViolation(December.AddDays(4));

        var result = await RevenueSut(December.AddDays(8))
            .GetRevenueAsync(CreatorId, PeriodStart, December.AddDays(30), null);

        Assert.Equal((1, 1), (result.MyValidReads, result.ForfeitedValidReads));
    }

    [Fact]
    public async Task Reading_RangeAcrossMonths_KeepsReadsBeforeTheRemovalMonth()
    {
        Completed(StoryId, PaidChildId, Morning);
        RemoveForViolation(December.AddDays(4));

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, December.AddDays(27), null);

        Assert.Equal(1, result.ValidReads);
    }

    /// <summary>Admin bấm "Chốt ngay" khi tháng trước chưa chốt: một kỳ gồm cả tháng trước và tháng bị gỡ.</summary>
    [Fact]
    public async Task PeriodEarnings_RangeAcrossMonths_PaysReadsBeforeTheRemovalMonth()
    {
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, PaidChildId, December.AddDays(1).AddHours(2));
        RemoveForViolation(December.AddDays(4));

        Assert.Equal(1, (await _sut.GetPeriodEarningsAsync(PeriodStart, December.AddDays(8))).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_RemovedLaterInTheSameMonth_DoesNotCountInAnEarlierRange()
    {
        Completed(StoryId, PaidChildId, PeriodStart.AddDays(4).AddHours(2));
        RemoveForViolation(PeriodStart.AddDays(19));

        var result = await RevenueSut(December.AddDays(8))
            .GetRevenueAsync(CreatorId, PeriodStart, PeriodStart.AddDays(9), null);

        Assert.Equal((0, 1), (result.MyValidReads, result.ForfeitedValidReads));
    }

    [Theory]
    [InlineData(17, 1)] // 00:30 ngày 01/12 giờ Việt Nam: tháng bị gỡ là tháng 12.
    [InlineData(16, 0)] // 23:30 ngày 30/11 giờ Việt Nam: tháng bị gỡ là tháng 11.
    public async Task ValidRead_RemovalMonth_FollowsVietnamTime(int removedAtUtcHour, int expected)
    {
        Completed(StoryId, PaidChildId, Morning);
        RemoveForViolation(PeriodEnd.AddHours(removedAtUtcHour).AddMinutes(30));

        var result = await RevenueSut(December.AddDays(8))
            .GetRevenueAsync(CreatorId, PeriodStart, December.AddDays(30), null);

        Assert.Equal(expected, result.MyValidReads);
    }

    [Fact]
    public async Task Content_PartnerValidReads_KeepsReadsBeforeTheRemovalMonth()
    {
        Completed(StoryId, PaidChildId, Morning);
        RemoveForViolation(December.AddDays(4));
        var sut = new CreatorStatisticsService(
            _store, new RevenueStatisticsService(_store), null, Quota(), new FixedClock(December.AddDays(8)));

        var progress = (await sut.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;

        Assert.Equal(1m, progress.Criteria.Single(criterion => criterion.Key == "valid_reads").Current);
    }

    [Fact]
    public async Task ValidRead_StoryRemovedAfterThePeriod_KeepsItsValidReads()
    {
        Completed(StoryId, PaidChildId, Morning);
        var removed = StoryOf(StoryId);
        removed.Status = StoryStatus.Rejected;
        removed.IsPublished = false;
        removed.ArchivedAt = PeriodEnd.AddDays(10);
        removed.ArchivedReason = ArchivedReason.Inappropriate;

        var revenue = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(1, revenue.MyValidReads);
    }

    [Fact]
    public async Task ValidRead_UnpublishedOrParentStories_DoNotCount()
    {
        _store.Seed(new Story { Id = 400, AuthorUserId = CreatorId, Title = "Bản nháp", Scope = StoryScope.Creator, Status = StoryStatus.Ready, IsPublished = false });
        _store.Seed(new Story { Id = 401, AuthorUserId = PaidParentId, Title = "Truyện gia đình", Scope = StoryScope.Parent, Status = StoryStatus.Ready, IsPublished = true, PublishedAt = BeforePeriod });
        Completed(400, PaidChildId, Morning);
        Completed(401, PaidChildId, Morning);
        Completed(StoryId, PaidChildId, PeriodStart.AddDays(-45));        // trước khi truyện được xuất bản

        var revenue = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(0, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_OnlyReadsCompletedInsideThePeriod_Count()
    {
        // Cùng trẻ và truyện chỉ tính một lượt mỗi ngày Việt Nam, kể cả qua ranh giới kỳ.
        Completed(StoryId, PaidChildId, PeriodStart.AddMinutes(-1));
        Completed(StoryId, PaidChildId, PeriodStart.AddDays(1));
        Completed(StoryId, SecondPaidChildId, PeriodEnd.AddHours(23));    // cuối ngày cuối kỳ
        Completed(StoryId, SecondPaidChildId, PeriodEnd.AddDays(1));

        Assert.Equal(2, await ValidReadsAsync());
    }

    // ---------- F-21: thống kê lượt đọc ----------

    [Fact]
    public async Task Reading_RowsIncludeAgeBandGenreAndPublishedFlag()
    {
        var story = StoryOf(StoryId);
        story.AgeBand = "9-10";
        story.TargetAge = 9;
        story.Genre = "Adventure";

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);
        var row = JsonSerializer.SerializeToElement(
            Assert.Single(result.Stories), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal("9-10", row.GetProperty("ageBand").GetString());
        Assert.Equal(9, row.GetProperty("targetAge").GetInt32());
        Assert.Equal("Adventure", row.GetProperty("genre").GetString());
        Assert.True(row.GetProperty("isPublished").GetBoolean());
    }

    [Fact]
    public async Task Reading_TargetAgeIsNullForStoriesWithoutIt()
    {
        var story = StoryOf(StoryId);
        story.AgeBand = "9-10";
        story.TargetAge = null;

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);
        var row = JsonSerializer.SerializeToElement(
            Assert.Single(result.Stories), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(JsonValueKind.Null, row.GetProperty("targetAge").ValueKind);
        Assert.Equal("9-10", row.GetProperty("ageBand").GetString());
    }

    [Fact]
    public async Task Reading_IncludesUnpublishedStoryWithViewsInPeriod()
    {
        var story = StoryOf(StoryId);
        story.IsPublished = false;
        story.ArchivedAt = Morning.AddDays(1);
        Opened(StoryId, PaidChildId, Morning);
        _store.Seed(new ReadingProgress { ChildProfileId = PaidChildId, StoryId = StoryId, IsFavorited = true });

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal([StoryId, SecondStoryId], result.Stories.Select(row => row.StoryId));
        var row = Assert.Single(result.Stories, row => row.StoryId == StoryId);
        var json = JsonSerializer.SerializeToElement(row, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.False(json.GetProperty("isPublished").GetBoolean());
        Assert.Equal((1, 1, 0, 0), (row.Views, row.Favorites, row.CompletedReadings, row.ValidReads));
        Assert.Equal((1, 1, 0, 0, 0m), (result.Views, result.Favorites, result.CompletedReadings, result.ValidReads, result.CompletionRate));
    }

    [Fact]
    public async Task Reading_IncludesUnpublishedStoryWithValidReadsInPeriod()
    {
        var story = StoryOf(StoryId);
        story.IsPublished = false;
        story.ArchivedAt = Morning;
        story.ArchivedReason = ArchivedReason.SupervisorPreference;
        // Mở trước 00:00 giờ Việt Nam ngày đầu kỳ, đọc xong sau đó.
        Completed(StoryId, PaidChildId, Vn(11, 1, 0, 1));

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        var row = Assert.Single(result.Stories, row => row.StoryId == StoryId);
        var json = JsonSerializer.SerializeToElement(row, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.False(json.GetProperty("isPublished").GetBoolean());
        Assert.Equal((0, 1), (row.Views, row.ValidReads));
        Assert.Equal((0, 1), (result.Views, result.ValidReads));
    }

    [Fact]
    public async Task Reading_ExcludesUnpublishedStoryWithoutActivity()
    {
        var story = StoryOf(StoryId);
        story.IsPublished = false;
        story.ArchivedAt = PeriodStart.AddDays(-1);
        Opened(StoryId, PaidChildId, PeriodStart.AddDays(-2));
        _store.Seed(new ReadingProgress { ChildProfileId = PaidChildId, StoryId = StoryId, IsFavorited = true });

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(SecondStoryId, Assert.Single(result.Stories).StoryId);
        Assert.Equal(0, result.Favorites);
    }

    [Fact]
    public async Task Reading_PublishedStoryWithoutActivity_StillListed()
    {
        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal([StoryId, SecondStoryId], result.Stories.Select(row => row.StoryId));
        Assert.All(result.Stories, row =>
            Assert.Equal((0, 0, 0, 0, 0m), (row.Views, row.Favorites, row.CompletedReadings, row.ValidReads, row.CompletionRate)));
    }

    [Fact]
    public async Task GetReadingAsync_ReportsViewsFavoritesCompletedValidReadsAndCompletionRatePerStory()
    {
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, FreeChildId, Morning);                         // hoàn thành nhưng không hợp lệ (Miễn phí)
        Opened(StoryId, SecondPaidChildId, Morning);
        Opened(StoryId, SecondPaidChildId, Morning.AddDays(1), SessionStatus.Reading);
        Opened(StoryId, PaidChildId, PeriodStart.AddDays(-3));            // mở trước kỳ: không tính
        Completed(SecondStoryId, PaidChildId, Morning);
        _store.Seed(new ReadingProgress { ChildProfileId = PaidChildId, StoryId = StoryId, IsFavorited = true });
        _store.Seed(new ReadingProgress { ChildProfileId = FreeChildId, StoryId = StoryId, IsFavorited = true });
        _store.Seed(new ReadingProgress { ChildProfileId = SecondPaidChildId, StoryId = StoryId, IsFavorited = false });

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(
            ["100:Chú ếch nhỏ:4:2:2:1:0.5", "101:Đầm sen:1:0:1:1:1"],
            result.Stories.Select(story =>
                $"{story.StoryId}:{story.Title}:{story.Views}:{story.Favorites}:{story.CompletedReadings}:{story.ValidReads}:{story.CompletionRate.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
        Assert.Equal((5, 2, 3, 2, 0.6m), (result.Views, result.Favorites, result.CompletedReadings, result.ValidReads, result.CompletionRate));
        Assert.Equal((PeriodStart, PeriodEnd), (result.PeriodStart, result.PeriodEnd));
    }

    [Fact]
    public async Task GetReadingAsync_ListsOnlyTheCreatorsOwnPublishedStories()
    {
        _store.Seed(new Story { Id = 400, AuthorUserId = CreatorId, Title = "Bản nháp", Scope = StoryScope.Creator, Status = StoryStatus.Ready, IsPublished = false });
        Completed(OtherCreatorStoryId, PaidChildId, Morning);

        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal([StoryId, SecondStoryId], result.Stories.Select(story => story.StoryId));
        Assert.Equal((0, 0), (result.Views, result.ValidReads));
    }

    [Fact]
    public async Task GetReadingAsync_NoViews_CompletionRateIsZero()
    {
        var result = await _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);

        Assert.Equal(0m, result.Stories.Single().CompletionRate);
        Assert.Equal(0m, result.CompletionRate);
    }

    [Fact]
    public async Task GetReadingAsync_AnotherCreatorsStory_ThrowsForbidden()
    {
        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, OtherCreatorStoryId));
        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, OtherCreatorStoryId));
    }

    [Fact]
    public async Task GetReadingAsync_UnknownStory_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, 99999));
    }

    [Fact]
    public async Task GetReadingAsync_PeriodEndBeforeStart_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetReadingAsync(CreatorId, PeriodEnd, PeriodStart, null));
    }

    // ---------- F-20: thu nhập dự kiến ----------

    private CreatorEarningPeriod ClosedPeriod(int id, DateTime start, DateTime end, long? creditedAmount = null)
    {
        var period = _store.Seed(new CreatorEarningPeriod
        {
            Id = id, PeriodStart = start, PeriodEnd = end,
            PeriodMonth = new DateTime(start.Year, start.Month, 1, 0, 0, 0, DateTimeKind.Utc),
            FundBasis = CreatorFundBasis.CycleDays, ClosedAt = end.AddDays(1)
        });
        if (creditedAmount.HasValue)
        {
            _store.Seed(new CreatorBalanceEntry
            {
                CreatorUserId = CreatorId, Type = CreatorBalanceEntryType.PeriodEarning,
                AmountVnd = creditedAmount.Value, EarningPeriodId = id
            });
        }
        return period;
    }

    private CreatorStatisticsService RevenueSut(DateTime utcNow, Action<PlanSettings>? configure = null)
    {
        var planSettings = new PlanSettings { Id = PlanSettings.SingletonId };
        configure?.Invoke(planSettings);
        _store.Seed(planSettings);
        var settings = new PlanSettingsProvider(_store);
        return new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings,
            clock: new FixedClock(utcNow));
    }

    [Fact]
    public async Task GetRevenueAsync_FullyClosedPeriod_ReturnsCreditedAmount_EvenAfterFundRateChange()
    {
        ClosedPeriod(1, PeriodStart, PeriodEnd, 88500);
        var sut = RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc), settings => settings.CreativeFundPercent = 20);

        var result = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal((88500L, 0L, 88500L), (result.ClosedEarningsVnd, result.UnclosedEstimatedEarningsVnd, result.EstimatedEarningsVnd));
        Assert.Equal(PeriodEnd, result.ClosedThrough);
    }

    [Fact]
    public async Task GetRevenueAsync_UnclosedPart_IsUnchangedWhenAdminChangesRateAfterThePlanWasSold()
    {
        var settings = _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ReadingFundPercent = 30, CreativeFundPercent = 20 });
        var start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var payment = PaidRevenue(3, 100_000, start, addCycleInReportPeriod: false);
        payment.CycleFundPercent = 20;
        _store.Seed(new UserSubscription
        {
            UserId = PaidParentId, PlanId = 3, PaymentId = payment.Id, Status = SubscriptionStatus.Active,
            StartAt = start, EndAt = start.AddMonths(1)
        });
        Completed(StoryId, PaidChildId, new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc));
        var sut = RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc));
        var before = await sut.GetRevenueAsync(CreatorId, start, start.AddDays(30), null);

        settings.CreativeFundPercent = 15;
        var after = await sut.GetRevenueAsync(CreatorId, start, start.AddDays(30), null);

        Assert.True(before.UnclosedEstimatedEarningsVnd > 0);
        Assert.Equal(before.UnclosedEstimatedEarningsVnd, after.UnclosedEstimatedEarningsVnd);
    }

    [Fact]
    public async Task GetRevenueAsync_UnclosedPart_UsesFundOnlyUpToToday()
    {
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var today = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        var through = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        var payment = PaidRevenue(3, 99000, new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc), addCycleInReportPeriod: false);
        _store.Seed(new UserSubscription
        {
            UserId = PaidParentId, PlanId = 3, PaymentId = payment.Id, Status = SubscriptionStatus.Active,
            StartAt = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc), EndAt = new DateTime(2027, 1, 8, 0, 0, 0, DateTimeKind.Utc)
        });
        Completed(StoryId, PaidChildId, new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc));
        var sut = RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc));

        var result = await sut.GetRevenueAsync(CreatorId, from, through, null);
        var throughToday = await sut.GetPeriodEarningsAsync(from, today);
        var wholeMonth = await sut.GetPeriodEarningsAsync(from, through);

        Assert.Equal(throughToday.Creators.Single(row => row.CreatorUserId == CreatorId).EarningsVnd, result.UnclosedEstimatedEarningsVnd);
        Assert.True(result.UnclosedEstimatedEarningsVnd < wholeMonth.Creators.Single(row => row.CreatorUserId == CreatorId).EarningsVnd);
        Assert.Equal((0L, null), (result.ClosedEarningsVnd, result.ClosedThrough));
    }

    [Fact]
    public async Task GetRevenueAsync_ClosedPeriodWithNoEntry_ReturnsZeroForClosedDays()
    {
        ClosedPeriod(1, PeriodStart, PeriodEnd);
        Completed(StoryId, PaidChildId, Morning);
        var sut = RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc));

        var result = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(0L, result.ClosedEarningsVnd);
        Assert.Equal(0L, result.EstimatedEarningsVnd);
        Assert.True(result.MyValidReads > 0);
    }

    [Fact]
    public async Task GetRevenueAsync_TwoClosedPeriodsInRange_AddsBothCreditedAmounts()
    {
        var split = PeriodStart.AddDays(14);
        ClosedPeriod(2, split.AddDays(1), PeriodEnd, 50_000); // seed ngược thứ tự thời gian
        ClosedPeriod(1, PeriodStart, split, 30_000);
        var sut = RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc));

        var result = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal((80_000L, 0L, 80_000L), (result.ClosedEarningsVnd, result.UnclosedEstimatedEarningsVnd, result.EstimatedEarningsVnd));
        Assert.Equal(PeriodEnd, result.ClosedThrough);
    }

    /// <summary>Số đã chốt chia theo ngày như quỹ, nên đổi cài đặt lượt đọc không làm nó thay đổi.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3600)]
    public async Task PeriodPartlyInRange_SplitsClosedAmountByDays_WhateverTheReadSettings(int minimumReadSeconds)
    {
        var boundaryStart = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc);
        var boundaryEnd = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        ClosedPeriod(1, boundaryStart, boundaryEnd, 1000);
        Completed(StoryId, PaidChildId, new DateTime(2026, 11, 8, 3, 0, 0, DateTimeKind.Utc));
        Completed(StoryId, SecondPaidChildId, new DateTime(2026, 11, 9, 3, 0, 0, DateTimeKind.Utc));
        Completed(SecondStoryId, PaidChildId, new DateTime(2026, 11, 10, 3, 0, 0, DateTimeKind.Utc));
        Completed(StoryId, PaidChildId, new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc));
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var through = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        var sut = RevenueSut(new DateTime(2026, 12, 7, 5, 0, 0, DateTimeKind.Utc),
            settings => settings.MinimumReadSeconds = minimumReadSeconds);
        var result = await sut.GetRevenueAsync(CreatorId, from, through, null);
        var admin = (await sut.GetAdminOverviewAsync(from, through)).Creators.Single(row => row.CreatorUserId == CreatorId);

        // 7 trên 30 ngày của kỳ nằm trong khoảng xem: 1000 × 7 ÷ 30, làm tròn xuống.
        Assert.Equal((233L, 233L), (result.ClosedEarningsVnd, admin.ClosedEarningsVnd));
        Assert.Equal(0L, result.UnclosedEstimatedEarningsVnd);
    }

    [Fact]
    public async Task PeriodPartlyInRange_SplitsStoriesByReadsOfTheWholePeriod()
    {
        var boundaryStart = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc);
        ClosedPeriod(1, boundaryStart, new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc), 1000);
        Completed(StoryId, PaidChildId, new DateTime(2026, 11, 8, 3, 0, 0, DateTimeKind.Utc));
        Completed(StoryId, SecondPaidChildId, new DateTime(2026, 11, 9, 3, 0, 0, DateTimeKind.Utc));
        Completed(StoryId, PaidChildId, new DateTime(2026, 11, 10, 3, 0, 0, DateTimeKind.Utc));
        Completed(SecondStoryId, PaidChildId, new DateTime(2026, 11, 11, 3, 0, 0, DateTimeKind.Utc));
        // Truyện đã gỡ sau kỳ vẫn phải có dòng để các dòng cộng lại đủ số đã chốt.
        var archived = StoryOf(SecondStoryId);
        archived.IsPublished = false;
        archived.ArchivedAt = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        archived.ArchivedReason = ArchivedReason.SupervisorPreference;
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var through = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        var sut = RevenueSut(new DateTime(2026, 12, 22, 5, 0, 0, DateTimeKind.Utc));

        var all = await sut.GetRevenueAsync(CreatorId, from, through, null);
        var filtered = await sut.GetRevenueAsync(CreatorId, from, through, SecondStoryId);

        Assert.Equal(new[] { (StoryId, 0, 174L), (SecondStoryId, 0, 58L) }, all.Stories
            .Where(row => row.EstimatedEarningsVnd > 0).OrderBy(row => row.StoryId)
            .Select(row => (row.StoryId, row.ValidReads, row.EstimatedEarningsVnd)));
        Assert.Equal((58L, 58L), (filtered.ClosedEarningsVnd, filtered.EstimatedEarningsVnd));
    }

    [Fact]
    public async Task GetRevenueAsync_FutureRange_ReturnsZero()
    {
        var from = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var through = new DateTime(2027, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var result = await RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc))
            .GetRevenueAsync(CreatorId, from, through, null);

        Assert.Equal((0L, 0L, 0L, 0), (result.ClosedEarningsVnd, result.UnclosedEstimatedEarningsVnd,
            result.EstimatedEarningsVnd, result.MyValidReads));
    }

    [Fact]
    public async Task GetRevenueAsync_StoryRows_SplitClosedAmountByStoryReads()
    {
        ClosedPeriod(1, PeriodStart, PeriodEnd, 900);
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, SecondPaidChildId, Morning.AddHours(1));
        Completed(SecondStoryId, PaidChildId, Morning.AddDays(1));
        var sut = RevenueSut(new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc));
        var all = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);
        var filtered = await sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, SecondStoryId);

        Assert.Equal(3, all.MyValidReads);
        Assert.Equal(new long[] { 600, 300 }, all.Stories.OrderBy(row => row.StoryId).Select(row => row.EstimatedEarningsVnd));
        Assert.Equal((300L, 300L), (filtered.ClosedEarningsVnd, filtered.EstimatedEarningsVnd));
    }

    [Fact]
    public async Task GetRevenueAsync_SharesTheCreatorFundByValidReads_RoundedDown()
    {
        // Quỹ = 30% × 49.000 + 10% × 99.000 = 24.600 đ. Add-on không vào quỹ.
        PaidRevenue(2, 49000, Morning);
        PaidRevenue(3, 99000, Morning);
        // Creator này: 2 lượt hợp lệ (truyện 100) + 1 lượt (truyện 101); Creator khác: 4 lượt. Tổng 7.
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, SecondPaidChildId, Morning);
        Completed(SecondStoryId, PaidChildId, Morning);
        for (var day = 1; day <= 4; day++) Completed(OtherCreatorStoryId, PaidChildId, Morning.AddDays(day));

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(3, result.MyValidReads);
        // 3 × 24.600 ÷ 7 = 10.542,86 → 10.542 đ.
        Assert.Equal(10542L, result.EstimatedEarningsVnd);
        // Theo truyện: 2 × 24.600 ÷ 7 = 7.028,57 → 7.028; 1 × 24.600 ÷ 7 = 3.514,29 → 3.514.
        Assert.Equal(
            ["100:2:7028", "101:1:3514"],
            result.Stories.Select(story => $"{story.StoryId}:{story.ValidReads}:{story.EstimatedEarningsVnd}"));
        Assert.Equal((0.30m, 0.10m, 60), (result.ReadingFundRate, result.CreativeFundRate, result.MinimumReadSeconds));
        Assert.Equal(0.30m, result.AddOnFundRate);
    }

    [Fact]
    public async Task Revenue_ValidReadsInPeriodWithoutNewPayments_EarnFromActiveCycles()
    {
        var paidAt = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc);
        var payment = PaidRevenue(2, 49000, paidAt, addCycleInReportPeriod: false);
        _store.Seed(new UserSubscription
        {
            UserId = PaidParentId, PlanId = 2, PaymentId = payment.Id,
            Status = SubscriptionStatus.Active, StartAt = paidAt, EndAt = new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc)
        });
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var through = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        Completed(StoryId, PaidChildId, from.AddHours(3));
        var result = await _sut.GetRevenueAsync(CreatorId, from, through, null);

        Assert.Equal(3920L, result.EstimatedEarningsVnd);
    }

    [Fact]
    public async Task GetRevenueAsync_NoValidReadsAnywhere_EarningsAreZero()
    {
        PaidRevenue(2, 49000, Morning);

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal((0, 0L), (result.MyValidReads, result.EstimatedEarningsVnd));
        var periodEarnings = await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);
        Assert.Equal((14700L, 0), (periodEarnings.CreatorFundVnd, periodEarnings.TotalValidReads));
    }

    [Fact]
    public async Task GetRevenueAsync_EachCreatorSeesOnlyTheirOwnFigures()
    {
        PaidRevenue(3, 100000, Morning);                                  // quỹ 10.000 đ
        Completed(StoryId, PaidChildId, Morning);
        Completed(OtherCreatorStoryId, PaidChildId, Morning);
        Completed(OtherCreatorStoryId, SecondPaidChildId, Morning);
        Completed(OtherCreatorStoryId, PaidChildId, Morning.AddDays(1));

        var mine = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);
        var theirs = await _sut.GetRevenueAsync(OtherCreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal((1, 2500L), (mine.MyValidReads, mine.EstimatedEarningsVnd));
        Assert.Equal((3, 7500L), (theirs.MyValidReads, theirs.EstimatedEarningsVnd));
        Assert.All(mine.Stories, story => Assert.NotEqual(OtherCreatorStoryId, story.StoryId));
        Assert.Equal([OtherCreatorStoryId], theirs.Stories.Select(story => story.StoryId));
    }

    [Fact]
    public async Task GetRevenueAsync_FundOnlyCountsPaymentsOfThePeriod()
    {
        var before = PaidRevenue(3, 100000, PeriodStart.AddDays(-2));
        var after = PaidRevenue(3, 100000, PeriodEnd.AddDays(2));
        _store.Seed(new UserSubscription
        {
            UserId = PaidParentId, PlanId = 3, PaymentId = before.Id, Status = SubscriptionStatus.Expired,
            StartAt = before.PaidAt!.Value.AddMonths(-1), EndAt = before.PaidAt.Value
        });
        _store.Seed(new UserSubscription
        {
            UserId = PaidParentId, PlanId = 3, PaymentId = after.Id, Status = SubscriptionStatus.Scheduled,
            StartAt = after.PaidAt!.Value, EndAt = after.PaidAt.Value.AddMonths(1)
        });
        Completed(StoryId, PaidChildId, Morning);

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null);

        Assert.Equal(0L, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).CreatorFundVnd);
        Assert.Equal(0L, result.EstimatedEarningsVnd);
    }

    [Fact]
    public async Task GetRevenueAsync_SingleStoryFilter_ReturnsThatStoryOnly()
    {
        PaidRevenue(3, 100000, Morning);
        Completed(StoryId, PaidChildId, Morning);
        Completed(SecondStoryId, PaidChildId, Morning);

        var result = await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, SecondStoryId);

        Assert.Equal([SecondStoryId], result.Stories.Select(story => story.StoryId));
        Assert.Equal((1, 5000L), (result.MyValidReads, result.EstimatedEarningsVnd));
        Assert.Equal(2, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task ValidRead_UsesConfiguredMinimumReadSeconds()
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, MinimumReadSeconds = 30 });
        var settings = new PlanSettingsProvider(_store);
        var sut = new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings);
        Completed(StoryId, PaidChildId, Morning, 45);

        var reading = await sut.GetReadingAsync(CreatorId, PeriodStart, PeriodEnd, StoryId);

        Assert.Equal(1, reading.Stories.Single().ValidReads);
    }

    // ---------- F-22: thống kê nội dung ----------

    private static readonly DateTime ContentNow = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private TokenQuotaService Quota() => new(_store);

    private CreatorStatisticsService ContentSut() =>
        new(_store, new RevenueStatisticsService(_store), null, Quota(), new FixedClock(ContentNow));

    private CreatorStatisticsService ContentSutWith(Action<PlanSettings> configure)
    {
        var planSettings = new PlanSettings { Id = PlanSettings.SingletonId };
        configure(planSettings);
        _store.Seed(planSettings);
        var settings = new PlanSettingsProvider(_store);
        return new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings,
            Quota(), new FixedClock(ContentNow));
    }

    private Story OwnStory(int id, int authorId, StoryStatus status, bool published = false) => _store.Seed(new Story
    {
        Id = id, AuthorUserId = authorId, Title = $"Truyện {id}", Scope = StoryScope.Creator, Status = status,
        IsPublished = published, PublishedAt = published ? BeforePeriod : null, CreatedAt = BeforePeriod
    });

    private int _nextItemId = 1;

    private ModerationItem Review(
        int storyId, int creatorId, ModerationItemStatus status, DateTime? decidedAt = null, DateTime? withdrawnAt = null) =>
        _store.Seed(new ModerationItem
        {
            Id = _nextItemId++, ItemType = ModerationItemType.PublicStoryReview, StoryId = storyId, CreatedByUserId = creatorId,
            Status = status, DecidedAt = decidedAt, WithdrawnAt = withdrawnAt, CreatedAt = BeforePeriod
        });

    [Fact]
    public async Task Content_CountsStoriesByStateAndSubmissionsInPeriod_OnlyForTheCaller()
    {
        // StoryId và SecondStoryId đang Published (từ constructor).
        OwnStory(300, CreatorId, StoryStatus.Draft);
        OwnStory(301, CreatorId, StoryStatus.Ready);
        OwnStory(302, CreatorId, StoryStatus.ContentReview);
        OwnStory(303, CreatorId, StoryStatus.Ready).ArchivedAt = BeforePeriod;
        OwnStory(310, OtherCreatorId, StoryStatus.Draft);
        Review(302, CreatorId, ModerationItemStatus.Pending);
        var inPeriod = Morning;
        Review(StoryId, CreatorId, ModerationItemStatus.Approved, inPeriod);
        Review(SecondStoryId, CreatorId, ModerationItemStatus.Approved, inPeriod);
        Review(300, CreatorId, ModerationItemStatus.Rejected, inPeriod);
        Review(301, CreatorId, ModerationItemStatus.ChangesRequested, inPeriod);
        Review(301, CreatorId, ModerationItemStatus.Withdrawn, withdrawnAt: inPeriod);
        Review(StoryId, CreatorId, ModerationItemStatus.Approved, PeriodStart.AddDays(-1));
        Review(OtherCreatorStoryId, OtherCreatorId, ModerationItemStatus.Approved, inPeriod);

        var mine = await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd);
        var theirs = await ContentSut().GetContentAsync(OtherCreatorId, PeriodStart, PeriodEnd);

        Assert.Equal((1, 1, 1, 2), (mine.Draft, mine.Ready, mine.PendingReview, mine.Published));
        Assert.Equal((2, 1, 1, 1), (
            mine.SubmissionsApproved, mine.SubmissionsRejected, mine.SubmissionsChangesRequested, mine.SubmissionsWithdrawn));
        Assert.Equal("Creator", mine.Tier);
        Assert.Equal((1, 0, 0, 1), (theirs.Draft, theirs.Ready, theirs.PendingReview, theirs.Published));
        Assert.Equal((1, 0, 0, 0), (
            theirs.SubmissionsApproved, theirs.SubmissionsRejected, theirs.SubmissionsChangesRequested, theirs.SubmissionsWithdrawn));
    }

    [Fact]
    public async Task Content_ReturnsRemainingCreditsMatchingTheQuotaService()
    {
        var result = await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd);
        var quota = await Quota().GetCreatorQuotaAsync(CreatorId);

        Assert.True(quota.AiCredits.TotalRemaining > 0);
        Assert.Equal((quota.AiCredits.TotalRemaining, quota.SubmitCredits.TotalRemaining),
            (result.RemainingAiCredits, result.RemainingSubmitCredits));
    }

    [Fact]
    public async Task GetPartnerProgressAsync_ForSeveralCreators_ReturnsOneEntryEachMatchingTheContentTab()
    {
        var sut = ContentSut();
        var progress = await sut.GetPartnerProgressAsync([CreatorId, OtherCreatorId], ContentNow);

        Assert.Equal([CreatorId, OtherCreatorId], progress.Keys.Order());
        Assert.Equal(2m, progress[CreatorId].Criteria.Single(c => c.Key == "published_stories").Current);
        Assert.All(progress.Values, item => Assert.False(item.IsEligible));
        Assert.Equal(["published_stories", "completion_rate", "valid_reads", "no_violation_removals"],
            progress[OtherCreatorId].Criteria.Select(criterion => criterion.Key));
    }

    [Fact]
    public async Task Content_PartnerProgress_ReportsEachCriterion_AndViolationRemovalBreaksEligibility()
    {
        // Thiếu hết: 2 truyện Published, 0 lượt đọc.
        var starting = await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd);
        var progress = starting.PartnerProgress;
        Assert.False(progress.IsEligible);
        Assert.Equal(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), progress.WindowStart);
        Assert.Equal(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc), progress.WindowEnd);
        Assert.Equal(90, progress.WindowDays);
        Assert.Equal((10m, 0.6m, 600m, 0m), (
            progress.Criteria[0].Target, progress.Criteria[1].Target, progress.Criteria[2].Target, progress.Criteria[3].Target));
        Assert.Equal(
            ["published_stories", "completion_rate", "valid_reads", "no_violation_removals"],
            progress.Criteria.Select(criterion => criterion.Key));
        Assert.Equal((2m, false), (progress.Criteria[0].Current, progress.Criteria[0].Met));
        Assert.Equal((0m, false), (progress.Criteria[2].Current, progress.Criteria[2].Met));
        Assert.True(progress.Criteria[3].Met);

        // Đủ 10 truyện Published và 600 lượt đọc hợp lệ (10 gia đình × 1 lượt/ngày × 60 ngày).
        var storyIds = new List<int> { StoryId, SecondStoryId };
        for (var id = 400; id < 408; id++)
        {
            OwnStory(id, CreatorId, StoryStatus.Ready, published: true);
            storyIds.Add(id);
        }

        for (var family = 0; family < storyIds.Count; family++)
        {
            var parentId = 1000 + family;
            var childId = 2000 + family;
            _store.Seed(new UserAccount { Id = parentId, Role = UserRole.User, Status = AccountStatus.Active });
            Child(childId, parentId);
            Subscription(parentId, progress.WindowStart, PeriodEnd.AddDays(1));

            for (var day = 0; day < 60; day++)
            {
                var storyId = storyIds[(family + day) % storyIds.Count];
                Completed(storyId, childId, Morning.AddDays(day - 54));
            }
        }

        var eligible = (await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;
        Assert.True(eligible.IsEligible);
        Assert.Equal((10m, 1m, 600m, 0m), (
            eligible.Criteria[0].Current, eligible.Criteria[1].Current, eligible.Criteria[2].Current, eligible.Criteria[3].Current));

        // Một truyện bị gỡ vì vi phạm trong cửa sổ: mất điều kiện, số truyện Published giảm còn 9.
        var removed = StoryOf(400);
        removed.ArchivedAt = Morning;
        removed.ArchivedReason = ArchivedReason.Copyright;
        var afterRemoval = (await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;
        Assert.False(afterRemoval.IsEligible);
        Assert.Equal((9m, 1m), (afterRemoval.Criteria[0].Current, afterRemoval.Criteria[3].Current));
        Assert.False(afterRemoval.Criteria[3].Met);
    }

    [Theory]
    [InlineData(0, 1, false, 0)]
    [InlineData(2, 2, true, 2)]
    [InlineData(2, 3, false, 2)]
    public async Task Content_PartnerViolationRemovals_UsesConfiguredMaximum(int limit, int removals, bool met, int target)
    {
        for (var index = 0; index < removals; index++)
        {
            _store.Seed(new Story
            {
                Id = 600 + index, AuthorUserId = CreatorId, Scope = StoryScope.Creator,
                ArchivedAt = PeriodEnd.AddHours(-2), ArchivedReason = ArchivedReason.SafetyConcern
            });
        }
        var sut = ContentSutWith(settings => settings.PartnerMaxViolationRemovals = limit);

        var criterion = (await sut.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress.Criteria
            .Single(item => item.Key == "no_violation_removals");

        Assert.Equal((removals, target, met), ((int)criterion.Current, criterion.Target, criterion.Met));
    }

    [Fact]
    public async Task Content_PartnerViolationRemovals_ExcludesSupervisorPreference()
    {
        _store.Seed(new Story
        {
            Id = 601, AuthorUserId = CreatorId, Scope = StoryScope.Creator,
            ArchivedAt = PeriodEnd.AddHours(-2), ArchivedReason = ArchivedReason.SupervisorPreference
        });
        var sut = ContentSutWith(settings => settings.PartnerMaxViolationRemovals = 2);

        var criterion = (await sut.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress.Criteria
            .Single(item => item.Key == "no_violation_removals");

        Assert.Equal((0, 2, true), ((int)criterion.Current, criterion.Target, criterion.Met));
    }

    [Fact]
    public async Task Content_PartnerProgress_UsesConfiguredThresholds()
    {
        var configured = ContentSutWith(settings =>
        {
            settings.PartnerMinPublishedStories = 2;
            settings.PartnerMinValidReads = 0;
            settings.PartnerMinCompletionPercent = 0;
        });

        var progress = (await configured.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;

        Assert.True(progress.IsEligible);
        Assert.Equal((2m, 0m, 0m, 0m), (
            progress.Criteria[0].Target, progress.Criteria[1].Target, progress.Criteria[2].Target, progress.Criteria[3].Target));
        Assert.False((await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress.IsEligible);
    }

    [Fact]
    public async Task Content_PartnerProgress_ZeroCompletionPercent_MetWithoutSessions()
    {
        var sut = ContentSutWith(settings => settings.PartnerMinCompletionPercent = 0);

        var criterion = (await sut.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress.Criteria[1];

        Assert.Equal(0m, criterion.Current);
        Assert.Equal(0m, criterion.Target);
        Assert.True(criterion.Met);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 3, false)]
    public async Task Content_PartnerProgress_CompletionPercentIsComparedAsRate(
        int completedSessions, int abandonedSessions, bool expectedMet)
    {
        var sut = ContentSutWith(settings => settings.PartnerMinCompletionPercent = 50);
        for (var i = 0; i < completedSessions; i++)
        {
            Completed(StoryId, PaidChildId, ContentNow.AddDays(-1 - i));
        }
        for (var i = 0; i < abandonedSessions; i++)
        {
            Opened(StoryId, PaidChildId, ContentNow.AddDays(-1 - completedSessions - i));
        }

        var criterion = (await sut.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress.Criteria[1];

        Assert.Equal(0.5m, criterion.Target);
        Assert.Equal(expectedMet, criterion.Met);
    }

    [Fact]
    public async Task Content_PartnerProgress_WindowDaysLimitsWhatIsCounted()
    {
        var sut = ContentSutWith(settings => settings.PartnerWindowDays = 30);
        Completed(StoryId, PaidChildId, ContentNow.AddDays(-40));
        Completed(StoryId, PaidChildId, ContentNow.AddDays(-20));

        var progress = (await sut.GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;
        var defaultProgress = (await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;

        Assert.Equal(new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc), progress.WindowStart);
        Assert.Equal(30, progress.WindowDays);
        Assert.Equal(1m, progress.Criteria[2].Current);
        Assert.Equal(2m, defaultProgress.Criteria[2].Current);
    }

    [Fact]
    public async Task Content_PartnerProgress_IgnoresRemovalByParentPreference()
    {
        var story = StoryOf(StoryId);
        story.ArchivedAt = Morning;
        story.ArchivedReason = ArchivedReason.SupervisorPreference;

        var progress = (await ContentSut().GetContentAsync(CreatorId, PeriodStart, PeriodEnd)).PartnerProgress;

        Assert.True(progress.Criteria[3].Met);
    }

    [Fact]
    public async Task Content_WithInvalidPeriod_Throws()
    {
        await Assert.ThrowsAsync<BadRequestException>(
            () => ContentSut().GetContentAsync(CreatorId, PeriodEnd, PeriodStart));
    }
    // ---------- Thu nhập cả kỳ và thống kê Creator cho Admin (Luồng 5, 5e và 5h) ----------

    private void SeedFundAndReads()
    {
        // Quỹ 24.600 đ; Creator 50: 3 lượt hợp lệ, Creator 51: 4 lượt. Tổng 7.
        PaidRevenue(2, 49000, Morning);
        PaidRevenue(3, 99000, Morning);
        Completed(StoryId, PaidChildId, Morning);
        Completed(StoryId, SecondPaidChildId, Morning);
        Completed(SecondStoryId, PaidChildId, Morning);
        for (var day = 1; day <= 4; day++) Completed(OtherCreatorStoryId, PaidChildId, Morning.AddDays(day));
    }

    [Fact]
    public async Task GetPeriodEarnings_MatchesEachCreatorsEstimatedEarnings()
    {
        SeedFundAndReads();

        var result = await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);

        Assert.Equal((24600L, 7), (result.CreatorFundVnd, result.TotalValidReads));
        Assert.Equal(["50:3:10542", "51:4:14057"],
            result.Creators.Select(row => $"{row.CreatorUserId}:{row.ValidReads}:{row.EarningsVnd}"));
        Assert.Equal((await _sut.GetRevenueAsync(CreatorId, PeriodStart, PeriodEnd, null)).EstimatedEarningsVnd,
            result.Creators.Single(row => row.CreatorUserId == CreatorId).EarningsVnd);
    }

    // Phụ huynh miễn phí là tác giả; con của phụ huynh trả phí (gia đình khác) là người đọc.
    private const int ShareId = 400;

    [Fact]
    public async Task ParentShare_EarnsFromOtherFamilies_ButNotFromOwnChild()
    {
        PublishedStory(ShareId, PaidParentId, "Truyện phụ huynh trả phí");
        PublishedStory(ShareId + 1, FreeParentId, "Truyện phụ huynh miễn phí");
        IncomeWindow(PaidParentId, BeforePeriod);
        IncomeWindow(FreeParentId, BeforePeriod);
        PaidRevenue(2, 49000, Morning);
        Completed(StoryId, PaidChildId, Morning);
        Completed(ShareId, PaidChildId, Morning);               // con của chính tác giả
        Completed(ShareId + 1, SecondPaidChildId, Morning);     // gia đình khác

        var result = await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);

        Assert.Equal([(FreeParentId, 1), (CreatorId, 1)], result.Creators.Select(row => (row.CreatorUserId, row.ValidReads)));
        Assert.True(result.Creators.Sum(row => row.EarningsVnd) <= result.CreatorFundVnd);
        Assert.True(result.Creators.Single(row => row.CreatorUserId == FreeParentId).EarningsVnd > 0);
    }

    private void IncomeWindow(int userId, DateTime startsAt, DateTime? endsAt = null) => _store.Seed(new ParentIncomeWindow
    {
        UserId = userId, StartsAt = startsAt, EndsAt = endsAt
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnenrolledParent_DoesNotDiluteTheFund(bool accountDeleted)
    {
        PublishedStory(ShareId, FreeParentId, "Chưa đăng ký nhận thu nhập");
        PaidRevenue(2, 49000, Morning);
        Completed(StoryId, PaidChildId, Morning);
        Completed(ShareId, SecondPaidChildId, Morning);
        // Tài khoản đã xóa bị bộ lọc ẩn đi; lượt đọc cũ của họ không được coi như của Creator.
        _store.Items<UserAccount>().Single(user => user.Id == FreeParentId).IsDeleted = accountDeleted;

        var result = await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);

        Assert.Equal(1, result.TotalValidReads);
        var row = Assert.Single(result.Creators);
        Assert.True(result.CreatorFundVnd > 0);
        Assert.Equal((CreatorId, result.CreatorFundVnd), (row.CreatorUserId, row.EarningsVnd));
    }

    [Fact]
    public async Task EnrolledMidPeriod_CountsOnlyLaterReads_AndSplitsTheFundByThem()
    {
        PublishedStory(ShareId, FreeParentId, "Được duyệt giữa kỳ");
        IncomeWindow(FreeParentId, Morning);
        PaidRevenue(2, 49000, Morning);
        Completed(ShareId, PaidChildId, Morning.AddDays(-1));
        Completed(ShareId, PaidChildId, Morning.AddDays(1));
        Completed(StoryId, PaidChildId, Morning);

        var result = await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd);

        Assert.Equal([(FreeParentId, 1), (CreatorId, 1)], result.Creators.Select(row => (row.CreatorUserId, row.ValidReads)));
        Assert.All(result.Creators, row => Assert.Equal(result.CreatorFundVnd / 2, row.EarningsVnd));
    }

    [Fact]
    public async Task IncomeWindow_IncludesStartAndExcludesEnd()
    {
        PublishedStory(ShareId, FreeParentId, "Biên");
        IncomeWindow(FreeParentId, Morning, Morning.AddDays(2));
        Completed(ShareId, PaidChildId, Morning.AddTicks(-1));
        Completed(ShareId, SecondPaidChildId, Morning);
        Completed(ShareId, PaidChildId, Morning.AddDays(2).AddTicks(-1));
        Completed(ShareId, SecondPaidChildId, Morning.AddDays(2));

        Assert.Equal(2, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    /// <summary>Migration gỡ tính năng đặt UnpublishedAt và đóng khoảng nhận thu nhập cùng một mốc.</summary>
    [Fact]
    public async Task Reads_before_takedown_are_still_paid()
    {
        var share = PublishedStory(ShareId, FreeParentId, "Đã gỡ khi bỏ tính năng");
        share.IsPublished = false;
        share.UnpublishedAt = Morning.AddDays(1);
        IncomeWindow(FreeParentId, BeforePeriod, Morning.AddDays(1));
        PaidRevenue(2, 49000, Morning);
        Completed(ShareId, PaidChildId, Morning);
        Completed(ShareId, SecondPaidChildId, Morning.AddDays(2));

        var row = Assert.Single((await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).Creators);
        Assert.Equal((FreeParentId, 1), (row.CreatorUserId, row.ValidReads));
        Assert.True(row.EarningsVnd > 0);
    }

    [Fact]
    public async Task SuspendedGap_IsNotPaid_AfterResume()
    {
        PublishedStory(ShareId, FreeParentId, "Tạm dừng rồi mở lại");
        IncomeWindow(FreeParentId, BeforePeriod, Morning);
        IncomeWindow(FreeParentId, Morning.AddDays(4));
        foreach (var day in new[] { -1, 2, 5 }) Completed(ShareId, PaidChildId, Morning.AddDays(day));

        Assert.Equal(2, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Fact]
    public async Task AdjacentWindows_NeitherLoseNorDoubleCount()
    {
        PublishedStory(ShareId, FreeParentId, "Duyệt khi còn chuyển tiếp");
        IncomeWindow(FreeParentId, BeforePeriod, Morning);
        IncomeWindow(FreeParentId, Morning);
        foreach (var day in new[] { -1, 0, 1 }) Completed(ShareId, PaidChildId, Morning.AddDays(day));

        Assert.Equal(3, (await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).TotalValidReads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnpaidParentReads_DoNotUseUpDailyOrMonthlyLimits(bool daily)
    {
        PublishedStory(ShareId, FreeParentId, "Chưa đăng ký");
        Completed(ShareId, PaidChildId, Morning);
        Completed(StoryId, PaidChildId, Morning.AddHours(1));
        var sut = RevenueSut(PeriodEnd.AddDays(9), settings =>
        {
            if (daily) settings.ValidReadsPerChildPerDay = 1;
            else settings.ValidReadsPerFamilyPerMonth = 1;
        });

        var row = Assert.Single((await sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).Creators);
        Assert.Equal((CreatorId, 1), (row.CreatorUserId, row.ValidReads));
    }

    [Fact]
    public async Task ClosedPeriod_KeepsReadsAndMoney_AfterSuspension()
    {
        PublishedStory(ShareId, FreeParentId, "Bị tạm dừng sau khi chốt");
        Completed(ShareId, PaidChildId, Morning);
        ClosedPeriod(1, PeriodStart, PeriodEnd);
        _store.Seed(new CreatorBalanceEntry
        {
            CreatorUserId = FreeParentId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 11_500, EarningPeriodId = 1
        });
        IncomeWindow(FreeParentId, BeforePeriod, PeriodEnd.AddDays(5));
        var sut = RevenueSut(PeriodEnd.AddDays(9));

        var own = await sut.GetRevenueAsync(FreeParentId, PeriodStart, PeriodEnd, null);
        var admin = (await sut.GetAdminOverviewAsync(PeriodStart, PeriodEnd)).Creators.Single(row => row.CreatorUserId == FreeParentId);

        Assert.Equal((1, 11_500L), (own.MyValidReads, own.ClosedEarningsVnd));
        Assert.Equal((1, 11_500L), (admin.ValidReads, admin.ClosedEarningsVnd));
    }

    [Fact]
    public async Task Reading_ShowsViewsButNoValidReads_ForUnenrolledParent()
    {
        PublishedStory(ShareId, FreeParentId, "Chưa đăng ký");
        Completed(ShareId, PaidChildId, Morning);

        var result = await _sut.GetReadingAsync(FreeParentId, PeriodStart, PeriodEnd, null);

        Assert.Equal((1, 1, 0), (result.Views, result.CompletedReadings, result.ValidReads));
    }

    [Fact]
    public async Task UnapprovedParentShare_EarnsNothing()
    {
        var share = PublishedStory(ShareId, FreeParentId, "Chưa duyệt");
        share.IsPublished = false;
        share.PublishedAt = null;
        Completed(ShareId, PaidChildId, Morning);

        Assert.Empty((await _sut.GetPeriodEarningsAsync(PeriodStart, PeriodEnd)).Creators);
    }

    [Fact]
    public async Task AdminOverview_SeparatesParentAuthors_AndTotalsMatchDistributedMoney()
    {
        PublishedStory(ShareId, FreeParentId, "Bản chia sẻ");
        ClosedPeriod(1, PeriodStart, PeriodEnd, 88_500);
        _store.Seed(new CreatorBalanceEntry
        {
            CreatorUserId = FreeParentId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 11_500, EarningPeriodId = 1
        });

        var overview = await RevenueSut(PeriodEnd.AddDays(9)).GetAdminOverviewAsync(PeriodStart, PeriodEnd);

        Assert.Equal((2, 2, 1), (overview.TotalCreators, overview.ActiveCreators, overview.ParentAuthors));
        Assert.Equal(100_000, overview.ClosedEarningsVnd);
        Assert.Equal("User", overview.Creators.Single(row => row.CreatorUserId == FreeParentId).AccountRole);
        // Phụ huynh không có bản chia sẻ thì không có dòng nào.
        Assert.DoesNotContain(overview.Creators, row => row.CreatorUserId == PaidParentId);
    }

    [Fact]
    public async Task AdminOverview_ReportsTotalsAndEachCreator()
    {
        SeedFundAndReads();
        Opened(StoryId, FreeChildId, Morning);                            // lượt xem không hợp lệ
        _store.Seed(new ReadingProgress { ChildProfileId = PaidChildId, StoryId = StoryId, IsFavorited = true });
        _store.Seed(new ReadingProgress { ChildProfileId = PaidChildId, StoryId = OtherCreatorStoryId, IsFavorited = true });
        // Truyện tạo trong kỳ (chưa xuất bản) và trước kỳ.
        _store.Seed(new Story { Id = 300, AuthorUserId = CreatorId, Scope = StoryScope.Creator, Status = StoryStatus.Draft, CreatedAt = Morning });
        _store.Seed(new Story { Id = 301, AuthorUserId = OtherCreatorId, Scope = StoryScope.Creator, Status = StoryStatus.Draft, CreatedAt = BeforePeriod });
        // Truyện của phụ huynh không tính.
        _store.Seed(new Story { Id = 302, AuthorUserId = PaidParentId, Scope = StoryScope.Parent, CreatedAt = Morning });
        var partner = _store.Items<UserAccount>().Single(user => user.Id == OtherCreatorId);
        partner.CreatorTier = CreatorTier.Partner;
        _store.Seed(new UserAccount { Id = 52, Role = UserRole.ContentCreator, Status = AccountStatus.Suspended, Username = "idle" });
        _store.Seed(new UserAccount { Id = 53, Role = UserRole.ContentCreator, Status = AccountStatus.Active, IsDeleted = true });

        var result = await _sut.GetAdminOverviewAsync(PeriodStart, PeriodEnd);

        Assert.Equal((PeriodStart, PeriodEnd), (result.PeriodStart, result.PeriodEnd));
        Assert.Equal((3, 2, 1, 2), (result.TotalCreators, result.ActiveCreators, result.PartnerCreators, result.CreatorsWithActivity));
        Assert.Equal((1, 3, 8, 2, 7, 7), (result.StoriesCreated, result.PublishedStories, result.Views, result.Favorites,
            result.CompletedReadings, result.ValidReads));
        Assert.Equal((24600L, 24599L), (result.CreatorFundVnd, result.EstimatedEarningsVnd));
        // Thu nhập dự kiến cao nhất trước: 51 (4 × 24.600 ÷ 7 = 14.057), 50 (10.542), 52 (0).
        Assert.Equal(
            ["51:Partner:0:1:4:1:4:4:14057", "50:Standard:1:2:4:1:3:3:10542", "52:Standard:0:0:0:0:0:0:0"],
            result.Creators.Select(row =>
                $"{row.CreatorUserId}:{row.Tier}:{row.StoriesCreated}:{row.PublishedStories}:{row.Views}:{row.Favorites}:{row.CompletedReadings}:{row.ValidReads}:{row.EstimatedEarningsVnd}"));
        Assert.Equal("Suspended", result.Creators.Single(row => row.CreatorUserId == 52).Status);
    }

    [Fact]
    public async Task GetAdminOverviewAsync_RowEarnings_MatchCreatorRevenue()
    {
        SeedFundAndReads();
        var period = _store.Seed(new CreatorEarningPeriod
        {
            PeriodStart = PeriodStart, PeriodEnd = PeriodEnd, CreatorFundVnd = 24600
        });
        _store.Seed(new CreatorBalanceEntry
        {
            CreatorUserId = CreatorId, Type = CreatorBalanceEntryType.PeriodEarning,
            AmountVnd = 10542, EarningPeriodId = period.Id, ValidReads = 3
        });
        _store.Seed(new CreatorBalanceEntry
        {
            CreatorUserId = OtherCreatorId, Type = CreatorBalanceEntryType.PeriodEarning,
            AmountVnd = 14057, EarningPeriodId = period.Id, ValidReads = 4
        });

        var admin = await _sut.GetAdminOverviewAsync(PeriodStart, PeriodEnd);

        foreach (var creatorId in new[] { CreatorId, OtherCreatorId })
        {
            var personal = await _sut.GetRevenueAsync(creatorId, PeriodStart, PeriodEnd, null);
            var row = admin.Creators.Single(item => item.CreatorUserId == creatorId);
            Assert.Equal(personal.EstimatedEarningsVnd, row.EstimatedEarningsVnd);
            Assert.Equal(personal.ClosedEarningsVnd, row.ClosedEarningsVnd);
            Assert.Equal(personal.UnclosedEstimatedEarningsVnd, row.UnclosedEstimatedEarningsVnd);
        }

        Assert.Equal(PeriodEnd, admin.ClosedThrough);
    }

    [Fact]
    public async Task GetAdminOverviewAsync_FundMatchesRevenueStatistics()
    {
        SeedFundAndReads();

        var admin = await _sut.GetAdminOverviewAsync(PeriodStart, PeriodEnd);
        var revenue = await new RevenueStatisticsService(_store).GetAsync(PeriodStart, PeriodEnd);

        Assert.Equal(revenue.CreatorFundVnd, admin.CreatorFundVnd);
    }

    [Fact]
    public async Task AdminOverview_WithInvalidPeriod_Throws()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetAdminOverviewAsync(PeriodEnd, PeriodStart));
    }

    [Theory]
    [InlineData(PlanType.CreatorMonthly, PlanAudience.Creator, 0)]
    [InlineData(PlanType.Reading, PlanAudience.User, 1)]
    public async Task ValidRead_HomeCountsOnlyWithAParentPlan(PlanType type, PlanAudience audience, int expected)
    {
        _store.Seed(new SubscriptionPlan { Id = 7, Name = "Gói thử", PlanType = type, Audience = audience, PriceVnd = 129000 });
        _store.Seed(new UserSubscription
        {
            UserId = FreeParentId, PlanId = 7, PaymentId = 9900, Status = SubscriptionStatus.Active,
            StartAt = BeforePeriod, EndAt = PeriodEnd.AddDays(30)
        });
        Completed(StoryId, FreeChildId, Morning);

        Assert.Equal(expected, await ValidReadsAsync());
    }
}
