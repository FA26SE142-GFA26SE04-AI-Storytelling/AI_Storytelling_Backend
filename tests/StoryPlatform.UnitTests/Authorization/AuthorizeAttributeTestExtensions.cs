using Microsoft.AspNetCore.Authorization;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.UnitTests;

public static class AuthorizeAttributeTestExtensions
{
    /// <summary>
    /// Role được cấp bởi attribute: <c>Roles</c> nếu có, còn <c>[HasPermission]</c> thì các role giữ permission đó
    /// trong bản gán mặc định, nối bằng dấu phẩy theo thứ tự User, ContentCreator, CreatorApplicant, Moderator, Administrator.
    /// </summary>
    public static string? GrantedRoles(this AuthorizeAttribute attribute)
    {
        if (attribute.Roles is not null) return attribute.Roles;
        string[] codes = attribute switch
        {
            HasPermissionAttribute one => [one.Permission],
            HasAnyPermissionAttribute any => [.. any.Permissions],
            _ => []
        };
        if (codes.Length == 0) return null;
        var roles = RoleCodes.All.Where(role => DefaultRolePermissions.Map[role].Overlaps(codes));
        return string.Join(",", roles);
    }
}
