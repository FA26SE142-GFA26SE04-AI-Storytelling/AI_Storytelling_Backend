using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>Report 5 gap cases for ChildReadingService: missing sessions and sessions without a readable version.</summary>
public class ChildReadingServiceGapTests
{
    private const string MissingSessionMessage = "Không tìm thấy Phiên đọc với mã định danh [999].";
    private readonly ReadingHarness _h = new();
    private readonly ChildReadingService _sut;

    public ChildReadingServiceGapTests()
    {
        var eligibility = new Mock<IChildRoadmapEligibility>();
        eligibility.Setup(e => e.EvaluateAsync(It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChildRoadmapSkipReason?)null);
        var rewards = new Mock<IChildRewardService>();
        rewards.Setup(r => r.OnStoryCompletedAsync(It.IsAny<ReadingSession>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RewardOutcome.None);
        _sut = new ChildReadingService(_h.UnitOfWork.Object, eligibility.Object, new Mock<IChildRoadmapProgressRecorder>().Object, rewards.Object);
    }

    [Fact]
    public async Task Gap_GetSignal_UnknownSession_ThrowsNotFound()
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetSignalAsync(ReadingHarness.Child, 999));

        Assert.Equal(MissingSessionMessage, error.Message);
    }

    [Fact]
    public async Task Gap_LogEvent_UnknownSession_ThrowsNotFound()
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.LogEventAsync(ReadingHarness.Child, 999,
            new ReadingEventRequestDto { EventType = "PageCompleted" }));

        Assert.Equal(MissingSessionMessage, error.Message);
        Assert.Empty(_h.Telemetry);
    }

    [Fact]
    public async Task Gap_GetContent_SessionWithoutVersion_ThrowsForbidden()
    {
        var session = _h.AddSession();
        session.StoryVersionId = null;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetContentAsync(ReadingHarness.Child, session.Id));

        Assert.Equal(ChildReadingPolicy.StoryUnavailableMessage, error.Message);
    }

    [Fact]
    public async Task Gap_SaveProgress_SessionWithoutVersion_ThrowsForbiddenAndRollsBack()
    {
        var session = _h.AddSession();
        session.StoryVersionId = null;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.SaveProgressAsync(ReadingHarness.Child, session.Id,
            new SaveProgressRequestDto { Page = 1, AddedSeconds = 5 }));

        Assert.Equal(ChildReadingPolicy.StoryUnavailableMessage, error.Message);
        _h.UnitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Gap_Start_CurrentVersionDeleted_ThrowsForbidden()
    {
        foreach (var version in _h.Versions) version.IsDeleted = true;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey,
            new StartReadingRequestDto { StoryId = ReadingHarness.Story }));

        Assert.Equal(ChildReadingPolicy.StoryUnavailableMessage, error.Message);
        Assert.Empty(_h.Sessions);
    }
}

/// <summary>Report 5 gap cases for ChildQuizService: interrupted, unfinished, missing and version-less sessions.</summary>
public class ChildQuizServiceGapTests
{
    private readonly ReadingHarness _h = new();
    private readonly ChildQuizService _sut;

    public ChildQuizServiceGapTests()
    {
        _sut = new ChildQuizService(_h.UnitOfWork.Object, new Mock<IChildRewardService>().Object);
        _h.Quizzes.Add(new QuizItem
        {
            Id = 1, StoryVersionId = ReadingHarness.Version, Type = QuizType.TrueFalse, Question = "Thỏ chia cà rốt.",
            CorrectAnswer = "true", Choices = "[\"Đúng\",\"Sai\"]"
        });
    }

    [Fact]
    public async Task Gap_GetResult_ForceExitRequested_ThrowsForbidden()
    {
        var session = _h.AddSession(SessionStatus.Completed);
        session.ForceExitRequestedAt = DateTime.UtcNow;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetResultAsync(ReadingHarness.Child, session.Id));

        Assert.Equal(ReadingSessionInterruptPolicy.ChildMessage, error.Message);
    }

    [Fact]
    public async Task Gap_GetResult_SessionNotCompleted_ThrowsConflict()
    {
        var session = _h.AddSession(SessionStatus.Reading);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.GetResultAsync(ReadingHarness.Child, session.Id));

        Assert.Equal(ChildQuizPolicy.ReadFirstMessage, error.Message);
    }

    [Fact]
    public async Task Gap_GetResult_SessionWithoutVersion_ThrowsForbidden()
    {
        var session = _h.AddSession(SessionStatus.Completed);
        session.StoryVersionId = null;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetResultAsync(ReadingHarness.Child, session.Id));

        Assert.Equal(ChildReadingPolicy.StoryUnavailableMessage, error.Message);
    }

    [Fact]
    public async Task Gap_SubmitAnswer_UnknownSession_ThrowsNotFound()
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.SubmitAnswerAsync(ReadingHarness.Child, 999,
            new SubmitQuizAnswerRequestDto { QuizItemId = 1, Answer = "true" }));

        Assert.Equal("Không tìm thấy Phiên đọc với mã định danh [999].", error.Message);
        Assert.Empty(_h.Attempts);
    }

    [Fact]
    public async Task Gap_SubmitAnswer_SessionWithoutVersion_ThrowsForbidden()
    {
        var session = _h.AddSession(SessionStatus.Completed);
        session.StoryVersionId = null;

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.SubmitAnswerAsync(ReadingHarness.Child, session.Id,
            new SubmitQuizAnswerRequestDto { QuizItemId = 1, Answer = "true" }));

        Assert.Equal(ChildReadingPolicy.StoryUnavailableMessage, error.Message);
        Assert.Empty(_h.Attempts);
    }
}
