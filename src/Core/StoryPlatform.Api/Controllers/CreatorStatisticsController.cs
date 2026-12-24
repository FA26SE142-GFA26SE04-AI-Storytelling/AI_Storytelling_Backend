using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Thống kê của Content Creator trên truyện của chính họ (F-20, F-21). Mã Creator luôn lấy từ token đăng nhập,
/// không nhận từ request; kết quả chỉ là số tổng hợp, không có dữ liệu của trẻ.
/// </summary>
public class CreatorStatisticsController : BaseApiController
{
    private readonly ICreatorStatisticsService _creatorStatisticsService;

    public CreatorStatisticsController(ICreatorStatisticsService creatorStatisticsService)
    {
        _creatorStatisticsService = creatorStatisticsService;
    }

    /// <summary>
    /// Lượt xem, yêu thích, đọc hoàn thành, đọc hợp lệ và tỷ lệ hoàn thành của từng truyện đang Published và tổng của kỳ.
    /// Truyền storyId để xem một truyện; truyện của Creator khác trả 403.
    /// </summary>
    [HttpGet("reading")]
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    public async Task<ActionResult<ApiResponse<CreatorReadingStatisticsDto>>> GetReading(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, [FromQuery] int? storyId,
        CancellationToken cancellationToken)
    {
        var result = await _creatorStatisticsService.GetReadingAsync(
            GetCurrentUserId(), periodStart, periodEnd, storyId, cancellationToken);
        return HandleResult(result, "Lấy thống kê lượt đọc thành công.");
    }

    /// <summary>
    /// Số truyện theo trạng thái, kết quả gửi duyệt trong kỳ, lượt AI / lượt gửi còn lại và tiến độ Creator đối tác (F-22).
    /// Chỉ số của chính Creator đăng nhập; không nhận mã Creator hay truyện từ request.
    /// </summary>
    [HttpGet("content")]
    [HasPermission(Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<CreatorContentStatisticsDto>>> GetContent(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken cancellationToken)
    {
        var result = await _creatorStatisticsService.GetContentAsync(
            GetCurrentUserId(), periodStart, periodEnd, cancellationToken);
        return HandleResult(result, "Lấy thống kê nội dung thành công.");
    }

    /// <summary>
    /// Thu nhập dự kiến của Creator theo kỳ và từng truyện: lượt đọc hợp lệ của mình × quỹ Creator ÷ tổng lượt đọc
    /// Ngày đã chốt dùng số đã cộng vào số dư; ngày chưa chốt chỉ ước tính tới hôm nay. Truyện của Creator khác trả 403.
    /// </summary>
    [HttpGet("revenue")]
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    public async Task<ActionResult<ApiResponse<CreatorRevenueStatisticsDto>>> GetRevenue(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, [FromQuery] int? storyId,
        CancellationToken cancellationToken)
    {
        var result = await _creatorStatisticsService.GetRevenueAsync(
            GetCurrentUserId(), periodStart, periodEnd, storyId, cancellationToken);
        return HandleResult(result, "Lấy thống kê thu nhập dự kiến thành công.");
    }
}
