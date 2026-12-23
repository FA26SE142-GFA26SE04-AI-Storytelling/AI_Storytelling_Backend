using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class ChildStoryBrowseServiceTests
{
    private readonly ReadingHarness _h = new();
    private readonly Mock<IChildRoadmapEligibility> _eligibility = new();
    private readonly ChildStoryBrowseService _sut;

    public ChildStoryBrowseServiceTests()
    {
        _eligibility.Setup(e => e.EvaluateAsync(It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChildRoadmapSkipReason?)null);
        _eligibility.Setup(e => e.FindEligibleIdsAsync(
                It.IsAny<ChildProfile>(), It.IsAny<IReadOnlyCollection<Story>>(), It.IsAny<CancellationToken>()))
            .Returns((ChildProfile child, IReadOnlyCollection<Story> stories, CancellationToken ct) => EligibleOneByOne(child, stories, ct));
        _sut = new ChildStoryBrowseService(_h.UnitOfWork.Object, _eligibility.Object);
    }

    /// <summary>Hàm xét cả trang trả đúng theo EvaluateAsync mà từng test đã setup.</summary>
    private async Task<IReadOnlySet<int>> EligibleOneByOne(ChildProfile child, IReadOnlyCollection<Story> stories, CancellationToken ct)
    {
        var ids = new HashSet<int>();
        foreach (var story in stories)
        {
            if (await _eligibility.Object.EvaluateAsync(child, story, ct) == null) ids.Add(story.Id);
        }

        return ids;
    }

    private void OnlyEligible(params int[] ids) => _eligibility.Setup(e => e.FindEligibleIdsAsync(
            It.IsAny<ChildProfile>(), It.IsAny<IReadOnlyCollection<Story>>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new HashSet<int>(ids));

    [Fact]
    public async Task SearchAsync_ChecksThePageOnce_AndHidesStoriesNotReturned()
    {
        AddCreatorStory(20, "Thư viện 20");
        OnlyEligible(20);

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        Assert.Equal(20, Assert.Single(page.Items).StoryId);
        _eligibility.Verify(e => e.FindEligibleIdsAsync(
            It.IsAny<ChildProfile>(), It.IsAny<IReadOnlyCollection<Story>>(), It.IsAny<CancellationToken>()), Times.Once);
        _eligibility.Verify(e => e.EvaluateAsync(
            It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SearchAsync_NoEligibleStory_KeepsTotalCount()
    {
        AddCreatorStory(20, "Thư viện 20");
        OnlyEligible();

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        Assert.Empty(page.Items);
        Assert.Equal(2, page.TotalCount);
    }

    private Story AddCreatorStory(int id, string title)
    {
        var story = new Story
        {
            Id = id, Title = title, Scope = StoryScope.Creator, AgeBand = "6-8", IsPublished = true,
            Status = StoryStatus.Ready, AuthorUserId = 8
        };
        _h.Stories.Add(story);
        return story;
    }

    [Fact]
    public async Task SearchAsync_ShowsOwnAndLibraryStories()
    {
        AddCreatorStory(20, "Thư viện 20");

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        Assert.Equal(new[] { 10, 20 }, page.Items.Select(i => i.StoryId).OrderBy(id => id));
        Assert.Equal("mine", page.Items.Single(i => i.StoryId == 10).Source);
        Assert.Equal("library", page.Items.Single(i => i.StoryId == 20).Source);
    }

    [Fact]
    public async Task SearchAsync_LibraryStory_MatchesTheChildsSpecificAge_NotJustTheBand()
    {
        AddCreatorStory(21, "Đúng tuổi").TargetAge = 6;
        AddCreatorStory(22, "Tuổi khác cùng nhóm").TargetAge = 8;
        AddCreatorStory(23, "Chưa có tuổi cụ thể");

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "library" });

        Assert.Equal(new[] { 21, 23 }, page.Items.Select(i => i.StoryId).OrderBy(id => id));
    }

    [Fact]
    public async Task SearchAsync_OwnStoryOfAnotherAge_StaysListed()
    {
        _h.Stories.Single(x => x.Id == 10).TargetAge = 5;

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "mine" });

        Assert.Contains(page.Items, i => i.StoryId == 10);
    }

    [Fact]
    public async Task SearchAsync_HidesAnotherChildsPrivateStory()
    {
        _h.Stories.Add(new Story
        {
            Id = 30, Title = "Của bé khác", Scope = StoryScope.Parent, AgeBand = "6-8", Status = StoryStatus.Ready,
            AuthorUserId = 7, ChildProfileId = ReadingHarness.OtherChild
        });

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        Assert.DoesNotContain(page.Items, i => i.StoryId == 30);
    }

    [Fact]
    public async Task SearchAsync_IncludesParentSelectedSiblingStoryOfAnotherAge_OnlyWhileAssigned()
    {
        var story = _h.Stories.Single(); story.ChildProfileId = ReadingHarness.OtherChild; story.AgeBand = "9-10";
        var selection = new ChildRoadmapItem { Id = 7, ChildProfileId = ReadingHarness.Child,
            StoryId = story.Id, Source = ChildRoadmapItemSource.Manual, Status = ChildRoadmapItemStatus.Waiting };
        _h.RoadmapItems.Add(selection);
        var service = new ChildStoryBrowseService(_h.UnitOfWork.Object,
            new StoryPlatform.Application.Features.ChildRoadmaps.Services.ChildRoadmapEligibility(_h.UnitOfWork.Object));
        var page = await service.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "mine" });
        Assert.Contains(page.Items, item => item.StoryId == story.Id);
        selection.Status = ChildRoadmapItemStatus.Removed;
        Assert.Empty((await service.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto())).Items);
    }

    private ChildStoryBrowseService WithLibraryBrowse(bool enabled)
    {
        var features = new Mock<StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces.IChildFeatureService>();
        features.Setup(f => f.IsEnabledAsync(ReadingHarness.Child,
                StoryPlatform.Application.Features.ChildProfiles.Safety.ChildFeatures.LibraryBrowse, It.IsAny<CancellationToken>()))
            .ReturnsAsync(enabled);
        return new ChildStoryBrowseService(_h.UnitOfWork.Object, _eligibility.Object, childFeatures: features.Object);
    }

    [Fact]
    public async Task SearchAsync_LibraryBrowseOff_StillListsTheChildsOwnStories()
    {
        AddCreatorStory(20, "Thư viện 20");
        var service = WithLibraryBrowse(enabled: false);

        var mine = await service.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "mine" });
        var both = await service.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        Assert.Equal(new[] { 10 }, mine.Items.Select(i => i.StoryId));
        Assert.Equal(new[] { 10 }, both.Items.Select(i => i.StoryId));
    }

    [Fact]
    public async Task SearchAsync_LibraryBrowseOff_RejectsLibrarySource()
    {
        var service = WithLibraryBrowse(enabled: false);

        var ex = await Assert.ThrowsAsync<StoryPlatform.Application.Features.ChildProfiles.Safety.ChildFeatureDisabledException>(() =>
            service.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "Library" }));
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task SearchAsync_LibraryBrowseOn_ShowsLibrary()
    {
        AddCreatorStory(20, "Thư viện 20");
        var page = await WithLibraryBrowse(enabled: true).SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "library" });
        Assert.Equal(new[] { 20 }, page.Items.Select(i => i.StoryId));
    }

    [Fact]
    public async Task SearchAsync_FiltersByTitleAndSource()
    {
        AddCreatorStory(20, "Chú thỏ con");

        var byTitle = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Search = "thỏ" });
        var mineOnly = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "mine" });

        Assert.Equal(new[] { 20 }, byTitle.Items.Select(i => i.StoryId));
        Assert.Equal(new[] { 10 }, mineOnly.Items.Select(i => i.StoryId));
    }

    [Fact]
    public async Task SearchAsync_DropsStoriesTheSafetyPolicyRejects()
    {
        _eligibility.Setup(e => e.EvaluateAsync(It.IsAny<ChildProfile>(), It.Is<Story?>(s => s!.Id == 10), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ChildRoadmapSkipReason.BlockedTopic);

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task SearchAsync_InactiveProfile_IsForbidden()
    {
        _h.Children.Single(c => c.Id == ReadingHarness.Child).Status = ChildProfileStatus.Suspended;

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto()));
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("archived")]
    [InlineData("deleted")]
    [InlineData("unpublished")]
    [InlineData("wrong-age")]
    public async Task SearchAsync_HidesUnavailableLibraryStories(string state)
    {
        var story = AddCreatorStory(20, "Thư viện");
        if (state == "draft") story.Status = StoryStatus.Draft;
        if (state == "archived") story.ArchivedAt = DateTime.UtcNow;
        if (state == "deleted") story.IsDeleted = true;
        if (state == "unpublished") story.IsPublished = false;
        if (state == "wrong-age") story.AgeBand = "9-10";

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "library" });

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task SearchAsync_NormalizesQueryAndPaginatesDeterministically()
    {
        AddCreatorStory(20, "Chú thỏ con").CreatedAt = new DateTime(2026, 1, 1);
        AddCreatorStory(21, "Chú thỏ trắng").CreatedAt = new DateTime(2026, 1, 1);

        var page = await _sut.SearchAsync(ReadingHarness.Child,
            new ChildStoryQueryDto { Search = " THỎ ", Source = " LIBRARY ", PageIndex = 2, PageSize = 1 });

        Assert.Equal(20, Assert.Single(page.Items).StoryId);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.PageIndex);
        Assert.Equal(1, page.PageSize);
    }

    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-5, 100, 1, 50)]
    public async Task SearchAsync_ClampsPageBounds(int index, int size, int expectedIndex, int expectedSize)
    {
        var page = await _sut.SearchAsync(ReadingHarness.Child,
            new ChildStoryQueryDto { PageIndex = index, PageSize = size });

        Assert.Equal(expectedIndex, page.PageIndex);
        Assert.Equal(expectedSize, page.PageSize);
    }

    private ChildStoryBrowseService WithProgress()
    {
        var reader = new ParentReadingFeedbackService(_h.UnitOfWork.Object,
            new Mock<StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces.IChildProfileAccessGuard>().Object);
        return new ChildStoryBrowseService(_h.UnitOfWork.Object, _eligibility.Object, progress: reader);
    }

    private ReadingSession Session(int storyId, SessionStatus status, int minutesAgo, int pages = 0)
    {
        var session = _h.AddSession(status, storyId: storyId);
        session.StartedAt = DateTime.UtcNow.AddMinutes(-minutesAgo);
        session.PagesCompleted = pages;
        return session;
    }

    private void OwnStory(int id) => _h.Stories.Add(new Story
    {
        Id = id, Title = $"Của bé {id}", Scope = StoryScope.Parent, AgeBand = "6-8", Status = StoryStatus.Ready,
        AuthorUserId = 7, ChildProfileId = ReadingHarness.Child
    });

    [Fact]
    public async Task SearchAsync_ReadingSource_OnlyStoriesWhoseLatestSessionIsUnfinished()
    {
        OwnStory(11); OwnStory(12); OwnStory(13);
        AddCreatorStory(20, "Thư viện 20");
        Session(10, SessionStatus.Reading, 30); Session(10, SessionStatus.Completed, 10);   // mới nhất đã xong
        Session(11, SessionStatus.Completed, 30); Session(11, SessionStatus.Reading, 10);   // đọc lại, chưa xong
        Session(20, SessionStatus.Abandoned, 10);                                           // thư viện, bỏ ngang
        Session(13, SessionStatus.Reading, 10).IsDeleted = true;                            // phiên đã xóa
        // 12: chưa đọc lần nào

        var page = await _sut.SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "reading" });

        Assert.Equal(new[] { 11, 20 }, page.Items.Select(i => i.StoryId).OrderBy(id => id));
        Assert.Equal(2, page.TotalCount);
    }

    [Fact]
    public async Task SearchAsync_ReadingSource_LibraryBrowseOff_KeepsOnlyOwnStoriesWithoutThrowing()
    {
        OwnStory(11);
        AddCreatorStory(20, "Thư viện 20");
        Session(11, SessionStatus.Reading, 10); Session(20, SessionStatus.Reading, 10);

        var page = await WithLibraryBrowse(enabled: false).SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto { Source = "reading" });

        Assert.Equal(new[] { 11 }, page.Items.Select(i => i.StoryId));
    }

    [Fact]
    public async Task SearchAsync_FillsInProgressLastPageTotalPagesAndCompletion()
    {
        OwnStory(11); OwnStory(12);
        for (var i = 1; i <= 4; i++) _h.AddScene(i, $"Cảnh {i}");
        Session(10, SessionStatus.Completed, 20, pages: 4);
        Session(11, SessionStatus.Reading, 10, pages: 2);
        _h.Progress.Add(new ReadingProgress { Id = 1, ChildProfileId = ReadingHarness.Child, StoryId = 11, LastPageRead = 3 });
        _h.Progress.Add(new ReadingProgress { Id = 2, ChildProfileId = ReadingHarness.Child, StoryId = 10, LastPageRead = 4 });

        var page = await WithProgress().SearchAsync(ReadingHarness.Child, new ChildStoryQueryDto());

        var done = page.Items.Single(i => i.StoryId == 10);
        Assert.False(done.InProgress); Assert.Null(done.LastPage); Assert.Equal(4, done.TotalPages); Assert.Equal(100, done.CompletionPercent);
        var reading = page.Items.Single(i => i.StoryId == 11);
        Assert.True(reading.InProgress); Assert.Equal(3, reading.LastPage); Assert.Equal(4, reading.TotalPages); Assert.Equal(50, reading.CompletionPercent);
        var unread = page.Items.Single(i => i.StoryId == 12);
        Assert.False(unread.InProgress); Assert.Null(unread.LastPage); Assert.Null(unread.TotalPages); Assert.Null(unread.CompletionPercent);
    }
}
