using System.Linq.Expressions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>
/// GET /Story và GET /Story/{id} chỉ trả truyện phụ huynh do chính người gọi tạo; danh sách không trả nội dung.
/// Spec: docs/superpowers/specs/2026-12-18-story-read-access-and-signing-perf-design.md (mục A).
/// </summary>
public sealed class ParentStoryReadAccessTests
{
    private const int Me = 7;
    private const int Other = 8;

    private static readonly Story[] Rows =
    [
        new() { Id = 1, AuthorUserId = Me, Scope = StoryScope.Parent, Title = "Của tôi", Description = "Mô tả",
            Content = "Nội dung riêng của tôi", Status = StoryStatus.Draft, IsPublished = false },
        new() { Id = 2, AuthorUserId = Me, Scope = StoryScope.Parent, Title = "Của tôi 2",
            Content = "Nội dung 2", Status = StoryStatus.Ready, IsPublished = false },
        new() { Id = 3, AuthorUserId = Other, Scope = StoryScope.Parent, Title = "Của người khác",
            Content = "Nội dung riêng của người khác", Status = StoryStatus.Ready, IsPublished = true },
    ];

    [Fact]
    public async Task List_ReturnsOnlyCallersStories()
    {
        var result = await Service().GetStoriesAsync(Me, new StoryFilterRequestDto());

        Assert.Equal(new[] { 1, 2 }, result.Items.Select(item => item.Id).OrderBy(id => id));
        Assert.Equal(2, result.TotalCount);
    }

    [Fact]
    public async Task List_IgnoresAuthorFilterOfAnotherUser()
    {
        var result = await Service().GetStoriesAsync(Me, new StoryFilterRequestDto { AuthorUserId = Other });

        Assert.All(result.Items, item => Assert.Equal(Me, item.AuthorUserId));
        Assert.Equal(new[] { 1, 2 }, result.Items.Select(item => item.Id).OrderBy(id => id));
    }

    [Fact]
    public async Task List_DoesNotReturnContent()
    {
        var result = await Service().GetStoriesAsync(Me, new StoryFilterRequestDto());

        Assert.All(result.Items, item => Assert.Null(item.Content));
        Assert.Equal("Của tôi", result.Items.Single(item => item.Id == 1).Title);
        Assert.Equal("Mô tả", result.Items.Single(item => item.Id == 1).Description);
    }

    [Fact]
    public async Task Detail_OfAnotherUsersStory_IsNotFound() =>
        await Assert.ThrowsAsync<NotFoundException>(() => Service().GetStoryByIdAsync(3, Me));

    [Fact]
    public async Task Detail_OfOwnUnpublishedStory_ReturnsFullContent()
    {
        var story = await Service().GetStoryByIdAsync(1, Me);

        Assert.Equal("Nội dung riêng của tôi", story.Content);
        Assert.False(story.IsPublished);
    }

    [Fact]
    public async Task ListAndDetail_ReturnLessonMessageOfTheCurrentVersion()
    {
        var list = await Service().GetStoriesAsync(Me, new StoryFilterRequestDto());
        var detail = await Service().GetStoryByIdAsync(1, Me);

        Assert.Equal("Bé ơi, chia sẻ thật vui.", detail.LessonMessage);
        Assert.Equal("Bé ơi, chia sẻ thật vui.", list.Items.Single(item => item.Id == 1).LessonMessage);
        Assert.Null(list.Items.Single(item => item.Id == 2).LessonMessage);
    }

    private static readonly StoryVersion[] Versions =
    [
        new() { Id = 10, StoryId = 1, IsCurrent = false, LessonMessage = "Bản cũ." },
        new() { Id = 11, StoryId = 1, IsCurrent = true, LessonMessage = "Bé ơi, chia sẻ thật vui." },
        new() { Id = 20, StoryId = 2, IsCurrent = true },
    ];

    private static readonly Story[] Mixed =
    [
        Mine(1, StorySource.Ai, StoryStatus.Draft),
        Mine(2, StorySource.Ai, StoryStatus.Ready),
        Mine(3, StorySource.Ai, StoryStatus.Ready),
        Mine(4, StorySource.Ai, StoryStatus.Ready, published: true),
        Mine(5, StorySource.Manual, StoryStatus.Draft),
        Mine(6, StorySource.Manual, StoryStatus.Draft, operation: ""),
        Mine(7, StorySource.Manual, StoryStatus.Draft, operation: "op"),
        new() { Id = 8, AuthorUserId = Other, Scope = StoryScope.Parent, Title = "Khác", Source = StorySource.Ai, Status = StoryStatus.Ready },
        new() { Id = 9, AuthorUserId = Me, Scope = StoryScope.Creator, Title = "Creator", Source = StorySource.Ai, Status = StoryStatus.Ready },
    ];

    private static Story Mine(int id, StorySource source, StoryStatus status, bool published = false, string? operation = null) => new()
    {
        Id = id, AuthorUserId = Me, Scope = StoryScope.Parent, Title = $"Truyện {id}", Source = source, Status = status,
        IsPublished = published, CreateOperationId = operation,
    };

    [Fact]
    public async Task Summary_CountsTheSameStoriesAsTheList()
    {
        var list = await Service(Mixed).GetStoriesAsync(Me, new StoryFilterRequestDto());
        var summary = await Service(Mixed).GetStorySummaryAsync(Me);

        Assert.Equal(6, summary.Groups.Sum(group => group.Count));
        Assert.Equal(
            list.Items.GroupBy(story => (story.Status, story.IsPublished, story.Source)).ToDictionary(group => group.Key, group => group.Count()),
            summary.Groups.ToDictionary(group => (group.Status, group.IsPublished, group.Source), group => group.Count));
    }

    [Fact]
    public async Task Summary_WithoutStories_IsEmpty() =>
        Assert.Empty((await Service([]).GetStorySummaryAsync(Me)).Groups);

    [Fact]
    public Task Summary_StopsWhenTheRequestIsCancelled() =>
        Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(Mixed).GetStorySummaryAsync(Me, new CancellationToken(canceled: true)));

    private static StoryService Service(Story[]? rows = null)
    {
        var data = rows ?? Rows;
        var stories = new Mock<IGenericRepository<Story>>();
        stories.Setup(x => x.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<Expression<Func<Story, bool>>>(), It.IsAny<Func<IQueryable<Story>, IOrderedQueryable<Story>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((int _, int _, Expression<Func<Story, bool>> filter,
                Func<IQueryable<Story>, IOrderedQueryable<Story>>? _, string? _, CancellationToken _) =>
            {
                IReadOnlyList<Story> found = data.AsQueryable().Where(filter).ToArray();
                return Task.FromResult((found, found.Count));
            });
        stories.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<Story, bool>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Expression<Func<Story, bool>> filter, string? _, CancellationToken _) =>
                Task.FromResult(data.AsQueryable().FirstOrDefault(filter)));
        stories.Setup(x => x.Query()).Returns(data.AsQueryable());

        var versions = new Mock<IGenericRepository<StoryVersion>>();
        versions.Setup(x => x.Query()).Returns(Versions.AsQueryable());

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.Repository<StoryVersion>()).Returns(versions.Object);
        uow.Setup(x => x.Repository<Story>()).Returns(stories.Object);
        uow.Setup(x => x.Repository<StoryCategory>()).Returns(Empty<StoryCategory>().Object);
        uow.Setup(x => x.Repository<ContentCategory>()).Returns(Empty<ContentCategory>().Object);
        return new StoryService(uow.Object);
    }

    private static Mock<IGenericRepository<T>> Empty<T>() where T : class
    {
        var repo = new Mock<IGenericRepository<T>>();
        repo.Setup(x => x.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<T>());
        return repo;
    }
}
