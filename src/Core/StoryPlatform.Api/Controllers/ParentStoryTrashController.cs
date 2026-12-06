using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.ParentAuthoring;

namespace StoryPlatform.Api.Controllers;

[HasPermission(Permissions.Parent.StoryAuthor)]
[Route("api/v1/parent/stories")]
public sealed class ParentStoryTrashController(ParentStoryTrashService service) : BaseApiController
{
    [HttpGet("trash")]
    public async Task<ActionResult<ApiResponse<PagedResult<CreatorTrashedStoryDto>>>> List(
        CancellationToken ct, int pageIndex = 1, int pageSize = 20) =>
        Ok(ApiResponse<PagedResult<CreatorTrashedStoryDto>>.Ok(await service.ListAsync(GetCurrentUserId(), pageIndex, pageSize, ct)));

    [HttpPost("{storyId:int}/trash")]
    public async Task<ActionResult<ApiResponse<CreatorTrashActionResultDto>>> Move(
        int storyId, CancellationToken ct, [FromQuery] bool confirm = false) =>
        Ok(ApiResponse<CreatorTrashActionResultDto>.Ok(await service.MoveAsync(GetCurrentUserId(), storyId, ct, confirm)));

    [HttpDelete("trash/{storyId:int}")]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteNow(
        int storyId, CancellationToken ct, [FromQuery] bool confirm = false) =>
        Ok(ApiResponse<bool>.Ok(await service.DeleteNowAsync(GetCurrentUserId(), storyId, ct, confirm)));

    [HttpPost("{storyId:int}/restore")]
    public async Task<ActionResult<ApiResponse<bool>>> Restore(int storyId, CancellationToken ct) =>
        Ok(ApiResponse<bool>.Ok(await service.RestoreAsync(GetCurrentUserId(), storyId, ct)));
}
