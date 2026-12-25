using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Hàng đợi kiểm duyệt dùng chung (Luồng 5 — Moderation view).
/// </summary>
[HasPermission(Permissions.Moderation.QueueProcess)]
public class ModerationQueueController : BaseApiController
{
    private readonly IModerationQueueService _queueService;

    private readonly IModerationReviewViewService _reviewViewService;

    private readonly IModerationStatisticsService _statisticsService;

    public ModerationQueueController(
        IModerationQueueService queueService, IModerationReviewViewService reviewViewService,
        IModerationStatisticsService statisticsService)
    {
        _queueService = queueService;
        _reviewViewService = reviewViewService;
        _statisticsService = statisticsService;
    }

    /// <summary>
    /// Thống kê hàng đợi và SLA (F-19): số mục chờ / đang nhận / quá hạn và số mục Moderator này đã quyết định trong kỳ.
    /// Chỉ Moderator; Administrator không dùng được endpoint này.
    /// </summary>
    [HttpGet("statistics")]
    [HasPermission(Permissions.Moderation.StatisticsView)]
    public async Task<ActionResult<ApiResponse<ModerationStatisticsDto>>> GetStatistics(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken cancellationToken)
    {
        var result = await _statisticsService.GetAsync(GetCurrentUserId(), periodStart, periodEnd, cancellationToken);
        return HandleResult(result, "Lấy thống kê hàng đợi kiểm duyệt thành công.");
    }

    /// <summary>
    /// Thống kê bé đọc (tổng hợp, ẩn danh) cho Moderator: cùng số liệu với tab Học tập của Administrator,
    /// không có danh tính bé hay phụ huynh.
    /// </summary>
    [HttpGet("statistics/learning")]
    [HasPermission(Permissions.Moderation.StatisticsView)]
    public async Task<ActionResult<ApiResponse<LearningStatsTabDto>>> GetLearningStatistics(
        [FromQuery] LearningStatsQuery query, [FromServices] IAdminStatisticsService adminStatistics,
        CancellationToken cancellationToken)
    {
        var result = await adminStatistics.GetLearningAsync(query, cancellationToken);
        return HandleResult(result, "Lấy thống kê bé đọc thành công.");
    }

    /// <summary>"Xem để rà soát": cấp quyền đọc tạm (thời hạn do Admin cấu hình) cho nội dung đã công khai (ghi audit).</summary>
    [HttpPost("review-views")]
    public async Task<ActionResult<ApiResponse<ModerationReviewViewDto>>> GrantReviewView(
        [FromBody] GrantReviewViewRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _reviewViewService.GrantAsync(GetCurrentUserId(), request, cancellationToken);
        return HandleResult(result, $"Đã cấp quyền xem trong {(result.ExpiresAt - result.GrantedAt).TotalHours:0} giờ.");
    }

    /// <summary>Xem hàng đợi: lọc theo loại, ưu tiên, trạng thái, quá hạn.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<ModerationItemSummaryDto>>>> List(
        [FromQuery] ModerationQueueQueryDto query, CancellationToken cancellationToken)
    {
        var result = await _queueService.ListAsync(GetCurrentUserId(), query, cancellationToken);
        return HandleResult(result, "Lấy hàng đợi kiểm duyệt thành công.");
    }

    /// <summary>Nhận xử lý một mục đang chờ.</summary>
    [HttpPost("{itemId:int}/claim")]
    public async Task<ActionResult<ApiResponse<ModerationItemDetailDto>>> Claim(
        int itemId, CancellationToken cancellationToken)
    {
        var result = await _queueService.ClaimAsync(GetCurrentUserId(), itemId, cancellationToken);
        return HandleResult(result, "Đã nhận xử lý mục kiểm duyệt.");
    }

    /// <summary>Mở mục đang do mình nhận (ghi audit mỗi lượt mở).</summary>
    [HttpGet("{itemId:int}")]
    public async Task<ActionResult<ApiResponse<ModerationItemDetailDto>>> Open(
        int itemId, CancellationToken cancellationToken)
    {
        var result = await _queueService.OpenAsync(GetCurrentUserId(), itemId, cancellationToken);
        return HandleResult(result, "Mở mục kiểm duyệt thành công.");
    }
}
