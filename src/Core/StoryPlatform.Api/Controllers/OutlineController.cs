using StoryPlatform.Api.Extensions;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Outline.DTOs;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

[ApiController]
[HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
[Route("api/v1/stories/{storyId:int}/outline")]
public sealed class OutlineController : ControllerBase
{
    private readonly IOutlineService _service;

    public OutlineController(IOutlineService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<OutlineProgressDto>>> GetCurrent(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _service.GetCurrentAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<OutlineProgressDto>.Ok(result));
    }

    [HttpGet("versions")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<OutlineVersionDto>>>> GetVersions(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _service.GetVersionsAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<OutlineVersionDto>>.Ok(result));
    }

    [HttpGet("versions/{versionNo:int}")]
    public async Task<ActionResult<ApiResponse<OutlineVersionDto>>> GetVersion(
        int storyId, int versionNo, CancellationToken cancellationToken)
    {
        var result = await _service.GetVersionAsync(CurrentUserId(), storyId, versionNo, cancellationToken);
        return Ok(ApiResponse<OutlineVersionDto>.Ok(result));
    }

    [HttpPut("versions/{versionNo:int}")]
    public async Task<ActionResult<ApiResponse<OutlineVersionDto>>> Edit(
        int storyId, int versionNo, [FromBody] EditOutlineRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.EditAsync(CurrentUserId(), storyId, versionNo, input, cancellationToken);
        return Ok(ApiResponse<OutlineVersionDto>.Ok(result, "Đã tạo phiên bản outline chỉnh sửa mới."));
    }

    /// <summary>Sửa Nhân vật/Bối cảnh ở bước dàn ý; sau đó phải viết lại (hoặc sửa) dàn ý rồi mới duyệt.</summary>
    [HttpPut("story-elements")]
    public async Task<ActionResult<ApiResponse<OutlineProgressDto>>> UpdateStoryElements(
        int storyId, [FromBody] UpdateStoryElementsRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.UpdateStoryElementsAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Ok(ApiResponse<OutlineProgressDto>.Ok(result, "Đã lưu nhân vật và bối cảnh. Hãy viết lại dàn ý trước khi duyệt."));
    }

    /// <summary>Nhờ AI viết lại một phần dàn ý theo lời dặn. Chỉ trả đề xuất; muốn dùng thì lưu bằng API sửa dàn ý.</summary>
    [HttpPost("versions/{versionNo:int}/section-edits")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineSectionProposalDto>>> EditSectionWithAi(
        int storyId, int versionNo, [FromBody] EditOutlineSectionRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.EditSectionWithAiAsync(CurrentUserId(), storyId, versionNo, input, cancellationToken);
        return Ok(ApiResponse<OutlineSectionProposalDto>.Ok(result));
    }

    [HttpPost("versions/{versionNo:int}/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineProgressDto>>> Regenerate(
        int storyId, int versionNo, [FromBody] RegenerateOutlineRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.RegenerateAsync(CurrentUserId(), storyId, versionNo, input, cancellationToken);
        return Accepted(ApiResponse<OutlineProgressDto>.Ok(result, "Đã ghi nhận yêu cầu regenerate outline."));
    }

    [HttpPost("retry")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<OutlineProgressDto>>> RetryInitial(
        int storyId, [FromBody] RetryOutlineRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.RetryInitialAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Accepted(ApiResponse<OutlineProgressDto>.Ok(result, "Đã ghi nhận yêu cầu retry initial outline."));
    }

    [HttpPost("versions/{versionNo:int}/approve")]
    public async Task<ActionResult<ApiResponse<OutlineProgressDto>>> Approve(
        int storyId, int versionNo, [FromBody] ApproveOutlineRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.ApproveAsync(CurrentUserId(), storyId, versionNo, input, cancellationToken);
        return Accepted(ApiResponse<OutlineProgressDto>.Ok(result, "Outline đã được duyệt và đang chờ Phase 3."));
    }

    [HttpPost("versions/{versionNo:int}/reject")]
    public async Task<ActionResult<ApiResponse<OutlineProgressDto>>> Reject(
        int storyId, int versionNo, [FromBody] RejectOutlineRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _service.RejectAsync(CurrentUserId(), storyId, versionNo, input, cancellationToken);
        return Ok(ApiResponse<OutlineProgressDto>.Ok(result, "Outline đã bị từ chối."));
    }

    private int CurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return int.TryParse(value, out var userId) ? userId : throw new UnauthorizedAccessException();
    }
}
