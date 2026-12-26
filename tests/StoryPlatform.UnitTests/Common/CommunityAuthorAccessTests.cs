using StoryPlatform.Application.Common;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Common;

public class CommunityAuthorAccessTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 5, 0, 0, DateTimeKind.Utc);

    private static UserAccount User(UserRole role) => new() { Id = 1, Role = role, Status = AccountStatus.Active };

    [Theory]
    [InlineData(UserRole.ContentCreator, true)]
    [InlineData(UserRole.User, false)]
    [InlineData(UserRole.Moderator, false)]
    [InlineData(UserRole.Administrator, false)]
    public void IsActiveAuthor_by_role(UserRole role, bool expected) =>
        Assert.Equal(expected, CommunityAuthorAccess.IsActiveAuthor(User(role), Now));

    [Fact]
    public void IsActiveAuthor_by_state()
    {
        Assert.False(CommunityAuthorAccess.IsActiveAuthor(null, Now));

        var deleted = User(UserRole.ContentCreator);
        deleted.IsDeleted = true;
        Assert.False(CommunityAuthorAccess.IsActiveAuthor(deleted, Now));

        foreach (var status in Enum.GetValues<AccountStatus>().Where(x => x != AccountStatus.Active))
        {
            var inactive = User(UserRole.ContentCreator);
            inactive.Status = status;
            Assert.False(CommunityAuthorAccess.IsActiveAuthor(inactive, Now));
        }

        var locked = User(UserRole.ContentCreator);
        locked.LockedUntil = Now.AddMinutes(1);
        Assert.False(CommunityAuthorAccess.IsActiveAuthor(locked, Now));
        locked.LockedUntil = Now;
        Assert.True(CommunityAuthorAccess.IsActiveAuthor(locked, Now));
    }
}
