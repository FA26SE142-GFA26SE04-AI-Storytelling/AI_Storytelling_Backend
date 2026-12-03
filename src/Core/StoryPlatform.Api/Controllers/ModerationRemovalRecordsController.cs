using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Moderator rà soát ý tưởng đầu vào (Saved Input) của truyện bị gỡ &amp; khóa để cấp/thu hồi quyền dùng lại ý tưởng.
/// </summary>
[HasPermission(Permissions.Moderation.ReportReview)]
[Route("api/v1/moderation")]
public class ModerationRemovalRecordsController(IStoryIdeaReuseService ideaReuseService) : BaseApiController
{
    [HttpGet("removal-records")]
    public async Task<ActionResult<ApiResponse<PagedResult<RemovalRecordSummaryDto>>>> GetRemovalRecords(
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool? hasSavedInput = null,
        [FromQuery] bool? ideaReuseAllowed = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ideaReuseService.ListRemovalRecordsAsync(
            GetCurrentUserId(), pageIndex, pageSize, hasSavedInput, ideaReuseAllowed, cancellationToken);
        return HandleResult(result, "Lấy danh sách hồ sơ gỡ truyện thành công.");
    }

    [HttpGet("stories/{storyId:int}/saved-input-review")]
    public async Task<ActionResult<ApiResponse<SavedInputReviewDetailDto>>> GetSavedInputReview(
        int storyId,
        CancellationToken cancellationToken = default)
    {
        var result = await ideaReuseService.GetSavedInputReviewAsync(
            GetCurrentUserId(), storyId, cancellationToken);
        return HandleResult(result, "Lấy chi tiết kiểm duyệt ý tưởng đầu vào thành công.");
    }

    [HttpPut("stories/{storyId:int}/saved-input-review")]
    public async Task<ActionResult<ApiResponse<IdeaReuseReviewDto>>> ReviewSavedInput(
        int storyId,
        [FromBody] ReviewSavedInputRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var result = await ideaReuseService.ReviewSavedInputAsync(
            GetCurrentUserId(), storyId, request, cancellationToken);
        return HandleResult(result, "Đã cập nhật quyết định dùng lại ý tưởng.");
    }
}
