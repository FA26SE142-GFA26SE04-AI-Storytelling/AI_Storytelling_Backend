using Moq;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapProgressRecorderTests
{
    private readonly ChildRoadmapHarness _h = new();
    private readonly Mock<IChildRewardService> _rewards = new();
    private readonly ChildRoadmapProgressRecorder _sut;

    private const int Child = ChildRoadmapHarness.Child;

    public ChildRoadmapProgressRecorderTests()
    {
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        _rewards.Setup(r => r.OnRoadmapFinishedAsync(It.IsAny<ReadingSession>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RewardOutcome(0, new[] { BadgeCatalog.RoadmapFinisher }));
        _sut = new ChildRoadmapProgressRecorder(
            _h.UnitOfWork.Object,
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object,
            _rewards.Object);
    }

    private ReadingSession Session(int storyId, SessionStatus status = SessionStatus.Completed)
    {
        var session = new ReadingSession
        {
            Id = 1,
            ChildProfileId = Child,
            StoryId = storyId,
            Status = status,
            StartedAt = DateTime.UtcNow.AddMinutes(-10),
            CompletedAt = status == SessionStatus.Completed ? DateTime.UtcNow : null
        };
        _h.Sessions.Add(session);
        return session;
    }

    private ChildRoadmapItem Item(int id) => _h.Items.Single(item => item.Id == id);

    [Fact]
    public async Task CompletingTheLastStepOfAnEnrollment_CompletesTheEnrollment_WithoutNeedingAScore()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-1));
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open).EnrollmentId = 1;
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, enrollment.Status);
        Assert.NotNull(enrollment.CompletedAt);
    }

    [Fact]
    public async Task CompletingOneStep_KeepsTheEnrollmentInProgressWhileAnotherStepRemains()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open).EnrollmentId = 1;
        _h.AddItem(2, Child, 11, ChildRoadmapItemStatus.Waiting).EnrollmentId = 1;
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, Assert.Single(_h.Enrollments).Status);
        Assert.Equal(ChildRoadmapItemStatus.Open, _h.Items.Single(item => item.Id == 2).Status);
    }

    [Fact]
    public async Task CompletedSession_CompletesAndLinksOpenStepThenOpensNext()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        _h.AddItem(2, Child, 11, ChildRoadmapItemStatus.Waiting);
        var session = Session(10);

        var result = await _sut.RecordSessionCompletedAsync(1, false);

        Assert.Equal(1, result!.Step.Id);
        Assert.Empty(result.NewBadgeCodes);
        _rewards.Verify(r => r.OnRoadmapFinishedAsync(It.IsAny<ReadingSession>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(ChildRoadmapItemStatus.Completed, Item(1).Status);
        Assert.Equal(1, session.ChildRoadmapItemId);
        Assert.Equal(ChildRoadmapItemStatus.Open, Item(2).Status);
    }

    [Fact]
    public async Task CompletedSession_TakesPerChildTransactionLock()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        _h.UnitOfWork.Verify(x => x.AcquireTransactionLockAsync(-Child, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompletedSession_StepDeletedAfterLock_ReturnsNullWithoutRollingBackCallerTransaction()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open).IsDeleted = true;
        Session(10);

        Assert.Null(await _sut.RecordSessionCompletedAsync(1, false));

        _h.UnitOfWork.Verify(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _h.UnitOfWork.Verify(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OutOfTurnStory_CompletesWaitingStepWithoutChangingOpenStep()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        _h.AddItem(2, Child, 12, ChildRoadmapItemStatus.Waiting);
        Session(12);

        await _sut.RecordSessionCompletedAsync(1, false);

        Assert.Equal(ChildRoadmapItemStatus.Open, Item(1).Status);
        Assert.Equal(ChildRoadmapItemStatus.Completed, Item(2).Status);
    }

    [Fact]
    public async Task StageWithTwoStories_NextStageOpensOnlyAfterBoth()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open, position: 1);
        _h.AddItem(2, Child, 11, ChildRoadmapItemStatus.Open, position: 1);
        _h.AddItem(3, Child, 12, ChildRoadmapItemStatus.Waiting, position: 2);
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        Assert.Equal(ChildRoadmapItemStatus.Waiting, Item(3).Status);
    }

    [Fact]
    public async Task OutOfTurnStory_JoinsTheCurrentStageAndLaterStagesCloseUp()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open, position: 1);
        _h.AddItem(2, Child, 12, ChildRoadmapItemStatus.Waiting, position: 2);
        _h.AddItem(3, Child, 13, ChildRoadmapItemStatus.Waiting, position: 3);
        Session(12);

        await _sut.RecordSessionCompletedAsync(1, false);

        Assert.Equal(1, Item(2).Position);
        Assert.Equal(2, Item(3).Position);
    }

    [Fact]
    public async Task LastStep_NotifiesOwnerOnly()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        Session(10);

        var result = await _sut.RecordSessionCompletedAsync(1, false);

        _h.Notifications.Verify(n => n.CreateAsync(
            ChildRoadmapHarness.ParentId, NotificationType.RoadmapCompleted,
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _rewards.Verify(r => r.OnRoadmapFinishedAsync(
            It.Is<ReadingSession>(s => s.ChildProfileId == Child), It.IsAny<CancellationToken>()), Times.Once);
        _rewards.Verify(r => r.PublishBadgeNoticesAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(new[] { BadgeCatalog.RoadmapFinisher }, result!.NewBadgeCodes);
    }

    [Fact]
    public async Task RetakeSession_IsIgnored()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        var session = Session(10);

        Assert.Null(await _sut.RecordSessionCompletedAsync(1, true));
        Assert.Equal(ChildRoadmapItemStatus.Open, Item(1).Status);
        _rewards.VerifyNoOtherCalls();
        Assert.Null(session.ChildRoadmapItemId);
    }

    [Theory]
    [InlineData(SessionStatus.Started)]
    [InlineData(SessionStatus.Reading)]
    [InlineData(SessionStatus.Abandoned)]
    public async Task IncompleteSession_IsIgnored(SessionStatus status)
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        Session(10, status);
        Assert.Null(await _sut.RecordSessionCompletedAsync(1, false));
    }

    [Fact]
    public async Task SuccessfulCompletion_WritesAuditAndCommits()
    {
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        _h.Audit.Verify(a => a.LogAsync(
            null, "ChildRoadmapStepCompleted", nameof(ChildRoadmapItem), 1,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PinnedEditorStep_IsNotCompletedByASessionOfAnotherConfirmation()
    {
        _h.AddEditorStory(20);
        _h.AddItem(1, Child, 20, ChildRoadmapItemStatus.Open).FamilyConfirmationId = 5;
        var session = Session(20);
        session.FamilyConfirmationId = 6;

        Assert.Null(await _sut.RecordSessionCompletedAsync(session.Id, false));
        Assert.Equal(ChildRoadmapItemStatus.Open, Item(1).Status);
    }

    [Fact]
    public async Task PinnedEditorStep_IsCompletedByASessionOfTheSameConfirmation()
    {
        _h.AddEditorStory(20);
        _h.AddItem(1, Child, 20, ChildRoadmapItemStatus.Open).FamilyConfirmationId = 5;
        var session = Session(20);
        session.FamilyConfirmationId = 5;

        Assert.NotNull(await _sut.RecordSessionCompletedAsync(session.Id, false));
        Assert.Equal(ChildRoadmapItemStatus.Completed, Item(1).Status);
    }
}
