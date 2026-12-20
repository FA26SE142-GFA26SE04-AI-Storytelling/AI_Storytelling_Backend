using System.Globalization;
using Microsoft.AspNetCore.Mvc.Filters;
using StoryPlatform.Application.Abstractions.AI;

namespace StoryPlatform.Api.Extensions;

/// <summary>
/// Token AI API phát sinh trong request được ghi vào truyện có <c>storyId</c> trên route, để thống kê chi phí theo truyện không
/// thiếu. Không trừ vào ngân sách lượt của người dùng.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class StoryAiUsageAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var value = Convert.ToString(context.RouteData.Values["storyId"], CultureInfo.InvariantCulture);
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var storyId) || storyId <= 0)
        {
            await next();
            return;
        }

        using (AiUsageContext.Begin(storyId, null, excludedFromBudget: true))
            await next();
    }
}
