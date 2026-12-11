using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Badges;

public class BadgeControllersAuthorizationTests
{
    [Theory]
    [InlineData(UserRole.Moderator, true)]
    [InlineData(UserRole.Administrator, false)]
    [InlineData(UserRole.User, false)]
    public async Task ModerationActions_ModeratorOnly(UserRole role, bool expected)
    {
        foreach (var action in new[]
                 {
                     nameof(ModerationBadgesController.List), nameof(ModerationBadgesController.Get),
                     nameof(ModerationBadgesController.CriteriaTypes), nameof(ModerationBadgesController.Create),
                     nameof(ModerationBadgesController.Update), nameof(ModerationBadgesController.Delete),
                     nameof(ModerationBadgesController.Submit), nameof(ModerationBadgesController.UploadIcon)
                 })
            Assert.Equal(expected, await IsAuthorizedAsync(typeof(ModerationBadgesController), action, role));
    }

    [Theory]
    [InlineData(UserRole.Administrator, true)]
    [InlineData(UserRole.Moderator, false)]
    [InlineData(UserRole.User, false)]
    public async Task AdminActions_AdministratorOnly(UserRole role, bool expected)
    {
        foreach (var action in new[]
                 {
                     nameof(AdminBadgesController.List), nameof(AdminBadgesController.Get),
                     nameof(AdminBadgesController.Decide), nameof(AdminBadgesController.Retire)
                 })
            Assert.Equal(expected, await IsAuthorizedAsync(typeof(AdminBadgesController), action, role));
    }

    private static async Task<bool> IsAuthorizedAsync(Type controller, string actionName, UserRole role)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAppAuthorization();
        using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.Role, role.ToString()) }, "Bearer"));
        var method = controller.GetMethod(actionName)!;
        var attributes = controller
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<IAuthorizeData>()
            .Concat(method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<IAuthorizeData>());
        var policy = await AuthorizationPolicy.CombineAsync(policyProvider, attributes);
        Assert.NotNull(policy);
        return (await authorization.AuthorizeAsync(user, null, policy!)).Succeeded;
    }
}
