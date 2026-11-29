using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Administration;

public class ParentAccountControllerAuthorizationTests
{
    [Theory]
    [InlineData(UserRole.Administrator, true)]
    [InlineData(UserRole.Moderator, false)]
    [InlineData(UserRole.User, false)]
    public async Task Actions_RequireParentAccountManage(UserRole role, bool expected)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAppAuthorization();
        using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.Role, role.ToString()) }, "Bearer"));

        var controller = typeof(ParentAccountController);
        foreach (var action in new[] { nameof(ParentAccountController.List), nameof(ParentAccountController.Get),
                     nameof(ParentAccountController.Lock), nameof(ParentAccountController.Unlock) })
        {
            var attributes = controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<IAuthorizeData>()
                .Concat(controller.GetMethod(action)!.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<IAuthorizeData>());
            var policy = await AuthorizationPolicy.CombineAsync(policyProvider, attributes);
            Assert.NotNull(policy);
            Assert.Equal(expected, (await authorization.AuthorizeAsync(user, null, policy)).Succeeded);
        }
    }
}
