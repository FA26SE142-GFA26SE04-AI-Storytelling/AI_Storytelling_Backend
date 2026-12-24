using Microsoft.AspNetCore.Authorization;

namespace StoryPlatform.Api.Authorization;

/// <summary>Cần giữ ít nhất một permission trong <see cref="AnyOf"/>.</summary>
public sealed class PermissionRequirement(params string[] anyOf) : IAuthorizationRequirement
{
    public IReadOnlyList<string> AnyOf { get; } = anyOf;
}
