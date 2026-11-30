using System.Linq.Expressions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ReadingSessions;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.Profiles;

public class ChildAgeRefreshServiceTests
{
    // 15/11/2026: bé sinh tháng 3/2019 đã 7 tuổi, sinh tháng 12/2019 mới 6 tuổi.
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IGenericRepository<ChildProfile>> _profiles = new();
    private readonly Mock<IGenericRepository<UserAccount>> _users = new();
    private readonly Mock<IGenericRepository<Notification>> _notifications = new();
    private readonly Mock<INotificationService> _notifier = new();
    private readonly List<ChildProfile> _children = new();
    private readonly List<Notification> _sent = new();
    private readonly ChildAgeRefreshService _sut;

    public ChildAgeRefreshServiceTests()
    {
        _uow.Setup(u => u.Repository<ChildProfile>()).Returns(_profiles.Object);
        _uow.Setup(u => u.Repository<UserAccount>()).Returns(_users.Object);
        _uow.Setup(u => u.Repository<Notification>()).Returns(_notifications.Object);
        _profiles.Setup(r => r.FindAsync(It.IsAny<Expression<Func<ChildProfile, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<ChildProfile, bool>> p, string? _, CancellationToken _) =>
                (IReadOnlyList<ChildProfile>)_children.Where(p.Compile()).ToList());
        _users.Setup(r => r.GetByIdAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccount { Id = 2, Status = AccountStatus.Active });
        _notifications.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Notification, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<Notification, bool>> p, string? _, CancellationToken _) =>
                (IReadOnlyList<Notification>)_sent.Where(p.Compile()).ToList());
        _notifier.Setup(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((int user, NotificationType type, string? payload, CancellationToken _) =>
                _sent.Add(new Notification { RecipientUserId = user, ChildProfileId = 1, Type = type, Payload = payload }))
            .ReturnsAsync(new StoryPlatform.Application.Features.Notifications.DTOs.NotificationDto());
        _sut = new ChildAgeRefreshService(_uow.Object, _notifier.Object, new ManualTimeProvider(Now),
            NullLogger<ChildAgeRefreshService>.Instance);
    }

    private ChildProfile Child(int? age, AgeBand band, int? year, int? month = null)
    {
        var child = new ChildProfile
        {
            Id = 1, OwnerUserId = 2, Nickname = "An", Age = age, AgeBand = band,
            BirthYear = year, BirthMonth = month, Status = ChildProfileStatus.Active
        };
        _children.Add(child);
        return child;
    }

    [Fact]
    public async Task Refresh_BirthdayPassed_RaisesAgeAndNotifiesOwner()
    {
        var child = Child(6, AgeBand.Age_6_8, 2019, 3);

        var result = await _sut.RefreshAsync();

        Assert.Equal(7, child.Age);
        Assert.Equal(AgeBand.Age_6_8, child.AgeBand);
        Assert.Equal(1, result.AgedUp);
        _notifier.Verify(n => n.CreateAsync(2, NotificationType.ChildAgedUp,
            It.Is<string>(p => p.Contains("\"childProfileId\":1") && p.Contains("\"age\":7") && p.Contains("\"ageBandChanged\":false")),
            It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task Refresh_CrossingIntoNextAgeBand_UpdatesAgeBandAndFlagsIt()
    {
        var child = Child(8, AgeBand.Age_6_8, 2017, 2);

        await _sut.RefreshAsync();

        Assert.Equal(9, child.Age);
        Assert.Equal(AgeBand.Age_9_10, child.AgeBand);
        _notifier.Verify(n => n.CreateAsync(2, NotificationType.ChildAgedUp,
            It.Is<string>(p => p.Contains("\"ageBandChanged\":true")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Refresh_BirthdayNotYetReached_ChangesNothing()
    {
        var child = Child(6, AgeBand.Age_6_8, 2019, 12);

        var result = await _sut.RefreshAsync();

        Assert.Equal(6, child.Age);
        Assert.Equal(0, result.AgedUp);
        _notifier.Verify(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Refresh_ChildWithoutBirthYear_IsIgnored()
    {
        var child = Child(7, AgeBand.Age_6_8, null);

        var result = await _sut.RefreshAsync();

        Assert.Equal(7, child.Age);
        Assert.Equal(0, result.AgedUp);
    }

    [Fact]
    public async Task Refresh_NeverLowersAge()
    {
        var child = Child(9, AgeBand.Age_9_10, 2019, 3);

        await _sut.RefreshAsync();

        Assert.Equal(9, child.Age);
        Assert.Equal(AgeBand.Age_9_10, child.AgeBand);
    }

    [Fact]
    public async Task Refresh_AgeWasUnset_FillsAgeWithoutNotifying()
    {
        var child = Child(null, AgeBand.Age_6_8, 2019, 3);

        await _sut.RefreshAsync();

        Assert.Equal(7, child.Age);
        _notifier.Verify(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Refresh_ElevenOrOlder_StaysOnAge10AndNotifiesOnlyOnce()
    {
        var child = Child(10, AgeBand.Age_9_10, 2015, 3);

        var first = await _sut.RefreshAsync();
        var second = await _sut.RefreshAsync();

        Assert.Equal(10, child.Age);
        Assert.Equal(AgeBand.Age_9_10, child.AgeBand);
        Assert.Equal(1, first.Outgrown);
        Assert.Equal(0, second.Outgrown);
        _notifier.Verify(n => n.CreateAsync(2, NotificationType.ChildAgeRangeExceeded,
            It.Is<string>(p => p.Contains("\"childProfileId\":1")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Refresh_ArchivedChild_IsIgnored()
    {
        var child = Child(6, AgeBand.Age_6_8, 2019, 3);
        child.Status = ChildProfileStatus.Archived;

        await _sut.RefreshAsync();

        Assert.Equal(6, child.Age);
    }

    [Fact]
    public async Task Refresh_InactiveOwner_StillUpdatesAgeButSendsNothing()
    {
        _users.Setup(r => r.GetByIdAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccount { Id = 2, Status = AccountStatus.Suspended });
        var child = Child(6, AgeBand.Age_6_8, 2019, 3);

        await _sut.RefreshAsync();

        Assert.Equal(7, child.Age);
        _notifier.Verify(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
