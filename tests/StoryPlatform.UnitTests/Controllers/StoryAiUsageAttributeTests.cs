using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Abstractions.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Controllers;

/// <summary>Token AI API phát sinh ở bước duyệt phải gắn đúng truyện và không trừ ngân sách lượt.</summary>
public sealed class StoryAiUsageAttributeTests
{
    private static ActionExecutingContext Context(object? storyId)
    {
        var route = new RouteData();
        if (storyId is not null) route.Values["storyId"] = storyId;
        return new ActionExecutingContext(
            new ActionContext(new DefaultHttpContext(), route, new ActionDescriptor()), [], new Dictionary<string, object?>(), new object());
    }

    private static async Task<((int StoryId, int? GenerationJobId)? Current, bool Excluded)> RunAsync(object? storyId)
    {
        ((int StoryId, int? GenerationJobId)?, bool) seen = default;
        var context = Context(storyId);
        await new StoryAiUsageAttribute().OnActionExecutionAsync(context, async () =>
        {
            await Task.Yield();
            seen = (AiUsageContext.Current, AiUsageContext.ExcludedFromBudget);
            return new ActionExecutedContext(context, [], context.Controller);
        });
        return seen;
    }

    [Fact]
    public async Task Action_SeesStoryContextExcludedFromBudget()
    {
        var (current, excluded) = await RunAsync("148");

        Assert.Equal((148, (int?)null), current);
        Assert.True(excluded);
        Assert.Null(AiUsageContext.Current);
        Assert.False(AiUsageContext.ExcludedFromBudget);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("0")]
    public async Task RouteWithoutStoryId_LeavesContextEmpty(string? storyId)
    {
        var (current, excluded) = await RunAsync(storyId);

        Assert.Null(current);
        Assert.False(excluded);
    }

    [Fact]
    public async Task ActionThrows_ContextIsRestored()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new StoryAiUsageAttribute().OnActionExecutionAsync(Context("148"), () => throw new InvalidOperationException()));

        Assert.Null(AiUsageContext.Current);
    }

    [Theory]
    [InlineData(typeof(ReviewController))]
    [InlineData(typeof(StoryPackageConfirmationController))]
    [InlineData(typeof(CreatorAuthoringController))]
    [InlineData(typeof(MediaGenerationController))]
    [InlineData(typeof(CreatorMediaUploadsController))]
    public void ReviewControllers_HaveStoryAiUsage(Type controller) =>
        Assert.Single(controller.GetCustomAttributes(typeof(StoryAiUsageAttribute), true));
}
