using System.Diagnostics.CodeAnalysis;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Common;

/// <summary>
/// Tài khoản được làm tác giả truyện cộng đồng: chỉ Creator.
/// Nơi gọi vẫn phải tự kiểm <c>Story.AuthorUserId</c> và <c>Story.Scope</c>.
/// </summary>
public static class CommunityAuthorAccess
{
    public static bool IsActiveAuthor([NotNullWhen(true)] UserAccount? user, DateTime now) =>
        user is { IsDeleted: false, Status: AccountStatus.Active, Role: UserRole.ContentCreator }
        && !(user.LockedUntil > now);
}
