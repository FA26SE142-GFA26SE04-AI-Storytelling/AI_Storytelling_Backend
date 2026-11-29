using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using StoryPlatform.Api.Controllers;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapControllerTests
{
    [Fact]
    public void Controller_IsRestrictedToParentsWithTheElevenActions()
    {
        var type = typeof(ChildRoadmapController);
        var authorize = type.GetCustomAttribute<AuthorizeAttribute>();
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name).OrderBy(name => name).ToArray();

        Assert.NotNull(authorize);
        Assert.Equal("User", authorize!.GrantedRoles());
        Assert.Equal(new[] { "AddStory", "CancelEnrollment", "Clear", "Get", "GetEnrollment", "GetEnrollmentReport", "GetRecommendations", "GetSkills", "ListEnrollments", "Remove", "Reorder" }, methods);
    }
}
