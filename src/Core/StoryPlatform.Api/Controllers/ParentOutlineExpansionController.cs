using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion;

namespace StoryPlatform.Api.Controllers;

[HasPermission(Permissions.Parent.StoryAuthor)]
[Route("api/v1/parent/stories/{storyId:int}/outline-expansions")]
[RequestSizeLimit(1_000_000)]
[ProducesResponseType(typeof(ApiResponse<object>), 400)]
[ProducesResponseType(typeof(ApiResponse<object>), 401)]
[ProducesResponseType(typeof(ApiResponse<object>), 403)]
[ProducesResponseType(typeof(ApiResponse<object>), 404)]
[ProducesResponseType(typeof(ApiResponse<object>), 409)]
[ProducesResponseType(typeof(ApiResponse<object>), 429)]
[ProducesResponseType(typeof(ApiResponse<object>), 502)]
[ProducesResponseType(typeof(ApiResponse<object>), 504)]
public sealed class ParentOutlineExpansionController(IOutlineExpansionService service) : BaseApiController
{
    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineExpansionDto>>> Create(int storyId, CreateOutlineExpansionRequest request, CancellationToken ct) =>
        StatusCode(201, ApiResponse<OutlineExpansionDto>.Ok(await service.CreateAsync(GetCurrentUserId(), storyId, request, ct)));

    [HttpPost("{expansionId:int}/draft")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineExpansionDto>>> Draft(int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct)
    {
        var result = await service.DraftAsync(GetCurrentUserId(), storyId, expansionId, request, ct);
        if (result.IsRunning) Response.Headers.Location = result.PollUrl;
        return StatusCode(result.IsRunning ? 202 : 200, ApiResponse<OutlineExpansionDto>.Ok(result));
    }

    [HttpGet("{expansionId:int}")]
    public async Task<ActionResult<ApiResponse<OutlineExpansionDto>>> Get(int storyId, int expansionId, CancellationToken ct) =>
        Ok(ApiResponse<OutlineExpansionDto>.Ok(await service.GetAsync(GetCurrentUserId(), storyId, expansionId, ct)));

    [HttpPost("{expansionId:int}/cancel")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineExpansionDto>>> Cancel(int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct) =>
        Ok(ApiResponse<OutlineExpansionDto>.Ok(await service.CancelAsync(GetCurrentUserId(), storyId, expansionId, request, ct)));

    [HttpPost("{expansionId:int}/close")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineExpansionDto>>> Close(int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct) =>
        Ok(ApiResponse<OutlineExpansionDto>.Ok(await service.CloseAsync(GetCurrentUserId(), storyId, expansionId, request, ct)));
}
