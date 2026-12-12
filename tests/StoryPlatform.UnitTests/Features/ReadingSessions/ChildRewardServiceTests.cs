using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset now)
    {
        _now = now;
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public class ChildRewardServiceTests
{
    // 10:00 giờ Việt Nam ngày 2026-10-22 (= 03:00 UTC).
    private static readonly DateTimeOffset Noon = new(2026, 10, 22, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 22);

    private readonly ReadingHarness _h = new();
    private readonly ManualTimeProvider _clock = new(Noon);
    private readonly ChildRewardService _sut;

    public ChildRewardServiceTests()
    {
        var media = new Mock<IMediaStorage>();
        media.Setup(m => m.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, TimeSpan _, CancellationToken _) => $"https://signed.test/{path}");
        _sut = new ChildRewardService(_h.UnitOfWork.Object, _clock, media.Object);
    }

    private ReadingSession Completed(int storyId = ReadingHarness.Story) =>
        _h.AddSession(SessionStatus.Completed, storyId: storyId);

    private Achievement Row() => _h.Achievements.Single(a => a.ChildProfileId == ReadingHarness.Child);

    // ---- OnStoryCompletedAsync ----

    [Fact]
    public async Task FirstCompletion_GivesTenExp_StartsStreak_AndAwardsFirstStoryBadge()
    {
        var session = Completed();

        var outcome = await _sut.OnStoryCompletedAsync(session, isRetake: false);

        Assert.Equal(10, outcome.ExpGained);
        Assert.Equal(new[] { BadgeCatalog.FirstStory }, outcome.NewBadgeCodes);
        Assert.Equal(10, Row().ExpTotal);
        Assert.Equal(1, Row().StreakDays);
        Assert.Equal(Today, Row().LastStreakDate);
        Assert.Contains(_h.Badges, b => b.BadgeCode == BadgeCatalog.FirstStory && b.ChildProfileId == ReadingHarness.Child);
        Assert.Contains(_h.Telemetry, t => t.EventType == TelemetryEventType.RewardGranted && t.ReadingSessionId == session.Id);
        Assert.Contains(_h.Telemetry, t => t.EventType == TelemetryEventType.BadgeUnlocked);
    }

    [Fact]
    public async Task Retake_GivesNoExp_ButStillCountsTheDayAndNeverRepeatsABadge()
    {
        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);
        _clock.Advance(TimeSpan.FromDays(1));

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: true);

        Assert.Equal(0, outcome.ExpGained);
        Assert.Empty(outcome.NewBadgeCodes);
        Assert.Equal(10, Row().ExpTotal);
        Assert.Equal(2, Row().StreakDays);
        Assert.Single(_h.Badges, b => b.BadgeCode == BadgeCatalog.FirstStory);
        Assert.Single(_h.Telemetry, t => t.EventType == TelemetryEventType.RewardGranted);
    }

    [Fact]
    public async Task SecondCompletionOnTheSameDay_DoesNotRaiseTheStreak()
    {
        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);
        _clock.Advance(TimeSpan.FromHours(2));

        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Equal(1, Row().StreakDays);
        Assert.Equal(20, Row().ExpTotal);
    }

    [Fact]
    public async Task MissingADay_ResetsTheStreakToOne()
    {
        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);
        _clock.Advance(TimeSpan.FromDays(2));

        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Equal(1, Row().StreakDays);
        Assert.Equal(Today.AddDays(2), Row().LastStreakDate);
    }

    [Fact]
    public async Task DayBoundaryFollowsVietnamTime_NotUtc()
    {
        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);   // 22/10 10:00 giờ VN
        _clock.Advance(TimeSpan.FromHours(15));                            // 23/10 01:00 giờ VN, vẫn 22/10 theo UTC

        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Equal(2, Row().StreakDays);
        Assert.Equal(Today.AddDays(1), Row().LastStreakDate);
    }

    [Theory]
    [InlineData(2, BadgeCatalog.Streak3)]
    [InlineData(6, BadgeCatalog.Streak7)]
    public async Task ReachingAStreakThreshold_AwardsItsBadge(int streakBefore, string expectedBadge)
    {
        _h.Achievements.Add(new Achievement
        {
            Id = 1, ChildProfileId = ReadingHarness.Child, StreakDays = streakBefore, LastStreakDate = Today.AddDays(-1)
        });

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Contains(expectedBadge, outcome.NewBadgeCodes);
        Assert.Equal(streakBefore + 1, Row().StreakDays);
    }

    [Fact]
    public async Task FiveDifferentCompletedStories_AwardBookworm_ButRepeatsOfOneStoryDoNot()
    {
        for (var storyId = 100; storyId < 103; storyId++)
        {
            _h.AddSession(SessionStatus.Completed, storyId: storyId);
        }

        _h.AddSession(SessionStatus.Completed, storyId: 100);   // đọc lại: vẫn 3 truyện khác nhau
        var fourth = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);   // truyện thứ 4
        Assert.DoesNotContain(BadgeCatalog.Bookworm, fourth.NewBadgeCodes);

        var fifth = await _sut.OnStoryCompletedAsync(Completed(storyId: 104), isRetake: false);   // truyện thứ 5

        Assert.Contains(BadgeCatalog.Bookworm, fifth.NewBadgeCodes);
    }

    [Fact]
    public async Task AnExistingBadge_IsNotAwardedTwice()
    {
        _h.Badges.Add(new Badge { Id = 1, ChildProfileId = ReadingHarness.Child, BadgeCode = BadgeCatalog.FirstStory, EarnedAt = DateTime.UtcNow });

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Empty(outcome.NewBadgeCodes);
        Assert.Single(_h.Badges);
    }

    [Fact]
    public async Task Rewards_BelongOnlyToTheCompletingChild()
    {
        _h.Achievements.Add(new Achievement { Id = 1, ChildProfileId = ReadingHarness.OtherChild, ExpTotal = 50 });

        await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Equal(50, _h.Achievements.Single(a => a.ChildProfileId == ReadingHarness.OtherChild).ExpTotal);
        Assert.Equal(10, Row().ExpTotal);
    }
    // ---- OnQuizAnsweredAsync ----

    [Fact]
    public async Task QuizFirstTimeCorrect_GivesTwoExp()
    {
        var session = Completed();

        var outcome = await _sut.OnQuizAnsweredAsync(session, firstTimeCorrect: true, perfectRunJustCompleted: false);

        Assert.Equal(2, outcome.ExpGained);
        Assert.Empty(outcome.NewBadgeCodes);
        Assert.Equal(2, Row().ExpTotal);
        Assert.Contains(_h.Telemetry, t => t.EventType == TelemetryEventType.RewardGranted);
    }

    [Fact]
    public async Task QuizNothingToReward_ChangesNothingAndCreatesNothing()
    {
        var session = Completed();

        var outcome = await _sut.OnQuizAnsweredAsync(session, firstTimeCorrect: false, perfectRunJustCompleted: false);

        Assert.Same(RewardOutcome.None, outcome);
        Assert.Empty(_h.Achievements);
        Assert.Empty(_h.Badges);
        Assert.Empty(_h.Telemetry);
    }

    [Fact]
    public async Task QuizPerfectRun_AwardsChampionOnce_EvenWithoutNewExp()
    {
        var session = Completed();

        var first = await _sut.OnQuizAnsweredAsync(session, firstTimeCorrect: false, perfectRunJustCompleted: true);
        var second = await _sut.OnQuizAnsweredAsync(session, firstTimeCorrect: false, perfectRunJustCompleted: true);

        Assert.Equal(new[] { BadgeCatalog.QuizChampion }, first.NewBadgeCodes);
        Assert.Empty(second.NewBadgeCodes);
        Assert.Single(_h.Badges, b => b.BadgeCode == BadgeCatalog.QuizChampion);
    }

    [Fact]
    public async Task QuizExp_AddsToTheExistingTotal()
    {
        _h.Achievements.Add(new Achievement { Id = 1, ChildProfileId = ReadingHarness.Child, ExpTotal = 30, StreakDays = 4, LastStreakDate = Today });

        await _sut.OnQuizAnsweredAsync(Completed(), firstTimeCorrect: true, perfectRunJustCompleted: false);

        Assert.Equal(32, Row().ExpTotal);
        Assert.Equal(4, Row().StreakDays);
    }

    // ---- GetSummaryAsync ----

    [Fact]
    public async Task Summary_ForAChildWithNothing_IsZeroWithAllBadgesUnearned()
    {
        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        Assert.Equal(0, summary.ExpTotal);
        Assert.Equal(0, summary.StreakDays);
        Assert.Equal(BadgeCatalog.Defaults.Select(b => b.Code), summary.Badges.Select(b => b.Code));
        Assert.All(summary.Badges, badge =>
        {
            Assert.False(badge.Earned);
            Assert.Null(badge.EarnedAt);
        });
    }

    [Theory]
    [InlineData(0, true)]    // hôm nay
    [InlineData(-1, true)]   // hôm qua: còn hiệu lực
    [InlineData(-2, false)]  // đã bỏ lỡ
    public async Task Summary_StreakIsOnlyShownWhileStillAlive(int daysAgo, bool alive)
    {
        _h.Achievements.Add(new Achievement
        {
            Id = 1, ChildProfileId = ReadingHarness.Child, ExpTotal = 40, StreakDays = 5, LastStreakDate = Today.AddDays(daysAgo)
        });

        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        Assert.Equal(40, summary.ExpTotal);
        Assert.Equal(alive ? 5 : 0, summary.StreakDays);
    }

    [Fact]
    public async Task Summary_MarksEarnedBadges_AndIgnoresOtherChildrenAndUnknownCodes()
    {
        var earnedAt = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        _h.Badges.Add(new Badge { Id = 1, ChildProfileId = ReadingHarness.Child, BadgeCode = BadgeCatalog.Bookworm, EarnedAt = earnedAt });
        _h.Badges.Add(new Badge { Id = 2, ChildProfileId = ReadingHarness.OtherChild, BadgeCode = BadgeCatalog.FirstStory, EarnedAt = earnedAt });
        _h.Badges.Add(new Badge { Id = 3, ChildProfileId = ReadingHarness.Child, BadgeCode = "FAST_READER", EarnedAt = earnedAt });

        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        var bookworm = summary.Badges.Single(b => b.Code == BadgeCatalog.Bookworm);
        Assert.True(bookworm.Earned);
        Assert.Equal(earnedAt, bookworm.EarnedAt);
        Assert.False(summary.Badges.Single(b => b.Code == BadgeCatalog.FirstStory).Earned);
        Assert.Equal(BadgeCatalog.Defaults.Count, summary.Badges.Count);
    }
    // ---- Sổ tay, lộ trình ----

    [Fact]
    public async Task WordCollected_GivesOneExp_KeepsStreak_AndLogsTheReward()
    {
        var session = Completed();

        var outcome = await _sut.OnWordCollectedAsync(session, wordsInNotebook: 1);

        Assert.Equal(1, outcome.ExpGained);
        Assert.Empty(outcome.NewBadgeCodes);
        Assert.Equal(1, Row().ExpTotal);
        Assert.Equal(0, Row().StreakDays);
        Assert.Null(Row().LastStreakDate);
        Assert.Contains(_h.Telemetry, t => t.EventType == TelemetryEventType.RewardGranted && t.ReadingSessionId == session.Id);
    }

    [Fact]
    public async Task WordCollected_AtFifty_AwardsWordCollectorOnlyOnce()
    {
        var session = Completed();

        var atFifty = await _sut.OnWordCollectedAsync(session, wordsInNotebook: 50);
        var atFiftyOne = await _sut.OnWordCollectedAsync(session, wordsInNotebook: 51);

        Assert.Equal(new[] { BadgeCatalog.WordCollector50 }, atFifty.NewBadgeCodes);
        Assert.Empty(atFiftyOne.NewBadgeCodes);
        Assert.Single(_h.Badges, b => b.BadgeCode == BadgeCatalog.WordCollector50);
    }

    [Fact]
    public async Task RoadmapFinished_AwardsTheBadgeOnce_WithoutExp()
    {
        var session = Completed();

        var first = await _sut.OnRoadmapFinishedAsync(session);
        var second = await _sut.OnRoadmapFinishedAsync(session);

        Assert.Equal(0, first.ExpGained);
        Assert.Equal(new[] { BadgeCatalog.RoadmapFinisher }, first.NewBadgeCodes);
        Assert.Empty(second.NewBadgeCodes);
        Assert.Empty(_h.Achievements);
        Assert.Single(_h.Telemetry, t => t.EventType == TelemetryEventType.BadgeUnlocked);
    }

    // ---- Knowledge tree ----

    private void HasExp(int exp) =>
        _h.Achievements.Add(new Achievement { Id = 1, ChildProfileId = ReadingHarness.Child, ExpTotal = exp });

    private KnowledgeTree Tree() => _h.KnowledgeTrees.Single(t => t.ChildProfileId == ReadingHarness.Child);

    [Fact]
    public async Task Summary_WithoutTree_ShowsASeedAndAllExpReadyToWater()
    {
        HasExp(45);

        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        Assert.Equal(KnowledgeTreePolicy.Seed, summary.KnowledgeTree.Stage);
        Assert.Equal("Hạt", summary.KnowledgeTree.StageName);
        Assert.Equal(0, summary.KnowledgeTree.CurrentTreeExp);
        Assert.Equal(45, summary.KnowledgeTree.ExpToWater);
        Assert.Equal(30, summary.KnowledgeTree.NextStageAt);
        Assert.Empty(_h.KnowledgeTrees);
    }

    [Fact]
    public async Task Water_PoursAllUnwateredExp_AndNeverLowersTotalExp()
    {
        HasExp(45);

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(45, result.ExpPoured);
        Assert.Equal(KnowledgeTreePolicy.Seed, result.PreviousStage);
        Assert.Equal(KnowledgeTreePolicy.Sprout, result.Tree.Stage);
        Assert.Equal(0, result.Tree.ExpToWater);
        Assert.False(result.NewTreePlanted);
        Assert.Equal(45, Tree().ExpInvested);
        Assert.Equal(45, Tree().CurrentTreeExp);
        Assert.NotNull(Tree().LastWateredAt);
        Assert.Equal(45, _h.Achievements.Single().ExpTotal);
        _h.UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Water_OnlyPoursExpEarnedSinceTheLastWatering()
    {
        HasExp(60);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 1, ChildProfileId = ReadingHarness.Child, ExpInvested = 40, CurrentTreeExp = 40 });

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(20, result.ExpPoured);
        Assert.Equal(KnowledgeTreePolicy.Sprout, result.PreviousStage);
        Assert.Equal(60, Tree().CurrentTreeExp);
        Assert.Single(_h.KnowledgeTrees);
    }

    [Fact]
    public async Task Water_StopsAtFlowering_AndKeepsTheRestForTheNextTree()
    {
        HasExp(520);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 1, ChildProfileId = ReadingHarness.Child, ExpInvested = 480, CurrentTreeExp = 480 });

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(20, result.ExpPoured);
        Assert.Equal(KnowledgeTreePolicy.Flowering, result.Tree.Stage);
        Assert.Null(result.Tree.NextStageAt);
        Assert.Equal(20, result.Tree.ExpToWater);
        Assert.False(result.NewTreePlanted);
        Assert.Equal(0, Tree().FloweredTreeCount);
    }

    [Fact]
    public async Task Water_AFloweringTree_MovesItToTheGardenAndPlantsANewSeed()
    {
        HasExp(520);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 1, ChildProfileId = ReadingHarness.Child, ExpInvested = 500, CurrentTreeExp = 500 });

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.True(result.NewTreePlanted);
        Assert.Equal(KnowledgeTreePolicy.Flowering, result.PreviousStage);
        Assert.Equal(20, result.ExpPoured);
        Assert.Equal(1, Tree().FloweredTreeCount);
        Assert.Equal(20, Tree().CurrentTreeExp);
        Assert.Equal(520, Tree().ExpInvested);
        Assert.Equal(KnowledgeTreePolicy.Seed, result.Tree.Stage);
        Assert.Equal(1, result.Tree.FloweredTreeCount);
    }

    [Fact]
    public async Task Water_AFloweringTreeWithNothingToWater_StaysFlowering()
    {
        HasExp(500);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 1, ChildProfileId = ReadingHarness.Child, ExpInvested = 500, CurrentTreeExp = 500 });

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(0, result.ExpPoured);
        Assert.False(result.NewTreePlanted);
        Assert.Equal(KnowledgeTreePolicy.Flowering, result.Tree.Stage);
        Assert.Equal(0, Tree().FloweredTreeCount);
    }

    [Fact]
    public async Task Water_WithNothingToWater_ChangesNothing()
    {
        HasExp(30);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 1, ChildProfileId = ReadingHarness.Child, ExpInvested = 30, CurrentTreeExp = 30 });

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(0, result.ExpPoured);
        Assert.Equal(KnowledgeTreePolicy.Sprout, result.Tree.Stage);
        Assert.Null(Tree().LastWateredAt);
        _h.UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Water_WithoutAnyExp_CreatesNoTree()
    {
        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(0, result.ExpPoured);
        Assert.Equal(KnowledgeTreePolicy.Seed, result.Tree.Stage);
        Assert.Empty(_h.KnowledgeTrees);
    }

    [Fact]
    public async Task Water_InvestedAboveTotal_NeverShowsNegativeExpToWater()
    {
        HasExp(10);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 1, ChildProfileId = ReadingHarness.Child, ExpInvested = 40, CurrentTreeExp = 40 });

        var result = await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(0, result.ExpPoured);
        Assert.Equal(0, result.Tree.ExpToWater);
    }

    [Fact]
    public async Task Water_DoesNotTouchAnotherChildsTree()
    {
        HasExp(40);
        _h.KnowledgeTrees.Add(new KnowledgeTree { Id = 9, ChildProfileId = ReadingHarness.OtherChild, ExpInvested = 10, CurrentTreeExp = 10 });

        await _sut.WaterKnowledgeTreeAsync(ReadingHarness.Child);

        Assert.Equal(10, _h.KnowledgeTrees.Single(t => t.ChildProfileId == ReadingHarness.OtherChild).CurrentTreeExp);
        Assert.Equal(40, Tree().CurrentTreeExp);
    }


    private BadgeDefinition Define(string code, BadgeCriteriaType type, int threshold,
        BadgeDefinitionStatus status = BadgeDefinitionStatus.Active, int displayOrder = 100)
    {
        var row = new BadgeDefinition
        {
            Id = _h.BadgeDefinitions.Max(d => d.Id) + 1, Code = code, Name = code, Description = "d",
            HowToEarn = "h", IconUrl = $"badge-icons/{code}.png", CriteriaType = type,
            Threshold = threshold, DisplayOrder = displayOrder, Status = status
        };
        _h.BadgeDefinitions.Add(row);
        return row;
    }

    [Fact]
    public async Task ApprovedBadge_IsAwardedWhenThresholdReached()
    {
        Define("TWO_STORIES", BadgeCriteriaType.StoriesCompleted, 2);

        var first = await _sut.OnStoryCompletedAsync(Completed(storyId: 1), isRetake: false);
        var second = await _sut.OnStoryCompletedAsync(Completed(storyId: 2), isRetake: false);

        Assert.DoesNotContain("TWO_STORIES", first.NewBadgeCodes);
        Assert.Contains("TWO_STORIES", second.NewBadgeCodes);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.Draft)]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task NonActiveBadge_IsNeverAwarded(BadgeDefinitionStatus status)
    {
        Define("ONE_STORY_X", BadgeCriteriaType.StoriesCompleted, 1, status);

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.DoesNotContain("ONE_STORY_X", outcome.NewBadgeCodes);
        Assert.DoesNotContain(_h.Badges, b => b.BadgeCode == "ONE_STORY_X");
    }

    [Fact]
    public async Task RetiredDefaultBadge_StopsBeingAwarded()
    {
        _h.BadgeDefinitions.Single(d => d.Code == BadgeCatalog.FirstStory).Status = BadgeDefinitionStatus.Retired;

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Empty(outcome.NewBadgeCodes);
    }

    [Fact]
    public async Task Summary_ShowsActiveAndEarnedRetired_HidesDraftAndUnearnedRetired_InDisplayOrder()
    {
        Define("DRAFT_X", BadgeCriteriaType.StreakDays, 2, BadgeDefinitionStatus.Draft, displayOrder: 0);
        Define("RETIRED_EARNED", BadgeCriteriaType.StreakDays, 30, BadgeDefinitionStatus.Retired, displayOrder: 0);
        Define("RETIRED_UNEARNED", BadgeCriteriaType.StreakDays, 31, BadgeDefinitionStatus.Retired, displayOrder: 0);
        _h.Badges.Add(new Badge { Id = 99, ChildProfileId = ReadingHarness.Child, BadgeCode = "RETIRED_EARNED", EarnedAt = DateTime.UtcNow });

        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        var codes = summary.Badges.Select(b => b.Code).ToList();
        Assert.Equal("RETIRED_EARNED", codes[0]);
        Assert.Equal(8, codes.Count);
        Assert.DoesNotContain("DRAFT_X", codes);
        Assert.DoesNotContain("RETIRED_UNEARNED", codes);
        var retired = summary.Badges[0];
        Assert.True(retired.Earned);
        Assert.Equal("h", retired.HowToEarn);
        Assert.Equal("https://signed.test/badge-icons/RETIRED_EARNED.png", retired.IconUrl);
    }

    [Fact]
    public async Task Summary_NeverShowsIconOutsideMediaStore()
    {
        Define("EXTERNAL_ICON", BadgeCriteriaType.StreakDays, 30).IconUrl = "https://evil.test/swap-me.png";

        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        Assert.Null(summary.Badges.Single(b => b.Code == "EXTERNAL_ICON").IconUrl);
    }
}

/// <summary>Bé nhận huy hiệu thì báo chủ hồ sơ; phụ huynh xem được huy hiệu của con.</summary>
public class ChildRewardParentTests
{
    private const int OwnerId = 7;
    private readonly ReadingHarness _h = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly Mock<INotificationRealtimePublisher> _publisher = new();
    private readonly Mock<IChildProfileAccessGuard> _guard = new();
    private readonly ChildRewardService _sut;

    public ChildRewardParentTests()
    {
        _h.AddUser(OwnerId);
        _notifications.Setup(n => n.CreateStoredAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int user, NotificationType type, string? payload, CancellationToken _) =>
                new NotificationDto { Type = type.ToString(), Payload = payload });
        _sut = new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System, null, _notifications.Object, _publisher.Object, _guard.Object);
    }

    [Fact]
    public async Task EarningABadge_StoresOneNoticeForTheOwner_AndPublishesOnlyAfterCommit()
    {
        var outcome = await _sut.OnStoryCompletedAsync(_h.AddSession(SessionStatus.Completed), isRetake: false);

        Assert.Equal(new[] { BadgeCatalog.FirstStory }, outcome.NewBadgeCodes);
        _notifications.Verify(n => n.CreateStoredAsync(OwnerId, NotificationType.ChildBadgeEarned,
            It.Is<string?>(p => PayloadIs(p, ReadingHarness.Child, "Bé", BadgeCatalog.FirstStory, "Truyện đầu tiên")),
            It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.Verify(p => p.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);

        await _sut.PublishBadgeNoticesAsync();
        await _sut.PublishBadgeNoticesAsync();

        _publisher.Verify(p => p.PublishAsync(OwnerId, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static bool PayloadIs(string? payload, int childId, string nickname, string code, string name)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(payload!);
        var root = doc.RootElement;
        return root.GetProperty("childProfileId").GetInt32() == childId
               && root.GetProperty("nickname").GetString() == nickname
               && root.GetProperty("badgeCode").GetString() == code
               && root.GetProperty("badgeName").GetString() == name;
    }

    [Fact]
    public async Task NoNewBadge_NoNotice()
    {
        await _sut.OnStoryCompletedAsync(_h.AddSession(SessionStatus.Completed), isRetake: false);
        _notifications.Invocations.Clear();

        var outcome = await _sut.OnStoryCompletedAsync(_h.AddSession(SessionStatus.Completed), isRetake: true);

        Assert.Empty(outcome.NewBadgeCodes);
        _notifications.Verify(n => n.CreateStoredAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InactiveOwner_GetsNoNotice_ButBadgeIsStillAwarded()
    {
        _h.Users.Single(u => u.Id == OwnerId).Status = AccountStatus.Suspended;

        var outcome = await _sut.OnStoryCompletedAsync(_h.AddSession(SessionStatus.Completed), isRetake: false);

        Assert.Equal(new[] { BadgeCatalog.FirstStory }, outcome.NewBadgeCodes);
        _notifications.Verify(n => n.CreateStoredAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OwnerSeesEarnedAndNotYetEarnedBadges()
    {
        _h.Badges.Add(new Badge { Id = 50, ChildProfileId = ReadingHarness.Child, BadgeCode = BadgeCatalog.FirstStory, EarnedAt = DateTime.UtcNow });

        var badges = await _sut.GetBadgesForOwnerAsync(OwnerId, ReadingHarness.Child);

        _guard.Verify(g => g.EnsureOwnerAsync(ReadingHarness.Child, OwnerId, It.IsAny<CancellationToken>()), Times.Once);
        Assert.True(badges.Single(b => b.Code == BadgeCatalog.FirstStory).Earned);
        Assert.Contains(badges, b => !b.Earned);
    }

    [Fact]
    public async Task NonOwner_IsRejectedByTheGuard()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(ReadingHarness.Child, 999, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetBadgesForOwnerAsync(999, ReadingHarness.Child));
    }
}
