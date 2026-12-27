using StoryPlatform.UnitTests.Infrastructure.Caching;
using StoryPlatform.Application.Abstractions.Caching;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class StoryScopeBoundaryTests
{
    [Fact]
    public void ParentContext_RequiresARealChild_AndRejectsCreator()
    {
        Assert.Throws<ConflictException>(() => StoryPlatform.Application.Common.ParentStoryContext.RequireChildId(new Story()));
        Assert.Throws<NotFoundException>(() => StoryPlatform.Application.Common.ParentStoryContext.RequireChildId(
            new Story { Scope = StoryScope.Creator, ChildProfileId = 3 }));
        Assert.Equal(3, StoryPlatform.Application.Common.ParentStoryContext.RequireChildId(new Story { ChildProfileId = 3 }));
    }

    [Fact]
    public async Task ParentAutoApproval_DoesNotEvaluateOrApproveCreator()
    {
        var repo = new Mock<IGenericRepository<Story>>();
        repo.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<Story, bool>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Story { Id = 2, Scope = StoryScope.Creator, Status = StoryStatus.ContentReview });
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<Story>()).Returns(repo.Object);
        var ai = new Mock<IAIStoryGenerationClient>(MockBehavior.Strict);
        var service = new StoryReviewService(uow.Object, ai.Object, Mock.Of<IProposalCache>());

        Assert.Null(await service.EvaluateAndApplyAutoPublishAsync(2));

        ai.VerifyNoOtherCalls();
        uow.Verify(x => x.Repository<SafetyPolicy>(), Times.Never());
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never());
        repo.Verify(x => x.Update(It.IsAny<Story>()), Times.Never());
    }

    [Fact]
    public async Task LegacyList_ExcludesCreator_EvenWhenCallerRequestsPublishedOrOwnStories()
    {
        var repo = new Mock<IGenericRepository<Story>>();
        var parent = new Story { Id = 1, AuthorUserId = 7, IsPublished = true };
        var creator = new Story { Id = 2, AuthorUserId = 7, Scope = StoryScope.Creator, IsPublished = true };
        repo.Setup(x => x.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<Expression<Func<Story, bool>>>(), It.IsAny<Func<IQueryable<Story>, IOrderedQueryable<Story>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((int _, int _, Expression<Func<Story, bool>> filter,
                Func<IQueryable<Story>, IOrderedQueryable<Story>> _, string? _, CancellationToken _) =>
            {
                IReadOnlyList<Story> rows = new[] { parent, creator }.Where(filter.Compile()).ToArray();
                return Task.FromResult((rows, rows.Count));
            });
        var service = Service(repo);

        var result = await service.GetStoriesAsync(7, new StoryFilterRequestDto { IsPublished = true, AuthorUserId = 7 });

        Assert.Equal(1, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task CommunityList_ReturnsOnlyPublishedReadyCreatorStories()
    {
        var repo = new Mock<IGenericRepository<Story>>();
        var rows = new[]
        {
            new Story { Id = 1, Scope = StoryScope.Parent, IsPublished = true, Status = StoryStatus.Ready },
            new Story { Id = 2, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready },
            new Story { Id = 3, Scope = StoryScope.Creator, IsPublished = false, Status = StoryStatus.Ready },
            new Story { Id = 4, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.ContentReview },
            new Story { Id = 5, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready, ArchivedAt = DateTime.UtcNow },
            new Story { Id = 6, Scope = StoryScope.Creator, IsPublished = true, Status = StoryStatus.Ready, IsDeleted = true },
        };
        repo.Setup(x => x.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<Expression<Func<Story, bool>>>(), It.IsAny<Func<IQueryable<Story>, IOrderedQueryable<Story>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((int _, int _, Expression<Func<Story, bool>> filter,
                Func<IQueryable<Story>, IOrderedQueryable<Story>> _, string? _, CancellationToken _) =>
            {
                IReadOnlyList<Story> found = rows.Where(filter.Compile()).ToArray();
                return Task.FromResult((found, found.Count));
            });

        var result = await Service(repo).GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(2, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task CommunityList_ReturnsActiveCategoryNamesSortedPerStory()
    {
        var links = new[]
        {
            new StoryCategory { StoryId = 10, ContentCategoryId = 2 },
            new StoryCategory { StoryId = 10, ContentCategoryId = 1 },
            new StoryCategory { StoryId = 10, ContentCategoryId = 3 },
            new StoryCategory { StoryId = 11, ContentCategoryId = 2 },
        };
        var categories = new[]
        {
            new ContentCategory { Id = 1, DisplayName = "Tình bạn" },
            new ContentCategory { Id = 2, DisplayName = "Phiêu lưu" },
            new ContentCategory { Id = 3, DisplayName = "Đã tắt", IsActive = false },
        };
        var repo = PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)), PublishedCreatorStory(12, 7, new DateTime(2026, 11, 2)));

        var result = await Service(repo, categoryLinks: links, categories: categories)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(new[] { "Phiêu lưu", "Tình bạn" }, result.Items.Single(item => item.Id == 10).Categories);
        Assert.Empty(result.Items.Single(item => item.Id == 12).Categories);
    }

    [Fact]
    public async Task StoryList_FiltersBySpecificAge_AndKeepsSameBandStoriesWithoutAge()
    {
        var rows = new[]
        {
            new Story { Id = 1, AuthorUserId = 7, Scope = StoryScope.Parent, AgeBand = "6-8", TargetAge = 7 },
            new Story { Id = 2, AuthorUserId = 7, Scope = StoryScope.Parent, AgeBand = "6-8", TargetAge = 8 },
            new Story { Id = 3, AuthorUserId = 7, Scope = StoryScope.Parent, AgeBand = "6-8", TargetAge = null },
            new Story { Id = 4, AuthorUserId = 7, Scope = StoryScope.Parent, AgeBand = "9-10", TargetAge = null },
        };

        var result = await Service(PagedStoryRepo(rows)).GetStoriesAsync(7, new StoryFilterRequestDto { TargetAge = 7 });

        Assert.Equal(new[] { 1, 3 }, result.Items.Select(item => item.Id).OrderBy(id => id));
        Assert.Equal(7, result.Items.Single(item => item.Id == 1).TargetAge);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(11)]
    public async Task StoryList_RejectsAgeOutsideSixToTen(int age) =>
        await Assert.ThrowsAsync<BadRequestException>(() =>
            Service(PagedStoryRepo()).GetStoriesAsync(7, new StoryFilterRequestDto { TargetAge = age }));

    [Fact]
    public async Task CommunityList_WithCache_SameFilterServedFromCache()
    {
        var cache = new InMemoryAppCache();
        var repo = PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)));
        var service = Service(repo, cache: cache);

        await service.GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto { PageSize = 10 });
        var second = await service.GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto { PageSize = 10 });

        Assert.Equal(10, Assert.Single(second.Items).Id);
        repo.Verify(x => x.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<Expression<Func<Story, bool>>>(), It.IsAny<Func<IQueryable<Story>, IOrderedQueryable<Story>>>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void CommunityCacheKey_DiffersPerFilter()
    {
        Assert.Equal(StoryService.CommunityCacheKey(new StoryFilterRequestDto { Genre = "a", PageIndex = 2 }),
            StoryService.CommunityCacheKey(new StoryFilterRequestDto { Genre = "a", PageIndex = 2 }));
        Assert.NotEqual(StoryService.CommunityCacheKey(new StoryFilterRequestDto { Genre = "a" }),
            StoryService.CommunityCacheKey(new StoryFilterRequestDto { Genre = "b" }));
        Assert.NotEqual(StoryService.CommunityCacheKey(new StoryFilterRequestDto { PageIndex = 1 }),
            StoryService.CommunityCacheKey(new StoryFilterRequestDto { PageIndex = 2 }));
        Assert.NotEqual(StoryService.CommunityCacheKey(new StoryFilterRequestDto { AuthorUserId = 1 }),
            StoryService.CommunityCacheKey(new StoryFilterRequestDto { AuthorUserId = 2 }));
    }

    [Fact]
    public async Task CommunityList_ReturnsViewAndFavoriteCountsPerStory()
    {
        var older = PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1));
        var newer = PublishedCreatorStory(11, 8, new DateTime(2026, 11, 2));
        var sessions = new[]
        {
            new ReadingSession { StoryId = 10, ChildProfileId = 1, Status = SessionStatus.Completed },
            new ReadingSession { StoryId = 10, ChildProfileId = 1, Status = SessionStatus.Abandoned },
            new ReadingSession { StoryId = 10, ChildProfileId = 2, Status = SessionStatus.Started },
            new ReadingSession { StoryId = 11, ChildProfileId = 2, Status = SessionStatus.Completed },
            new ReadingSession { StoryId = 99, ChildProfileId = 2, Status = SessionStatus.Completed },
        };
        var progress = new[]
        {
            new ReadingProgress { StoryId = 10, ChildProfileId = 1, IsFavorited = true },
            new ReadingProgress { StoryId = 10, ChildProfileId = 2, IsFavorited = false },
            new ReadingProgress { StoryId = 11, ChildProfileId = 1, IsFavorited = true },
            new ReadingProgress { StoryId = 11, ChildProfileId = 2, IsFavorited = true },
        };

        var result = await Service(PagedStoryRepo(older, newer), sessions, progress)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(new[] { (10, 3, 1), (11, 1, 2) },
            result.Items.Select(item => (item.Id, item.ViewCount, item.FavoriteCount)));
    }

    [Theory]
    [InlineData(null, false, new[] { 10, 11, 12 })]
    [InlineData("views", true, new[] { 11, 12, 10 })]
    [InlineData("Views", false, new[] { 10, 12, 11 })]
    [InlineData("favorites", true, new[] { 10, 12, 11 })]
    [InlineData("favorites", false, new[] { 11, 12, 10 })]
    [InlineData("unknown", true, new[] { 12, 11, 10 })]
    public async Task CommunityList_SortsByViewsOrFavorites(string? orderBy, bool descending, int[] expected)
    {
        var stories = new[]
        {
            PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)),
            PublishedCreatorStory(11, 7, new DateTime(2026, 11, 2)),
            PublishedCreatorStory(12, 7, new DateTime(2026, 11, 3)),
        };
        var sessions = new[]
        {
            new ReadingSession { StoryId = 10, ChildProfileId = 1 },
            new ReadingSession { StoryId = 11, ChildProfileId = 1 },
            new ReadingSession { StoryId = 11, ChildProfileId = 2 },
            new ReadingSession { StoryId = 11, ChildProfileId = 3 },
            new ReadingSession { StoryId = 12, ChildProfileId = 1 },
        };
        var progress = new[]
        {
            new ReadingProgress { StoryId = 10, ChildProfileId = 1, IsFavorited = true },
            new ReadingProgress { StoryId = 10, ChildProfileId = 2, IsFavorited = true },
            new ReadingProgress { StoryId = 12, ChildProfileId = 1, IsFavorited = true },
            new ReadingProgress { StoryId = 11, ChildProfileId = 1, IsFavorited = false },
        };

        var result = await Service(PagedStoryRepo(stories), sessions, progress)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto { OrderBy = orderBy, IsDescending = descending });

        Assert.Equal(expected, result.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task CommunityList_ReturnsAverageRatingFromPublishedRatingsOnly()
    {
        var rated = PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1));
        var unrated = PublishedCreatorStory(11, 7, new DateTime(2026, 11, 2));
        var ratings = new[]
        {
            new StoryRating { StoryId = 10, ReviewerUserId = 1, Rating = 5, Status = StoryRatingStatus.Published },
            new StoryRating { StoryId = 10, ReviewerUserId = 2, Rating = 4, Status = StoryRatingStatus.Published },
            new StoryRating { StoryId = 10, ReviewerUserId = 3, Rating = 1, Status = StoryRatingStatus.PendingModeration },
            new StoryRating { StoryId = 10, ReviewerUserId = 4, Rating = 1, Status = StoryRatingStatus.Hidden },
        };

        var result = await Service(PagedStoryRepo(rated, unrated), ratings: ratings)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(new (int, double?, int)[] { (10, 4.5, 2), (11, null, 0) },
            result.Items.Select(item => (item.Id, item.AverageRating, item.RatingCount)));
    }

    [Theory]
    [InlineData(true, new[] { 11, 10, 12 })]
    [InlineData(false, new[] { 12, 10, 11 })]
    public async Task CommunityList_SortsByAverageRatingThenCount(bool descending, int[] expected)
    {
        var stories = new[]
        {
            PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)),
            PublishedCreatorStory(11, 7, new DateTime(2026, 11, 2)),
            PublishedCreatorStory(12, 7, new DateTime(2026, 11, 3)),
        };
        // 10: trung bình 4 (1 lượt); 11: trung bình 4 (2 lượt); 12: chưa có đánh giá hiện (= 0).
        var ratings = new[]
        {
            new StoryRating { StoryId = 10, ReviewerUserId = 1, Rating = 4, Status = StoryRatingStatus.Published },
            new StoryRating { StoryId = 11, ReviewerUserId = 1, Rating = 5, Status = StoryRatingStatus.Published },
            new StoryRating { StoryId = 11, ReviewerUserId = 2, Rating = 3, Status = StoryRatingStatus.Published },
            new StoryRating { StoryId = 12, ReviewerUserId = 1, Rating = 5, Status = StoryRatingStatus.Hidden },
        };

        var result = await Service(PagedStoryRepo(stories), ratings: ratings)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto { OrderBy = "Rating", IsDescending = descending });

        Assert.Equal(expected, result.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task CommunityList_HasQuiz_OnlyForSharedQuizOnCurrentVersion()
    {
        var stories = Enumerable.Range(10, 6).Select(id => PublishedCreatorStory(id, 7, new DateTime(2026, 11, id))).ToArray();
        var versions = new[]
        {
            new StoryVersion { Id = 100, StoryId = 10, IsCurrent = true },  // quiz chung -> true
            new StoryVersion { Id = 110, StoryId = 11, IsCurrent = true },  // không có quiz
            new StoryVersion { Id = 120, StoryId = 12, IsCurrent = true },  // quiz đã xoá mềm
            new StoryVersion { Id = 130, StoryId = 13, IsCurrent = true },
            new StoryVersion { Id = 131, StoryId = 13, IsCurrent = false }, // quiz chỉ ở bản cũ
            new StoryVersion { Id = 140, StoryId = 14, IsCurrent = true },  // quiz chỉ của gói phụ huynh
            new StoryVersion { Id = 150, StoryId = 15, IsCurrent = true, IsDeleted = true },
        };
        var quizzes = new[]
        {
            new QuizItem { Id = 1, StoryVersionId = 100 },
            new QuizItem { Id = 2, StoryVersionId = 100, IsDeleted = true },
            new QuizItem { Id = 3, StoryVersionId = 120, IsDeleted = true },
            new QuizItem { Id = 4, StoryVersionId = 131 },
            new QuizItem { Id = 5, StoryVersionId = 140, ParentStoryPackageId = 9 },
            new QuizItem { Id = 6, StoryVersionId = 150 },
        };

        var result = await Service(PagedStoryRepo(stories), versions: versions, quizzes: quizzes)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(new[] { (10, true), (11, false), (12, false), (13, false), (14, false), (15, false) },
            result.Items.Select(item => (item.Id, item.HasQuiz)));
    }

    [Fact]
    public async Task CommunityList_HasWordHighlight_OnlyForTimedNarrationOnCurrentVersion()
    {
        var stories = Enumerable.Range(10, 7).Select(id => PublishedCreatorStory(id, 7, new DateTime(2026, 11, id))).ToArray();
        var versions = new[]
        {
            new StoryVersion { Id = 100, StoryId = 10, IsCurrent = true },  // audio có mốc từng chữ -> true
            new StoryVersion { Id = 110, StoryId = 11, IsCurrent = true },  // audio không có mốc
            new StoryVersion { Id = 120, StoryId = 12, IsCurrent = true },  // audio chưa Ready
            new StoryVersion { Id = 130, StoryId = 13, IsCurrent = true },
            new StoryVersion { Id = 131, StoryId = 13, IsCurrent = false }, // mốc chỉ ở bản cũ
            new StoryVersion { Id = 140, StoryId = 14, IsCurrent = true },  // chỉ của gói phụ huynh
            new StoryVersion { Id = 150, StoryId = 15, IsCurrent = true },  // không phải TtsAudio
            new StoryVersion { Id = 160, StoryId = 16, IsCurrent = true },  // audio đã xoá mềm
        };
        static MediaAsset Audio(int id, int versionId, string? timings = "[{\"start\":0,\"end\":3,\"time\":0}]") =>
            new() { Id = id, StoryVersionId = versionId, Type = MediaType.TtsAudio, Status = MediaStatus.Ready, WordTimings = timings };
        var processing = Audio(3, 120);
        processing.Status = MediaStatus.Processing;
        var parentOnly = Audio(5, 140);
        parentOnly.ParentStoryPackageId = 9;
        var illustration = Audio(6, 150);
        illustration.Type = MediaType.Illustration;
        var deleted = Audio(7, 160);
        deleted.IsDeleted = true;
        MediaAsset[] assets = [Audio(1, 100), Audio(2, 110, ""), processing, Audio(4, 131), parentOnly, illustration, deleted];

        var result = await Service(PagedStoryRepo(stories), versions: versions, assets: assets)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(new[] { (10, true), (11, false), (12, false), (13, false), (14, false), (15, false), (16, false) },
            result.Items.Select(item => (item.Id, item.HasWordHighlight)));
    }

    [Fact]
    public async Task CommunityList_ReturnsLessonMessageOfCurrentVersionOnly()
    {
        var stories = Enumerable.Range(10, 4).Select(id => PublishedCreatorStory(id, 7, new DateTime(2026, 11, id))).ToArray();
        var versions = new[]
        {
            new StoryVersion { Id = 100, StoryId = 10, IsCurrent = true, LessonMessage = "Bé ơi, Gấu Mật đã biết chia sẻ." },
            new StoryVersion { Id = 101, StoryId = 10, IsCurrent = false, LessonMessage = "Bản nháp chưa duyệt." },
            new StoryVersion { Id = 110, StoryId = 11, IsCurrent = true },                       // truyện cũ
            new StoryVersion { Id = 120, StoryId = 12, IsCurrent = true, LessonMessage = "" },   // còn thiếu
            new StoryVersion { Id = 130, StoryId = 13, IsCurrent = true, IsDeleted = true, LessonMessage = "Đã xoá." },
        };

        var result = await Service(PagedStoryRepo(stories), versions: versions)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(new (int, string?)[] { (10, "Bé ơi, Gấu Mật đã biết chia sẻ."), (11, null), (12, null), (13, null) },
            result.Items.Select(item => (item.Id, item.LessonMessage)));
    }

    [Fact]
    public async Task CommunityList_Statistics_AreNotLoadedAsRows()
    {
        var sessions = ReadOnlyRepo([new ReadingSession { StoryId = 10 }]);
        var progress = ReadOnlyRepo([new ReadingProgress { StoryId = 10, IsFavorited = true }]);
        var ratings = ReadOnlyRepo([new StoryRating { StoryId = 10, Rating = 5 }]);
        var versions = ReadOnlyRepo([new StoryVersion { Id = 100, StoryId = 10, IsCurrent = true, Content = "Toàn văn" }]);
        var quizzes = ReadOnlyRepo([new QuizItem { StoryVersionId = 100 }]);
        var assets = ReadOnlyRepo([new MediaAsset
            { StoryVersionId = 100, Type = MediaType.TtsAudio, Status = MediaStatus.Ready, WordTimings = "[1]" }]);
        var stories = PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)));

        var item = Assert.Single((await StatisticsService(stories, sessions, progress, ratings, versions, quizzes, assets)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto())).Items);

        Assert.Equal((1, 1, 5d, 1, true, true),
            (item.ViewCount, item.FavoriteCount, item.AverageRating, item.RatingCount, item.HasQuiz, item.HasWordHighlight));
        VerifyNoRowsLoaded(sessions);
        VerifyNoRowsLoaded(progress);
        VerifyNoRowsLoaded(ratings);
        VerifyNoRowsLoaded(versions);
    }

    [Fact]
    public async Task CommunityList_EmptyPage_SkipsStatistics()
    {
        var sessions = ReadOnlyRepo<ReadingSession>([]);
        var progress = ReadOnlyRepo<ReadingProgress>([]);
        var ratings = ReadOnlyRepo<StoryRating>([]);
        var versions = ReadOnlyRepo<StoryVersion>([]);
        var quizzes = ReadOnlyRepo<QuizItem>([]);
        var assets = ReadOnlyRepo<MediaAsset>([]);
        var stories = PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)));

        var result = await StatisticsService(stories, sessions, progress, ratings, versions, quizzes, assets)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto { PageIndex = 5 });

        Assert.Empty(result.Items);
        Assert.Equal(1, result.TotalCount);
        VerifyNoRowsLoaded(sessions);
        VerifyNoRowsLoaded(progress);
        VerifyNoRowsLoaded(ratings);
        VerifyNoRowsLoaded(versions);
        versions.Verify(x => x.Query(), Times.Never);
        quizzes.Verify(x => x.Query(), Times.Never);
        assets.Verify(x => x.Query(), Times.Never);
    }

    [Fact]
    public async Task CommunityList_RoundsAverageRatingAwayFromZero()
    {
        var ratings = new[] { 4, 4, 4, 5 }.Select(value => new StoryRating { StoryId = 10, Rating = value }).ToArray();

        var item = Assert.Single((await Service(PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1))), ratings: ratings)
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto())).Items);

        Assert.Equal((4.3, 4), (item.AverageRating, item.RatingCount));
    }

    [Fact]
    public async Task CommunityList_IgnoresActivityOfStoriesOutsideThePage()
    {
        var stories = PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1)), PublishedCreatorStory(11, 7, new DateTime(2026, 11, 2)));
        var sessions = Enumerable.Repeat(11, 5).Append(10).Select(id => new ReadingSession { StoryId = id }).ToArray();

        var result = await Service(stories, sessions).GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto { PageSize = 1 });

        var item = Assert.Single(result.Items);
        Assert.Equal((10, 1), (item.Id, item.ViewCount));
    }

    [Fact]
    public async Task Recommended_IncludesStatistics()
    {
        var service = RecommendationService(PagedStoryRepo(AgedStory(10, new DateTime(2026, 11, 3), "6-8")),
            [new StoryCategory { StoryId = 10, ContentCategoryId = 1 }],
            [new ContentCategory { Id = 1, Code = "ANIMAL", DisplayName = "Động vật" }], topics: ["Động vật"],
            sessions: [new ReadingSession { StoryId = 10 }, new ReadingSession { StoryId = 10 }],
            ratings: [new StoryRating { StoryId = 10, Rating = 5 }],
            versions: [new StoryVersion { Id = 100, StoryId = 10, IsCurrent = true }],
            quizzes: [new QuizItem { StoryVersionId = 100 }]);

        var item = Assert.Single((await service.GetRecommendedForChildAsync(5, 1, new PageRequest())).Stories.Items);

        Assert.Equal((2, 5d, true), (item.ViewCount, item.AverageRating, item.HasQuiz));
    }

    private static StoryService StatisticsService(Mock<IGenericRepository<Story>> stories, Mock<IGenericRepository<ReadingSession>> sessions,
        Mock<IGenericRepository<ReadingProgress>> progress, Mock<IGenericRepository<StoryRating>> ratings,
        Mock<IGenericRepository<StoryVersion>> versions, Mock<IGenericRepository<QuizItem>> quizzes, Mock<IGenericRepository<MediaAsset>> assets)
    {
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<Story>()).Returns(stories.Object);
        uow.Setup(x => x.Repository<ReadingSession>()).Returns(sessions.Object);
        uow.Setup(x => x.Repository<ReadingProgress>()).Returns(progress.Object);
        uow.Setup(x => x.Repository<StoryRating>()).Returns(ratings.Object);
        uow.Setup(x => x.Repository<StoryVersion>()).Returns(versions.Object);
        uow.Setup(x => x.Repository<QuizItem>()).Returns(quizzes.Object);
        uow.Setup(x => x.Repository<MediaAsset>()).Returns(assets.Object);
        uow.Setup(x => x.Repository<StoryCategory>()).Returns(ReadOnlyRepo<StoryCategory>([]).Object);
        uow.Setup(x => x.Repository<ContentCategory>()).Returns(ReadOnlyRepo<ContentCategory>([]).Object);
        return new StoryService(uow.Object);
    }

    private static void VerifyNoRowsLoaded<T>(Mock<IGenericRepository<T>> repo) where T : class =>
        repo.Verify(x => x.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task MyPublishedList_UsesCallerAsAuthor_IgnoringRequestedAuthor()
    {
        var mine = PublishedCreatorStory(20, 7, new DateTime(2026, 11, 1));
        var theirs = PublishedCreatorStory(21, 8, new DateTime(2026, 11, 2));
        var myDraft = new Story { Id = 22, AuthorUserId = 7, Scope = StoryScope.Creator, Status = StoryStatus.Draft };
        var sessions = new[] { new ReadingSession { StoryId = 20, ChildProfileId = 1 } };

        var result = await Service(PagedStoryRepo(mine, theirs, myDraft), sessions)
            .GetMyPublishedCreatorStoriesAsync(7, new StoryFilterRequestDto { AuthorUserId = 8 });

        var item = Assert.Single(result.Items);
        Assert.Equal((20, 1, 0), (item.Id, item.ViewCount, item.FavoriteCount));
    }

    [Theory]
    [InlineData("read")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("publish")]
    public async Task LegacyEndpoints_RejectCreator_EvenForAuthorAndReadyStory(string command)
    {
        var repo = new Mock<IGenericRepository<Story>>();
        var creator = new Story { Id = 2, AuthorUserId = 7, Scope = StoryScope.Creator,
            Status = StoryStatus.Ready, Content = "private creator draft" };
        repo.Setup(x => x.GetByIdAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync(creator);
        repo.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<Story, bool>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Expression<Func<Story, bool>> filter, string? _, CancellationToken _) =>
                Task.FromResult(filter.Compile()(creator) ? creator : null));
        var service = Service(repo);

        await Assert.ThrowsAsync<NotFoundException>(async () =>
        {
            switch (command)
            {
                case "read": await service.GetStoryByIdAsync(2, 7); break;
                case "update": await service.UpdateStoryAsync(2, 7, new UpdateStoryRequestDto { Content = "replace" }); break;
                case "delete": await service.DeleteStoryAsync(2, 7); break;
                case "publish": await service.PublishStoryAsync(2, 7); break;
            }
        });

        repo.Verify(x => x.Update(It.IsAny<Story>()), Times.Never());
        Assert.False(creator.IsPublished);
        Assert.False(creator.IsDeleted);
        Assert.Equal("private creator draft", creator.Content);
    }

    [Fact]
    public async Task ParentStory_PreservesLegacyPublishBehavior()
    {
        var repo = new Mock<IGenericRepository<Story>>();
        var story = new Story { Id = 1, AuthorUserId = 7, ChildProfileId = 3, Status = StoryStatus.Ready };
        repo.Setup(x => x.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(story);

        Assert.True(await Service(repo).PublishStoryAsync(1, 7));

        Assert.True(story.IsPublished);
        repo.Verify(x => x.Update(story), Times.Once());
    }

    [Fact]
    public void SharedStoryModel_ScopeDefaultsToParent_WithoutDatabaseAccess()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_metadata_only;Username=unused;Password=unused").Options;
        using var context = new ApplicationDbContext(options);
        var scope = context.Model.FindEntityType(typeof(Story))!.FindProperty(nameof(Story.Scope))!;
        Assert.Equal(StoryScope.Parent, scope.GetDefaultValue());
        Assert.Equal("Creator", scope.GetTypeMapping().Converter!.ConvertToProvider(StoryScope.Creator));
        Assert.Equal(StoryScope.Parent, new Story().Scope);
        // Creator can omit a child; Parent context and the DB check retain its requirement.
        Assert.True(context.Model.FindEntityType(typeof(Story))!.FindProperty(nameof(Story.ChildProfileId))!.IsNullable);
    }

    [Theory]
    [InlineData(CreatorTier.Partner, true)]
    [InlineData(CreatorTier.Standard, false)]
    public async Task CommunityList_MarksAuthorIsPartnerFromCurrentTier(CreatorTier tier, bool expected)
    {
        var story = PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1));
        story.Author = new UserAccount { Id = 7, FullName = "Tuấn", CreatorTier = tier };

        var result = await Service(PagedStoryRepo(story)).GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.Equal(expected, Assert.Single(result.Items).AuthorIsPartner);
    }

    [Fact]
    public async Task CommunityList_AuthorIsPartnerFollowsRevokedTier()
    {
        var author = new UserAccount { Id = 7, FullName = "Tuấn", CreatorTier = CreatorTier.Partner };
        var story = PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1));
        story.Author = author;
        var service = Service(PagedStoryRepo(story));
        Assert.True(Assert.Single((await service.GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto())).Items).AuthorIsPartner);

        author.CreatorTier = CreatorTier.Standard;

        Assert.False(Assert.Single((await service.GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto())).Items).AuthorIsPartner);
    }

    [Fact]
    public async Task CommunityList_WithoutLoadedAuthor_IsNotPartner()
    {
        var result = await Service(PagedStoryRepo(PublishedCreatorStory(10, 7, new DateTime(2026, 11, 1))))
            .GetPublishedCreatorStoriesAsync(new StoryFilterRequestDto());

        Assert.False(Assert.Single(result.Items).AuthorIsPartner);
    }

    [Fact]
    public async Task Recommended_RanksByMatchedInterestsAndSkipsStoriesWithoutMatch()
    {
        var categories = new[]
        {
            new ContentCategory { Id = 1, Code = "ANIMAL", DisplayName = "Động vật" },
            new ContentCategory { Id = 2, Code = "FAIRY", DisplayName = "Cổ tích" },
            new ContentCategory { Id = 3, Code = "SPACE", DisplayName = "Vũ trụ" },
        };
        var links = new[]
        {
            new StoryCategory { StoryId = 10, ContentCategoryId = 1 },
            new StoryCategory { StoryId = 11, ContentCategoryId = 1 }, new StoryCategory { StoryId = 11, ContentCategoryId = 2 },
            new StoryCategory { StoryId = 12, ContentCategoryId = 3 },
        };
        var repo = PagedStoryRepo(
            AgedStory(10, new DateTime(2026, 11, 3), "6-8"), AgedStory(11, new DateTime(2026, 11, 1), "6-8"),
            AgedStory(12, new DateTime(2026, 11, 5), "6-8"));

        var result = await RecommendationService(repo, links, categories, topics: ["động vật", "CỔ TÍCH"])
            .GetRecommendedForChildAsync(5, 1, new PageRequest());

        Assert.True(result.HasInterests);
        Assert.Equal(new[] { 11, 10 }, result.Stories.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Recommended_NeverReturnsStoriesInCategoriesBlockedForTheChild()
    {
        var categories = new[]
        {
            new ContentCategory { Id = 1, Code = "ANIMAL", DisplayName = "Động vật" },
            new ContentCategory { Id = 2, Code = "SCARY", DisplayName = "Ma quỷ" },
        };
        var links = new[]
        {
            new StoryCategory { StoryId = 10, ContentCategoryId = 1 },
            new StoryCategory { StoryId = 11, ContentCategoryId = 1 }, new StoryCategory { StoryId = 11, ContentCategoryId = 2 },
        };
        var repo = PagedStoryRepo(AgedStory(10, new DateTime(2026, 11, 1), "6-8"), AgedStory(11, new DateTime(2026, 11, 2), "6-8"));

        var result = await RecommendationService(repo, links, categories, topics: ["Động vật", "Ma quỷ"], blockedCategoryIds: [2])
            .GetRecommendedForChildAsync(5, 1, new PageRequest());

        Assert.Equal(new[] { 10 }, result.Stories.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Recommended_WithoutInterests_ReturnsEmptyAndFlagsIt()
    {
        var categories = new[] { new ContentCategory { Id = 1, Code = "ANIMAL", DisplayName = "Động vật" } };
        var links = new[] { new StoryCategory { StoryId = 10, ContentCategoryId = 1 } };
        var repo = PagedStoryRepo(AgedStory(10, new DateTime(2026, 11, 1), "6-8"));

        var result = await RecommendationService(repo, links, categories, topics: [])
            .GetRecommendedForChildAsync(5, 1, new PageRequest());

        Assert.False(result.HasInterests);
        Assert.Empty(result.Stories.Items);
    }

    [Fact]
    public async Task Recommended_UsesChildAgeAndAgeBand()
    {
        var categories = new[] { new ContentCategory { Id = 1, Code = "ANIMAL", DisplayName = "Động vật" } };
        var links = new[]
        {
            new StoryCategory { StoryId = 10, ContentCategoryId = 1 }, new StoryCategory { StoryId = 11, ContentCategoryId = 1 },
            new StoryCategory { StoryId = 12, ContentCategoryId = 1 }, new StoryCategory { StoryId = 13, ContentCategoryId = 1 },
        };
        var repo = PagedStoryRepo(
            AgedStory(10, new DateTime(2026, 11, 1), "6-8", targetAge: 7), AgedStory(11, new DateTime(2026, 11, 2), "6-8", targetAge: 8),
            AgedStory(12, new DateTime(2026, 11, 3), "6-8"), AgedStory(13, new DateTime(2026, 11, 4), "9-10"));

        var result = await RecommendationService(repo, links, categories, topics: ["Động vật"], childAge: 7)
            .GetRecommendedForChildAsync(5, 1, new PageRequest());

        Assert.Equal(new[] { 12, 10 }, result.Stories.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Recommended_RejectsParentWhoDoesNotOwnTheChild() =>
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            RecommendationService(PagedStoryRepo(), [], [], topics: ["Động vật"])
                .GetRecommendedForChildAsync(99, 1, new PageRequest()));

    private static StoryService RecommendationService(Mock<IGenericRepository<Story>> storyRepo,
        StoryCategory[] links, ContentCategory[] categories, string[] topics, int[]? blockedCategoryIds = null, int? childAge = null,
        ReadingSession[]? sessions = null, StoryRating[]? ratings = null, StoryVersion[]? versions = null, QuizItem[]? quizzes = null)
    {
        var child = new ChildProfile
        {
            Id = 1, OwnerUserId = 5, Status = ChildProfileStatus.Active, AgeBand = AgeBand.Age_6_8, Age = childAge
        };
        var learning = new LearningProfile { Id = 3, ChildProfileId = 1 };
        var policy = new SafetyPolicy { Id = 4, ChildProfileId = 1 };
        var childRepo = new Mock<IGenericRepository<ChildProfile>>();
        childRepo.Setup(x => x.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(child);
        var learningRepo = new Mock<IGenericRepository<LearningProfile>>();
        learningRepo.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<LearningProfile, bool>>>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(learning);
        var policyRepo = new Mock<IGenericRepository<SafetyPolicy>>();
        policyRepo.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<SafetyPolicy, bool>>>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        var topicRows = topics.Select(topic => new LearningProfileTopic
            { LearningProfileId = 3, Topic = topic, Relation = TopicRelation.FavoriteTopic }).ToArray();
        var blockedRows = (blockedCategoryIds ?? []).Select(id => new SafetyPolicyCategory
            { SafetyPolicyId = 4, ContentCategoryId = id, Rule = PolicyRule.Blocked }).ToArray();

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<Story>()).Returns(storyRepo.Object);
        uow.Setup(x => x.Repository<ChildProfile>()).Returns(childRepo.Object);
        uow.Setup(x => x.Repository<LearningProfile>()).Returns(learningRepo.Object);
        uow.Setup(x => x.Repository<LearningProfileTopic>()).Returns(ReadOnlyRepo(topicRows).Object);
        uow.Setup(x => x.Repository<SafetyPolicy>()).Returns(policyRepo.Object);
        uow.Setup(x => x.Repository<SafetyPolicyCategory>()).Returns(ReadOnlyRepo(blockedRows).Object);
        uow.Setup(x => x.Repository<ReadingSession>()).Returns(ReadOnlyRepo(sessions ?? []).Object);
        uow.Setup(x => x.Repository<ReadingProgress>()).Returns(ReadOnlyRepo<ReadingProgress>([]).Object);
        uow.Setup(x => x.Repository<StoryRating>()).Returns(ReadOnlyRepo(ratings ?? []).Object);
        uow.Setup(x => x.Repository<StoryVersion>()).Returns(ReadOnlyRepo(versions ?? []).Object);
        uow.Setup(x => x.Repository<QuizItem>()).Returns(ReadOnlyRepo(quizzes ?? []).Object);
        uow.Setup(x => x.Repository<MediaAsset>()).Returns(ReadOnlyRepo<MediaAsset>([]).Object);
        uow.Setup(x => x.Repository<StoryCategory>()).Returns(ReadOnlyRepo(links).Object);
        uow.Setup(x => x.Repository<ContentCategory>()).Returns(ReadOnlyRepo(categories).Object);
        return new StoryService(uow.Object);
    }

    private static Story AgedStory(int id, DateTime createdAt, string ageBand, int? targetAge = null)
    {
        var story = PublishedCreatorStory(id, 7, createdAt);
        story.AgeBand = ageBand;
        story.TargetAge = targetAge;
        return story;
    }

    private static StoryService Service(Mock<IGenericRepository<Story>> repo,
        ReadingSession[]? sessions = null, ReadingProgress[]? progress = null, StoryRating[]? ratings = null,
        IAppCache? cache = null, StoryVersion[]? versions = null, QuizItem[]? quizzes = null, MediaAsset[]? assets = null,
        StoryCategory[]? categoryLinks = null, ContentCategory[]? categories = null)
    {
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<Story>()).Returns(repo.Object);
        uow.Setup(x => x.Repository<ReadingSession>()).Returns(ReadOnlyRepo(sessions ?? []).Object);
        uow.Setup(x => x.Repository<ReadingProgress>()).Returns(ReadOnlyRepo(progress ?? []).Object);
        uow.Setup(x => x.Repository<StoryRating>()).Returns(ReadOnlyRepo(ratings ?? []).Object);
        uow.Setup(x => x.Repository<StoryVersion>()).Returns(ReadOnlyRepo(versions ?? []).Object);
        uow.Setup(x => x.Repository<QuizItem>()).Returns(ReadOnlyRepo(quizzes ?? []).Object);
        uow.Setup(x => x.Repository<MediaAsset>()).Returns(ReadOnlyRepo(assets ?? []).Object);
        uow.Setup(x => x.Repository<StoryCategory>()).Returns(ReadOnlyRepo(categoryLinks ?? []).Object);
        uow.Setup(x => x.Repository<ContentCategory>()).Returns(ReadOnlyRepo(categories ?? []).Object);
        return new StoryService(uow.Object, cache: cache);
    }

    private static Mock<IGenericRepository<T>> ReadOnlyRepo<T>(T[] rows) where T : class
    {
        var repo = new Mock<IGenericRepository<T>>();
        repo.Setup(x => x.Query()).Returns(rows.AsQueryable());
        repo.Setup(x => x.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Expression<Func<T, bool>> filter, string? _, CancellationToken _) =>
                Task.FromResult<IReadOnlyList<T>>(rows.Where(filter.Compile()).ToArray()));
        return repo;
    }

    private static Mock<IGenericRepository<Story>> PagedStoryRepo(params Story[] stories)
    {
        var repo = new Mock<IGenericRepository<Story>>();
        repo.Setup(x => x.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<Expression<Func<Story, bool>>>(), It.IsAny<Func<IQueryable<Story>, IOrderedQueryable<Story>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((int page, int size, Expression<Func<Story, bool>> filter,
                Func<IQueryable<Story>, IOrderedQueryable<Story>>? orderBy, string? _, CancellationToken _) =>
            {
                var query = stories.AsQueryable().Where(filter);
                var total = query.Count();
                IReadOnlyList<Story> rows = (orderBy is null ? query : orderBy(query))
                    .Skip((page - 1) * size).Take(size).ToArray();
                return Task.FromResult((rows, total));
            });
        return repo;
    }

    private static Story PublishedCreatorStory(int id, int authorUserId, DateTime createdAt) => new()
    {
        Id = id, AuthorUserId = authorUserId, Scope = StoryScope.Creator, IsPublished = true,
        Status = StoryStatus.Ready, CreatedAt = createdAt
    };
}
