using Microsoft.AspNetCore.Authorization;

namespace StoryPlatform.Api.Authorization;

/// <summary>Endpoint chấp nhận người giữ ít nhất một trong các permission; token của trẻ vẫn bị chặn như <see cref="HasPermissionAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class HasAnyPermissionAttribute : AuthorizeAttribute
{
    public HasAnyPermissionAttribute(params string[] permissions)
    {
        if (permissions.Length == 0) throw new ArgumentException("Cần ít nhất một permission.", nameof(permissions));
        Permissions = permissions;
        Policy = PermissionPolicyProvider.Prefix + string.Join(PermissionPolicyProvider.AnyOfSeparator, permissions);
    }

    public IReadOnlyList<string> Permissions { get; }
}
