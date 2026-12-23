using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

public class StoryController : BaseApiController
{
    private readonly IStoryService _storyService;

    public StoryController(IStoryService storyService)
    {
        _storyService = storyService;
    }

    /// <summary>
    /// Lấy danh sách truyện của chính phụ huynh đang đăng nhập (không kèm nội dung), có bộ lọc và phân trang
    /// </summary>
    [HttpGet]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<PagedResult<StoryDto>>>> GetStories(
        [FromQuery] StoryFilterRequestDto filter, 
        CancellationToken cancellationToken)
    {
        var result = await _storyService.GetStoriesAsync(GetCurrentUserId(), filter, cancellationToken);
        return HandleResult(result, "Lấy danh sách truyện thành công.");
    }

    /// <summary>
    /// Đếm truyện của chính phụ huynh đang đăng nhập theo trạng thái, công khai và nguồn (cùng tập truyện với danh sách)
    /// </summary>
    [HttpGet("summary")]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<StorySummaryDto>>> GetStorySummary(CancellationToken cancellationToken)
    {
        var summary = await _storyService.GetStorySummaryAsync(GetCurrentUserId(), cancellationToken);
        return HandleResult(summary, "Lấy số lượng truyện thành công.");
    }

    /// <summary>
    /// Lấy chi tiết truyện theo ID (chỉ truyện của chính phụ huynh đang đăng nhập)
    /// </summary>
    [HttpGet("{id:int}")]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<StoryDto>>> GetStoryById(
        int id, 
        CancellationToken cancellationToken)
    {
        var story = await _storyService.GetStoryByIdAsync(id, GetCurrentUserId(), cancellationToken);
        return HandleResult(story, "Lấy chi tiết truyện thành công.");
    }

    /// <summary>
    /// Tạo câu chuyện mới (yêu cầu đăng nhập)
    /// </summary>
    [HttpPost]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<StoryDto>>> CreateStory(
        [FromBody] CreateStoryRequestDto request, 
        CancellationToken cancellationToken)
    {
        var currentUserId = GetCurrentUserId();
        var story = await _storyService.CreateStoryAsync(currentUserId, request, cancellationToken);
        return StatusCode(201, ApiResponse<StoryDto>.Ok(story, "Tạo câu chuyện thành công."));
    }

    /// <summary>
    /// Chỉnh sửa câu chuyện (yêu cầu là tác giả)
    /// </summary>
    [HttpPut("{id:int}")]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<StoryDto>>> UpdateStory(
        int id, 
        [FromBody] UpdateStoryRequestDto request, 
        CancellationToken cancellationToken)
    {
        var currentUserId = GetCurrentUserId();
        var story = await _storyService.UpdateStoryAsync(id, currentUserId, request, cancellationToken);
        return HandleResult(story, "Cập nhật câu chuyện thành công.");
    }

    /// <summary>
    /// Xóa câu chuyện (Soft Delete - yêu cầu là tác giả)
    /// </summary>
    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteStory(
        int id, 
        CancellationToken cancellationToken)
    {
        var currentUserId = GetCurrentUserId();
        var result = await _storyService.DeleteStoryAsync(id, currentUserId, cancellationToken);
        return HandleResult(result, "Xóa câu chuyện thành công.");
    }

    /// <summary>
    /// Phát hành câu chuyện công khai (Publish)
    /// </summary>
    [HttpPatch("{id:int}/publish")]
    [HasPermission(Permissions.Parent.StoryAuthor)]
    public async Task<ActionResult<ApiResponse<bool>>> PublishStory(
        int id, 
        CancellationToken cancellationToken)
    {
        var currentUserId = GetCurrentUserId();
        var result = await _storyService.PublishStoryAsync(id, currentUserId, cancellationToken);
        return HandleResult(result, "Phát hành câu chuyện thành công.");
    }
}
