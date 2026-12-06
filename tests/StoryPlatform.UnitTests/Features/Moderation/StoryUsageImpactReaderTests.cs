using System.Linq.Expressions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public class StoryUsageImpactReaderTests
{
    private const int StoryId = 10;
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly List<Story> _stories = new();
    private readonly List<ChildRoadmapItem> _roadmap = new();
    private readonly StoryUsageImpactReader _sut;

    public StoryUsageImpactReaderTests()
    {
        Back(_stories); Back(_roadmap);
        _stories.Add(CreatorStory(StoryId));
        _sut = new StoryUsageImpactReader(_uow.Object);
    }

    private static Story CreatorStory(int id, string ageBand = "6-8", bool published = true) => new()
    {
        Id = id, Title = $"Truyện {id}", Scope = StoryScope.Creator, AgeBand = ageBand,
        Status = StoryStatus.Ready, IsPublished = published, PublishedAt = published ? DateTime.UtcNow : null
    };

    [Fact]
    public async Task ReadAsync_MissingStory_ReturnsNull()
    {
        Assert.Null(await _sut.ReadAsync(999));
    }

    [Fact]
    public async Task ReadAsync_ActiveRoadmapItemCount_CountsWaitingAndOpenOnly()
    {
        void Step(int id, ChildRoadmapItemStatus status, bool deleted = false, int storyId = StoryId) =>
            _roadmap.Add(new ChildRoadmapItem { Id = id, ChildProfileId = id, StoryId = storyId, Status = status, IsDeleted = deleted });
        Step(1, ChildRoadmapItemStatus.Waiting);
        Step(2, ChildRoadmapItemStatus.Open);
        Step(3, ChildRoadmapItemStatus.Completed);
        Step(4, ChildRoadmapItemStatus.Skipped);
        Step(5, ChildRoadmapItemStatus.Removed);
        Step(6, ChildRoadmapItemStatus.Waiting, deleted: true);
        Step(7, ChildRoadmapItemStatus.Waiting, storyId: 77);

        var impact = await _sut.ReadAsync(StoryId);

        Assert.Equal(2, impact!.ActiveRoadmapItemCount);
    }

    private void Back<T>(List<T> list) where T : BaseEntity
    {
        var repository = new Mock<IGenericRepository<T>>();
        repository.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object id, CancellationToken _) => list.FirstOrDefault(x => x.Id == (int)id));
        repository.Setup(r => r.CountAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>>? predicate, CancellationToken _) =>
                predicate == null ? list.Count : list.Count(predicate.Compile()));
        repository.Setup(r => r.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> predicate, string? _, CancellationToken _) =>
                (IReadOnlyList<T>)list.Where(predicate.Compile()).ToList());
        _uow.Setup(u => u.Repository<T>()).Returns(repository.Object);
    }
}
