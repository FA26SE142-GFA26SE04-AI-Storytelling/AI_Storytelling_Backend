using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapEnrollmentServiceTests
{
    private readonly ChildRoadmapHarness _h = new();
    private readonly ChildRoadmapEnrollmentService _sut;

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;
    private const int Owner = ChildRoadmapHarness.ParentId;
    private const int Stranger = ChildRoadmapHarness.StrangerId;

    public ChildRoadmapEnrollmentServiceTests()
    {
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        _sut = new ChildRoadmapEnrollmentService(
            _h.UnitOfWork.Object,
            new ChildProfileAccessGuard(_h.UnitOfWork.Object),
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);
    }

    private ChildRoadmapEnrollment Seed(int roadmapId = 1, ChildRoadmapEnrollmentStatus status = ChildRoadmapEnrollmentStatus.InProgress)
    {
        var roadmap = _h.AddTemplate(roadmapId, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published, 10, 11, 12);
        roadmap.TargetAge = 7;
        roadmap.Domain = SkillDomain.Thinking;
        roadmap.OutcomeGoal = "Mục tiêu";
        _h.RoadmapSkills.Add(new ReadingRoadmapSkill { Id = roadmapId, ReadingRoadmapId = roadmapId, SkillCode = "Sequencing" });
        return _h.AddEnrollment(roadmapId, Child, roadmapId, status, DateTime.UtcNow.AddDays(-2));
    }

    private ChildRoadmapItem Step(int id, int storyId, ChildRoadmapItemStatus status, int enrollmentId = 1, int childId = Child)
    {
        var item = _h.AddItem(id, childId, storyId, status);
        item.EnrollmentId = enrollmentId;
        item.Phase = RoadmapPhase.Practice;
        item.FocusInteractionType = ListeningInteractionType.EventOrdering;
        return item;
    }

    [Fact]
    public async Task List_ReturnsProgressSkillsAndCounts_NewestFirst()
    {
        Seed(1);
        Seed(2, ChildRoadmapEnrollmentStatus.Completed).EnrolledAt = DateTime.UtcNow;
        Step(1, 10, ChildRoadmapItemStatus.Completed);
        Step(2, 11, ChildRoadmapItemStatus.Open);
        Step(3, 12, ChildRoadmapItemStatus.Skipped);
        Step(4, 13, ChildRoadmapItemStatus.Removed);

        var list = await _sut.ListAsync(Owner, Child, null);

        Assert.Equal([2, 1], list.Select(e => e.Id));
        var first = list.Single(e => e.Id == 1);
        Assert.Equal("InProgress", first.Status);
        Assert.Equal((1, 7, 1), (first.RoadmapId, first.TargetAge!.Value, first.Skills.Count));
        Assert.Equal("Thinking", first.Domain!.Code);
        Assert.Equal("Mục tiêu", first.OutcomeGoal);
        Assert.Equal((2, 1, 1, 1), (first.TotalCount, first.CompletedCount, first.SkippedCount, first.RemovedCount));
    }

    [Fact]
    public async Task List_FiltersByStatusCaseInsensitively_AndRejectsUnknownStatus()
    {
        Seed(1);
        Seed(2, ChildRoadmapEnrollmentStatus.Cancelled);

        var cancelled = await _sut.ListAsync(Owner, Child, "cancelled");
        Assert.Equal([2], cancelled.Select(e => e.Id));

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(Owner, Child, "Nope"));
        Assert.Equal("Trạng thái không hợp lệ.", ex.Message);
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(Owner, Child, "2"));
    }

    [Fact]
    public async Task Get_ReturnsStoriesWithPhaseAndFocus_AndOtherChildsEnrollmentIsNotFound()
    {
        Seed(1);
        Step(1, 10, ChildRoadmapItemStatus.Open);
        _h.AddEnrollment(5, OtherChild, 1);

        var detail = await _sut.GetAsync(Owner, Child, 1);

        var story = Assert.Single(detail.Stories);
        Assert.Equal(("Open", "Practice", "EventOrdering", 10), (story.Status, story.Phase, story.FocusInteractionType, story.StoryId));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(Owner, Child, 5));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(Owner, Child, 999));
    }

    [Fact]
    public async Task OnlyTheProfileOwnerCanListGetOrCancel()
    {
        Seed(1);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListAsync(Stranger, Child, null));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetAsync(Stranger, Child, 1));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.CancelAsync(Stranger, Child, 1));
    }

    [Fact]
    public async Task Cancel_RemovesUnreadStepsKeepsReadOnes_AndRecordsWhoCancelled()
    {
        Seed(1);
        Step(1, 10, ChildRoadmapItemStatus.Completed);
        Step(2, 11, ChildRoadmapItemStatus.Open);
        Step(3, 12, ChildRoadmapItemStatus.Waiting);

        var detail = await _sut.CancelAsync(Owner, Child, 1);

        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, enrollment.Status);
        Assert.Equal(Owner, enrollment.CancelledByUserId);
        Assert.NotNull(enrollment.CancelledAt);
        Assert.Equal(ChildRoadmapItemStatus.Completed, _h.Items.Single(i => i.Id == 1).Status);
        Assert.All(_h.Items.Where(i => i.Id is 2 or 3), i =>
        {
            Assert.Equal(ChildRoadmapItemStatus.Removed, i.Status);
            Assert.Equal(Owner, i.RemovedByUserId);
        });
        Assert.Equal("Cancelled", detail.Status);
        Assert.Equal((1, 1, 0, 2), (detail.TotalCount, detail.CompletedCount, detail.SkippedCount, detail.RemovedCount));
        _h.UnitOfWork.Verify(u => u.AcquireTransactionLockAsync(-Child, It.IsAny<CancellationToken>()), Times.Once);
        _h.Audit.Verify(a => a.LogAsync(
            Owner, "ChildRoadmapEnrollmentCancelled", nameof(ChildRoadmapEnrollment), 1,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancel_OpensTheNextStageOfAnotherEnrollment()
    {
        Seed(1);
        Seed(2, ChildRoadmapEnrollmentStatus.NotStarted);
        Step(1, 10, ChildRoadmapItemStatus.Open, enrollmentId: 1);
        Step(2, 11, ChildRoadmapItemStatus.Waiting, enrollmentId: 2);

        await _sut.CancelAsync(Owner, Child, 1);

        Assert.Equal(ChildRoadmapItemStatus.Open, _h.Items.Single(i => i.Id == 2).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, _h.Enrollments.Single(e => e.Id == 2).Status);
    }

    [Theory]
    [InlineData(ChildRoadmapEnrollmentStatus.Completed)]
    [InlineData(ChildRoadmapEnrollmentStatus.Cancelled)]
    public async Task Cancel_FinishedEnrollment_IsConflict(ChildRoadmapEnrollmentStatus status)
    {
        Seed(1, status);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.CancelAsync(Owner, Child, 1));

        Assert.Equal("Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa.", ex.Message);
    }
}
