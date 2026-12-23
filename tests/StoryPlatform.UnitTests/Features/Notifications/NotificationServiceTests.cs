using System.Linq.Expressions;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Notifications.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Notifications;

public class NotificationServiceTests
{
    [Fact]
    public async Task CreateStoredAsync_PersistsWithoutPublishing()
    {
        _repository.Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Notification row, CancellationToken _) => { row.Id = 42; return row; });
        var result = await _sut.CreateStoredAsync(7, NotificationType.StorySummarySent, "{\"childProfileId\":1}");
        Assert.Equal(42, result.Id);
        _unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _publisher.VerifyNoOtherCalls();
    }
    private readonly Mock<IGenericRepository<Notification>> _repository = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<INotificationRealtimePublisher> _publisher = new();
    private readonly NotificationService _sut;

    public NotificationServiceTests()
    {
        _unitOfWork.Setup(work => work.Repository<Notification>()).Returns(_repository.Object);
        _sut = new NotificationService(_unitOfWork.Object, _publisher.Object);
    }

    [Fact]
    public async Task CreateAsync_Valid_SavesAndPublishesRealtime()
    {
        Notification? added = null;
        _repository.Setup(repository => repository.AddAsync(
                It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((notification, _) => added = notification)
            .ReturnsAsync((Notification notification, CancellationToken _) => notification);

        var result = await _sut.CreateAsync(
            7, NotificationType.SupervisionInvite, "{\"childProfileId\":1}");

        Assert.Equal(7, added!.RecipientUserId);
        Assert.Equal(NotificationReadStatus.Unread, added.Status);
        Assert.Equal("SupervisionInvite", result.Type);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Verify(publisher => publisher.PublishAsync(
            7, It.Is<NotificationDto>(dto => dto.Type == "SupervisionInvite"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_PayloadWithChildProfileId_StoresChildProfileId()
    {
        Notification? added = null;
        _repository.Setup(r => r.AddAsync(
                It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((Notification value, CancellationToken _) => value);

        var dto = await _sut.CreateAsync(
            2, NotificationType.SupervisionRevoked,
            "{\"childProfileId\":7,\"reason\":\"removed\"}");

        Assert.Equal(7, added!.ChildProfileId);
        Assert.Equal(7, dto.ChildProfileId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{\"foo\":1}")]
    [InlineData("{\"childProfileId\":\"abc\"}")]
    [InlineData("not json")]
    public async Task CreateAsync_PayloadWithoutValidChildProfileId_LeavesNull(string? payload)
    {
        Notification? added = null;
        _repository.Setup(r => r.AddAsync(
                It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((Notification value, CancellationToken _) => value);

        await _sut.CreateAsync(2, NotificationType.AccountSecurityChanged, payload);

        Assert.Null(added!.ChildProfileId);
    }

    [Fact]
    public async Task ListAsync_ReturnsOwnNotificationsNewestFirst()
    {
        var older = new Notification { Id = 1, RecipientUserId = 7, CreatedAt = DateTime.UtcNow.AddDays(-1) };
        var newer = new Notification { Id = 2, RecipientUserId = 7, CreatedAt = DateTime.UtcNow };
        _repository.Setup(repository => repository.FindAsync(
                It.IsAny<Expression<Func<Notification, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Notification> { older, newer });

        var result = await _sut.ListAsync(7);

        Assert.Equal(new[] { 2, 1 }, result.Select(dto => dto.Id));
    }

    [Fact]
    public async Task ListAsync_WithGroup_QueriesOnlyGroupAndExposesGroup()
    {
        Expression<Func<Notification, bool>>? captured = null;
        _repository.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<Notification, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .Callback<Expression<Func<Notification, bool>>, string?, CancellationToken>(
                (predicate, _, _) => captured = predicate)
            .ReturnsAsync(new List<Notification>
            {
                new() { Id = 1, RecipientUserId = 2, Type = NotificationType.SupervisionInvite,
                    CreatedAt = DateTime.UtcNow.AddMinutes(-5) },
                new() { Id = 2, RecipientUserId = 2, Type = NotificationType.PermissionRequest,
                    CreatedAt = DateTime.UtcNow }
            });

        var result = await _sut.ListAsync(2, "supervisors", CancellationToken.None);

        var matches = captured!.Compile();
        Assert.True(matches(new Notification
            { RecipientUserId = 2, Type = NotificationType.SupervisionInvite }));
        Assert.False(matches(new Notification
            { RecipientUserId = 2, Type = NotificationType.AccountSecurityChanged }));
        Assert.False(matches(new Notification
            { RecipientUserId = 3, Type = NotificationType.SupervisionInvite }));
        Assert.Equal(new[] { 2, 1 }, result.Select(n => n.Id));
        Assert.All(result, n => Assert.Equal("supervisors", n.Group));
    }

    [Fact]
    public async Task ListAsync_UnknownGroup_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ListAsync(2, "nonsense", CancellationToken.None));
    }

    [Fact]
    public async Task ListPagedAsync_ReturnsStablePagesOfOwnNotifications()
    {
        var uow = new InMemoryUnitOfWork();
        var at = DateTime.UtcNow;
        for (var id = 1; id <= 5; id++)
            uow.Seed(new Notification { Id = id, RecipientUserId = 7, CreatedAt = at });
        uow.Seed(new Notification { Id = 6, RecipientUserId = 7, CreatedAt = at.AddDays(-1) });
        uow.Seed(new Notification { Id = 7, RecipientUserId = 8, CreatedAt = at });
        var sut = new NotificationService(uow, _publisher.Object);

        var first = await sut.ListPagedAsync(7, null, false, 1, 4);
        var second = await sut.ListPagedAsync(7, null, false, 2, 4);
        var beyond = await sut.ListPagedAsync(7, null, false, 9, 4);

        Assert.Equal(new[] { 5, 4, 3, 2 }, first.Items.Select(n => n.Id));
        Assert.Equal(new[] { 1, 6 }, second.Items.Select(n => n.Id));
        Assert.Equal(6, first.TotalCount);
        Assert.True(first.HasNextPage);
        Assert.False(second.HasNextPage);
        Assert.Empty(beyond.Items);
        Assert.Equal(6, beyond.TotalCount);
    }

    [Fact]
    public async Task ListPagedAsync_CombinesGroupAndUnreadFilters()
    {
        var uow = new InMemoryUnitOfWork();
        uow.Seed(new Notification { Id = 1, RecipientUserId = 7, Type = NotificationType.SupervisionInvite });
        uow.Seed(new Notification { Id = 2, RecipientUserId = 7, Type = NotificationType.SupervisionInvite,
            Status = NotificationReadStatus.Read });
        uow.Seed(new Notification { Id = 3, RecipientUserId = 7, Type = NotificationType.AccountSecurityChanged });
        var sut = new NotificationService(uow, _publisher.Object);

        Assert.Equal(1, Assert.Single((await sut.ListPagedAsync(7, "supervisors", true, 1, 20)).Items).Id);
        Assert.Equal(2, (await sut.ListPagedAsync(7, "supervisors", false, 1, 20)).TotalCount);
        Assert.Equal(2, (await sut.ListPagedAsync(7, null, true, 1, 20)).TotalCount);
        await Assert.ThrowsAsync<BadRequestException>(() => sut.ListPagedAsync(7, "nonsense", false, 1, 20));
    }

    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-3, 500, 1, 100)]
    public async Task ListPagedAsync_ClampsPaging(int pageIndex, int pageSize, int expectedIndex, int expectedSize)
    {
        var sut = new NotificationService(new InMemoryUnitOfWork(), _publisher.Object);

        var result = await sut.ListPagedAsync(7, null, false, pageIndex, pageSize);

        Assert.Equal(expectedIndex, result.PageIndex);
        Assert.Equal(expectedSize, result.PageSize);
    }

    [Fact]
    public async Task GetUnreadCountAsync_CountsOnlyUnreadOfCurrentUser()
    {
        Expression<Func<Notification, bool>>? captured = null;
        _repository.Setup(r => r.CountAsync(
                It.IsAny<Expression<Func<Notification, bool>>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Expression<Func<Notification, bool>>?, CancellationToken>(
                (predicate, _) => captured = predicate)
            .ReturnsAsync(4);

        var count = await _sut.GetUnreadCountAsync(2);

        Assert.Equal(4, count);
        var matches = captured!.Compile();
        Assert.True(matches(new Notification
            { RecipientUserId = 2, Status = NotificationReadStatus.Unread }));
        Assert.False(matches(new Notification
            { RecipientUserId = 2, Status = NotificationReadStatus.Read }));
        Assert.False(matches(new Notification
            { RecipientUserId = 3, Status = NotificationReadStatus.Unread }));
    }

    [Fact]
    public async Task MarkAsReadAsync_NotOwner_ThrowsNotFound()
    {
        _repository.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Notification { Id = 1, RecipientUserId = 7 });

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.MarkAsReadAsync(1, 99));
    }

    [Fact]
    public async Task MarkAsReadAsync_Owner_UpdatesAndSaves()
    {
        var notification = new Notification
        {
            Id = 1,
            RecipientUserId = 7,
            Status = NotificationReadStatus.Unread
        };
        _repository.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(notification);

        await _sut.MarkAsReadAsync(1, 7);

        Assert.Equal(NotificationReadStatus.Read, notification.Status);
        Assert.NotNull(notification.ReadAt);
        _repository.Verify(repository => repository.Update(notification), Times.Once);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_NotOwner_ThrowsNotFound()
    {
        _repository.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Notification { Id = 1, RecipientUserId = 7 });

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.DeleteAsync(1, 99));
    }

    [Fact]
    public async Task DeleteAsync_Owner_DeletesAndSaves()
    {
        var notification = new Notification { Id = 1, RecipientUserId = 7 };
        _repository.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(notification);

        await _sut.DeleteAsync(1, 7);

        _repository.Verify(repository => repository.Delete(notification), Times.Once);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkAllAsReadAsync_HasUnreadNotifications_MarksAllReadAndSaves()
    {
        var unread = new List<Notification>
        {
            new() { Id = 1, RecipientUserId = 1, Status = NotificationReadStatus.Unread },
            new() { Id = 2, RecipientUserId = 1, Status = NotificationReadStatus.Unread }
        };
        _repository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<Notification, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(unread);

        await _sut.MarkAllAsReadAsync(1);

        Assert.All(unread, notification => Assert.Equal(NotificationReadStatus.Read, notification.Status));
        Assert.All(unread, notification => Assert.NotNull(notification.ReadAt));
        _repository.Verify(repo => repo.Update(It.IsAny<Notification>()), Times.Exactly(2));
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkAllAsReadAsync_NoUnreadNotifications_DoesNotCallSaveChanges()
    {
        _repository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<Notification, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Notification>());

        await _sut.MarkAllAsReadAsync(1);

        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ListAsync_EnrichesLegacyStoryNotificationsWithStoryTitleWithoutMutatingDb()
    {
        var storyRepo = new Mock<IGenericRepository<Story>>();
        _unitOfWork.Setup(work => work.Repository<Story>()).Returns(storyRepo.Object);

        var legacyReview = new Notification
        {
            Id = 1,
            RecipientUserId = 7,
            Type = NotificationType.ContentModerationResult,
            Payload = "{\"itemId\":10,\"itemType\":\"PublicStoryReview\",\"storyId\":51,\"decision\":\"approved\"}",
            CreatedAt = DateTime.UtcNow.AddMinutes(-2)
        };
        var legacyFlagged = new Notification
        {
            Id = 2,
            RecipientUserId = 7,
            Type = NotificationType.CreatorContentFlagged,
            Payload = "{\"storyId\":52,\"reason\":\"Inappropriate\"}",
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        };
        var alreadyTitled = new Notification
        {
            Id = 3,
            RecipientUserId = 7,
            Type = NotificationType.ContentModerationResult,
            Payload = "{\"storyId\":51,\"storyTitle\":\"Old Custom\"}",
            CreatedAt = DateTime.UtcNow
        };

        _repository.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<Notification, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Notification> { legacyReview, legacyFlagged, alreadyTitled });

        storyRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Story>
            {
                new() { Id = 51, Title = "Chú Mèo Dũng Cảm" },
                new() { Id = 52, Title = "Khu Rừng Bí Mật" }
            });

        var result = await _sut.ListAsync(7);

        Assert.Equal(3, result.Count);
        Assert.Equal("Old Custom", JsonDocument.Parse(result.Single(x => x.Id == 3).Payload!).RootElement.GetProperty("storyTitle").GetString());
        Assert.Equal("Chú Mèo Dũng Cảm", JsonDocument.Parse(result.Single(x => x.Id == 1).Payload!).RootElement.GetProperty("storyTitle").GetString());
        Assert.Equal("Khu Rừng Bí Mật", JsonDocument.Parse(result.Single(x => x.Id == 2).Payload!).RootElement.GetProperty("storyTitle").GetString());

        Assert.DoesNotContain("storyTitle", legacyReview.Payload);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
