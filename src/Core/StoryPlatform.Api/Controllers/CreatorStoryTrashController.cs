using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;

namespace StoryPlatform.Api.Controllers;

[Authorize]
[Route("api/v1/creator/stories")]
[HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
public sealed class CreatorStoryTrashController(ICreatorStoryTrashService trashService) : BaseApiController
{
    [HttpGet("trash")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<CreatorTrashedStoryDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PagedResult<CreatorTrashedStoryDto>>>> ListTrash(
        CancellationToken ct,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20) =>
        Ok(ApiResponse<PagedResult<CreatorTrashedStoryDto>>.Ok(
            await trashService.ListTrashAsync(GetCurrentUserId(), pageIndex, pageSize, ct)));

    [HttpPost("{storyId:int}/trash")]
    [ProducesResponseType(typeof(ApiResponse<CreatorTrashActionResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<CreatorTrashActionResultDto>>> MoveToTrash(
        int storyId, CancellationToken ct) =>
        Ok(ApiResponse<CreatorTrashActionResultDto>.Ok(
            await trashService.MoveToTrashAsync(GetCurrentUserId(), storyId, ct)));

    [HttpDelete("trash/{storyId:int}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteFromTrash(
        int storyId, CancellationToken ct)
    {
        await trashService.DeleteFromTrashAsync(GetCurrentUserId(), storyId, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    [HttpPost("{storyId:int}/restore")]
    [ProducesResponseType(typeof(ApiResponse<CreatorDraftDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<CreatorDraftDto>>> RestoreFromTrash(
        int storyId, CancellationToken ct) =>
        Ok(ApiResponse<CreatorDraftDto>.Ok(
            await trashService.RestoreFromTrashAsync(GetCurrentUserId(), storyId, ct)));
}
