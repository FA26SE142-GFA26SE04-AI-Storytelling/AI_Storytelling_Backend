using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Events.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Events;

public sealed class EventListPagingTests
{
    private readonly InMemoryUnitOfWork _uow = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly DateTime _now = DateTime.UtcNow;

    private EventParticipationService Service() => new(_uow, _audit.Object);

    private void SeedSubmissions()
    {
        for (var id = 1; id <= 5; id++)
        {
            _uow.Seed(new EventSubmission { Id = id, EventId = 1, StoryId = 100 + id, LockedStoryVersionId = 200 + id,
                Status = EventSubmissionStatus.Approved, ParentSubmissionTitle = $"Bài {id}", ParentSubmissionText = $"Nội dung {id}" });
            _uow.Seed(new EventEvaluation { EventSubmissionId = id, EvaluatorUserId = 1, TotalWeightedScore = 80 + id });
            _uow.Seed(new EventEvaluation { EventSubmissionId = id, EvaluatorUserId = 2, TotalWeightedScore = 90 });
        }
        _uow.Seed(new EventSubmission { Id = 6, EventId = 2, StoryId = 106 });
        _uow.Seed(new EventVote { EventId = 1, EventSubmissionId = 5, StoryVersionId = 205, Stars = 5 });
        _uow.Seed(new EventVote { EventId = 1, EventSubmissionId = 5, StoryVersionId = 205, Stars = 4 });
        _uow.Seed(new EventVote { EventId = 1, EventSubmissionId = 5, StoryVersionId = 205, Stars = 1, IsDisqualified = true });
        _uow.Seed(new EventVote { EventId = 1, EventSubmissionId = 5, StoryVersionId = 999, Stars = 1 });
    }

    [Fact]
    public async Task SubmissionsPaged_MatchesUnpagedValuesWithoutSubmittedText()
    {
        SeedSubmissions();
        var all = await Service().ListSubmissionsAsync(1);

        var first = await Service().ListSubmissionsPagedAsync(1, false, 1, 2);
        var last = await Service().ListSubmissionsPagedAsync(1, false, 3, 2);

        Assert.Equal(new[] { 5, 4 }, first.Items.Select(s => s.Id));
        Assert.Equal(1, Assert.Single(last.Items).Id);
        Assert.Equal(5, first.TotalCount);
        var top = first.Items[0];
        Assert.Equal(2, top.ValidVoteCount);
        Assert.Equal(4.5m, top.AverageStars);
        Assert.Equal(87.5m, top.AverageScore);
        Assert.Equal(2, top.EvaluationCount);
        Assert.Equal((all[0].AverageScore, all[0].ValidVoteCount, all[0].AverageStars), (top.AverageScore, top.ValidVoteCount, top.AverageStars));
        Assert.Equal("Bài 5", top.SubmittedTitle);
        Assert.Null(top.SubmittedText);
        Assert.Equal("Nội dung 5", all[0].SubmittedText);
    }

    [Fact]
    public async Task SubmissionsPaged_PendingParentReview_ReturnsOnlyPendingTextEntriesWithText()
    {
        _uow.Seed(new EventSubmission { Id = 1, EventId = 1, Status = EventSubmissionStatus.PendingReview, ParentSubmissionText = "Chờ duyệt" });
        _uow.Seed(new EventSubmission { Id = 2, EventId = 1, Status = EventSubmissionStatus.Approved, ParentSubmissionText = "Đã duyệt" });
        _uow.Seed(new EventSubmission { Id = 3, EventId = 1, Status = EventSubmissionStatus.PendingReview });
        _uow.Seed(new EventSubmission { Id = 4, EventId = 1, Status = EventSubmissionStatus.PendingReview, ParentSubmissionText = "" });

        var result = await Service().ListSubmissionsPagedAsync(1, true, 1, 10);

        var item = Assert.Single(result.Items);
        Assert.Equal(1, item.Id);
        Assert.Equal("Chờ duyệt", item.SubmittedText);
        Assert.Equal(1, result.TotalCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submissions_LoadEvaluationsInOneQuery(bool paged)
    {
        SeedSubmissions();
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<EventSubmission>()).Returns(_uow.Repository<EventSubmission>());
        uow.Setup(x => x.Repository<EventVote>()).Returns(_uow.Repository<EventVote>());
        uow.Setup(x => x.Repository<EventEvaluation>()).Returns(_uow.Repository<EventEvaluation>());
        var service = new EventParticipationService(uow.Object, _audit.Object);

        if (paged) await service.ListSubmissionsPagedAsync(1, false, 1, 20);
        else await service.ListSubmissionsAsync(1);

        uow.Verify(x => x.Repository<EventEvaluation>(), Times.Once);
    }

    [Fact]
    public async Task VotesPaged_IncludesNamesAndReadingTime_WithStableOrder()
    {
        _uow.Seed(new UserAccount { Id = 11, Username = "parent_a", FullName = "Nguyễn An", Email = "a@test.local" });
        _uow.Seed(new Story { Id = 100, Title = "Giọt Sương" });
        _uow.Seed(new ReadingSession { Id = 400, StoryId = 100, CompletedAt = _now });
        for (var id = 1; id <= 3; id++)
            _uow.Seed(new EventVote { Id = id, EventId = 1, StoryId = 100, ParentUserId = 11, ReadingSessionId = 400, Stars = 5, CreatedAt = _now });
        _uow.Seed(new EventVote { Id = 4, EventId = 2, StoryId = 100, ParentUserId = 11, CreatedAt = _now });

        var first = await Service().ListVotesPagedAsync(1, 1, 2);
        var second = await Service().ListVotesPagedAsync(1, 2, 2);

        Assert.Equal(new[] { 3, 2 }, first.Items.Select(v => v.Id));
        Assert.Equal(1, Assert.Single(second.Items).Id);
        Assert.Equal(3, first.TotalCount);
        Assert.Equal("Giọt Sương", first.Items[0].StoryTitle);
        Assert.Equal("Nguyễn An", first.Items[0].VoterName);
        Assert.Equal(_now, first.Items[0].ReadingCompletedAt);
    }

    [Fact]
    public async Task AppealsPaged_OpenOnly_ReturnsEveryOpenStatus()
    {
        var statuses = Enum.GetValues<EventAppealStatus>();
        for (var i = 0; i < statuses.Length; i++)
            _uow.Seed(new EventAppeal { Id = i + 1, EventId = 1, Status = statuses[i], CreatedAt = _now });

        var all = await Service().ListAppealsPagedAsync(1, false, 1, 2);
        var open = await Service().ListAppealsPagedAsync(1, true, 1, 20);

        Assert.Equal(5, all.TotalCount);
        Assert.Equal(new[] { 5, 4 }, all.Items.Select(a => a.Id));
        Assert.Equal(new[] { EventAppealStatus.Escalated, EventAppealStatus.UnderReview, EventAppealStatus.Open },
            open.Items.Select(a => a.Status));
    }

    [Fact]
    public async Task EventLists_ClampPaging()
    {
        Assert.Equal((1, 1), Paging(await Service().ListSubmissionsPagedAsync(1, false, 0, 0)));
        Assert.Equal((1, 100), Paging(await Service().ListVotesPagedAsync(1, -1, 500)));
        Assert.Equal((1, 100), Paging(await Service().ListAppealsPagedAsync(1, false, 0, 500)));
    }

    private static (int, int) Paging<T>(StoryPlatform.Application.Common.Models.PagedResult<T> page) => (page.PageIndex, page.PageSize);
}
