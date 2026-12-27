using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Ngân sách token của lượt tạo truyện AI đang giữ: xem đã dùng bao nhiêu, và dùng thêm 1 lượt khi đã hết.
/// Chỉ chủ truyện (phụ huynh sở hữu hồ sơ trẻ hoặc Creator tác giả); token của trẻ bị chặn bởi policy mặc định.
/// </summary>
[ApiController]
[HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
[Route("api/v1/stories/{storyId:int}/ai-budget")]
public sealed class StoryAiBudgetController : ControllerBase
{
    private readonly ITokenQuotaService _tokenQuota;

    public StoryAiBudgetController(ITokenQuotaService tokenQuota)
    {
        _tokenQuota = tokenQuota;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<StoryAiBudgetDto>>> Get(int storyId, CancellationToken cancellationToken)
    {
        var result = await _tokenQuota.GetStoryAiBudgetForUserAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<StoryAiBudgetDto>.Ok(result));
    }

    [HttpPost("top-up")]
    public async Task<ActionResult<ApiResponse<StoryAiBudgetDto>>> TopUp(int storyId, CancellationToken cancellationToken)
    {
        var result = await _tokenQuota.TopUpStoryAiBudgetForUserAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<StoryAiBudgetDto>.Ok(result, "Đã cập nhật lượt tạo truyện AI."));
    }

    private int CurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return int.TryParse(value, out var userId) ? userId : throw new UnauthorizedAccessException();
    }
}
