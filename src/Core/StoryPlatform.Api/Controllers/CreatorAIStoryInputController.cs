using StoryPlatform.Api.Extensions;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

[ApiController]
[HasPermission(Permissions.Creator.Studio)]
[Route("api/v1/creator/ai-story-input")]
public sealed class CreatorAIStoryInputController : ControllerBase
{
    private readonly IAIStoryInputService _service;

    public CreatorAIStoryInputController(IAIStoryInputService service)
    {
        _service = service;
    }

    [HttpGet("context")]
    public async Task<ActionResult<ApiResponse<CreatorAIStoryInputContextDto>>> GetContext(
        string ageBand = "6-8", int readingLevel = 2, string language = "vi", CancellationToken cancellationToken = default)
    {
        var result = await _service.GetCreatorContextAsync(GetCurrentUserId(), ageBand, readingLevel, language, cancellationToken);
        return Ok(ApiResponse<CreatorAIStoryInputContextDto>.Ok(result));
    }
    [HttpPost("input-warnings")]
    public ActionResult<ApiResponse<IReadOnlyList<AIStoryInputWarningDto>>> GetInputWarnings(
        [FromBody] AIStoryInputWarningsRequestDto request) =>
        Ok(ApiResponse<IReadOnlyList<AIStoryInputWarningDto>>.Ok(_service.GetInputWarnings(request)));

    [HttpPost("suggest-elements")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<StoryElementSuggestionDto>>> SuggestElements(
        [FromBody] SuggestStoryElementsRequestDto request, CancellationToken cancellationToken) =>
        Ok(ApiResponse<StoryElementSuggestionDto>.Ok(
            await _service.SuggestElementsAsync(GetCurrentUserId(), request, creator: true, cancellationToken), "Đã gợi ý."));

    [HttpPost("requests")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<AIStoryInputProgressDto>>> Submit(
        [FromBody] SubmitCreatorAIStoryInputRequestDto request,
        CancellationToken cancellationToken)
    {
        var result = await _service.SubmitCreatorAsync(GetCurrentUserId(), request, cancellationToken);
        return ToInputResult(result);
    }

    [HttpGet("stories/{storyId:int}/saved-input")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ApiResponse<CreatorSavedStoryInputDto?>>> GetSavedInput(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _service.GetCreatorSavedInputAsync(GetCurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<CreatorSavedStoryInputDto?>.Ok(result));
    }

    [HttpGet("stories/{storyId:int}/requests/{requestId:int}")]
    public async Task<ActionResult<ApiResponse<AIStoryInputProgressDto>>> GetProgress(
        int storyId,
        int requestId,
        CancellationToken cancellationToken)
    {
        var result = await _service.GetProgressAsync(GetCurrentUserId(), storyId, requestId, cancellationToken);
        return Ok(ApiResponse<AIStoryInputProgressDto>.Ok(result, "Lấy trạng thái kiểm tra input thành công."));
    }

    [HttpPost("stories/{storyId:int}/requests/{requestId:int}/retry")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<AIStoryInputProgressDto>>> Retry(
        int storyId,
        int requestId,
        [FromBody] RetryAIStoryInputRequestDto request,
        CancellationToken cancellationToken)
    {
        var result = await _service.RetryAsync(GetCurrentUserId(), storyId, requestId, request, cancellationToken);
        return ToInputResult(result);
    }

    private ActionResult<ApiResponse<AIStoryInputProgressDto>> ToInputResult(AIStoryInputProgressDto result)
    {
        var message = result.InputStatus switch
        {
            "input_accepted" => "Input đã được chấp nhận và đang chờ bàn giao Generate Outline.",
            "input_blocked" => result.FallbackMessage ?? "Input bị chặn bởi Safety Policy.",
            "input_check_failed" => result.FallbackMessage ?? "Không thể hoàn tất kiểm tra input.",
            _ => "Input đang được kiểm tra."
        };
        var response = result.InputStatus is "input_accepted" or "checking_input"
            ? ApiResponse<AIStoryInputProgressDto>.Ok(result, message)
            : new ApiResponse<AIStoryInputProgressDto>
            {
                Success = false,
                Message = message,
                Data = result,
                Errors = result.ReasonCode is null ? null : [result.ReasonCode]
            };

        return result.InputStatus switch
        {
            "input_accepted" or "checking_input" => StatusCode(StatusCodes.Status202Accepted, response),
            "input_blocked" => StatusCode(StatusCodes.Status422UnprocessableEntity, response),
            "input_check_failed" when result.ReasonCode == "RESTRICTED_CONTENT_REQUIRES_REVIEW" =>
                StatusCode(StatusCodes.Status422UnprocessableEntity, response),
            "input_check_failed" when result.ReasonCode is "INPUT_CONTEXT_CHANGED" or "AUTHORIZATION_OR_CHILD_CHANGED" =>
                StatusCode(StatusCodes.Status409Conflict, response),
            "input_check_failed" => StatusCode(StatusCodes.Status503ServiceUnavailable, response),
            _ => Ok(response)
        };
    }

    private int GetCurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId))
        {
            throw new UnauthorizedAccessException();
        }

        return userId;
    }
}
