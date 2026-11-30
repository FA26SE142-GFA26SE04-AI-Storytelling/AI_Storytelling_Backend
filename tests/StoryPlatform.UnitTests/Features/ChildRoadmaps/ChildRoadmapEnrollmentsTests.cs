using Moq;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapEnrollmentsTests
{
    private readonly ChildRoadmapHarness _h = new();

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;

    private ChildRoadmapItem Add(int id, int storyId, ChildRoadmapItemStatus status, int enrollmentId = 1, int childId = Child)
    {
        var item = _h.AddItem(id, childId, storyId, status);
        item.EnrollmentId = enrollmentId;
        return item;
    }

    private Task Recompute(int childId = Child) =>
        ChildRoadmapEnrollments.RecomputeAsync(_h.UnitOfWork.Object, childId, CancellationToken.None);

    private ChildRoadmapEnrollment Enrollment(int id = 1) => _h.Enrollments.Single(e => e.Id == id);

    [Fact]
    public async Task OpenStep_MakesTheEnrollmentInProgressAndStampsStartedAtOnce()
    {
        _h.AddEnrollment(1, Child, 1);
        Add(1, 10, ChildRoadmapItemStatus.Open);
        Add(2, 11, ChildRoadmapItemStatus.Waiting);

        await Recompute();

        var enrollment = Enrollment();
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, enrollment.Status);
        var started = enrollment.StartedAt;
        Assert.NotNull(started);

        await Recompute();
        Assert.Equal(started, enrollment.StartedAt);
    }

    [Fact]
    public async Task OnlyWaitingSteps_AndNothingStartedYet_StaysNotStarted()
    {
        _h.AddEnrollment(1, Child, 1);
        Add(1, 10, ChildRoadmapItemStatus.Waiting);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted, Enrollment().Status);
        Assert.Null(Enrollment().StartedAt);
        _h.UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WaitingStepsAfterSomethingStarted_AreInProgress(bool hasStartedAt, bool hasCompletedStep)
    {
        _h.AddEnrollment(1, Child, 1, startedAt: hasStartedAt ? DateTime.UtcNow.AddHours(-2) : null);
        Add(1, 10, ChildRoadmapItemStatus.Waiting);
        if (hasCompletedStep)
        {
            Add(2, 11, ChildRoadmapItemStatus.Completed);
        }

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, Enrollment().Status);
        Assert.NotNull(Enrollment().StartedAt);
    }

    [Fact]
    public async Task NoLiveStepsAndAtLeastOneCompleted_IsCompleted_EvenWithSkippedAndRemovedSteps()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-1));
        Add(1, 10, ChildRoadmapItemStatus.Completed);
        Add(2, 11, ChildRoadmapItemStatus.Skipped);
        Add(3, 12, ChildRoadmapItemStatus.Removed);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, Enrollment().Status);
        Assert.NotNull(Enrollment().CompletedAt);
        Assert.Null(Enrollment().CancelledAt);
    }

    [Fact]
    public async Task NoLiveStepsAndNothingCompleted_IsCancelledBySystem()
    {
        _h.AddEnrollment(1, Child, 1);
        Add(1, 10, ChildRoadmapItemStatus.Removed);
        Add(2, 11, ChildRoadmapItemStatus.Skipped);

        await Recompute();

        var enrollment = Enrollment();
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, enrollment.Status);
        Assert.NotNull(enrollment.CancelledAt);
        Assert.Null(enrollment.CancelledByUserId);
        Assert.Null(enrollment.CompletedAt);
    }

    [Fact]
    public async Task FinishedEnrollmentsAndOtherChildrenAreNotTouched()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.Completed);
        _h.AddEnrollment(2, Child, 2, ChildRoadmapEnrollmentStatus.Cancelled);
        _h.AddEnrollment(3, OtherChild, 3);
        Add(1, 10, ChildRoadmapItemStatus.Open, enrollmentId: 1);
        Add(2, 11, ChildRoadmapItemStatus.Open, enrollmentId: 2);
        Add(3, 12, ChildRoadmapItemStatus.Open, enrollmentId: 3, childId: OtherChild);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, Enrollment(1).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, Enrollment(2).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted, Enrollment(3).Status);
    }

    [Fact]
    public async Task EachEnrollmentIsJudgedOnlyByItsOwnSteps()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddEnrollment(2, Child, 2);
        Add(1, 10, ChildRoadmapItemStatus.Open, enrollmentId: 1);
        Add(2, 11, ChildRoadmapItemStatus.Completed, enrollmentId: 2);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, Enrollment(1).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, Enrollment(2).Status);
    }

    [Fact]
    public async Task StepsWithoutEnrollment_AreIgnored()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, Enrollment().Status);
    }
}
