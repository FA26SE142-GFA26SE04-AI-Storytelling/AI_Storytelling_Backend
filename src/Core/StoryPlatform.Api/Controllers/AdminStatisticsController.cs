using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Thống kê theo kỳ cho Administrator, mỗi tab có một API riêng.
/// </summary>
public class AdminStatisticsController(IAdminStatisticsService adminStatistics) : BaseApiController
{
    /// <summary>
    /// Lấy ngày bắt đầu có dữ liệu phụ huynh và ngày hiện tại theo UTC.
    /// </summary>
    [HttpGet("meta")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<StatsMetaDto>>> Meta(CancellationToken ct)
    {
        var result = await adminStatistics.GetMetaAsync(ct);
        return HandleResult(result, "Lấy mốc dữ liệu thống kê thành công.");
    }

    /// <summary>
    /// Lấy thống kê AI và an toàn theo kỳ, lọc theo phạm vi truyện.
    /// </summary>
    [HttpGet("ai-safety")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AiSafetyStatsTabDto>>> AiSafety(
        [FromQuery] AiSafetyStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetAiSafetyAsync(query, ct);
        return HandleResult(result, "Lấy thống kê AI và an toàn thành công.");
    }

    /// <summary>
    /// Lấy thống kê học tập của bé theo kỳ, lọc theo nhóm tuổi và nguồn truyện.
    /// </summary>
    [HttpGet("learning")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<LearningStatsTabDto>>> Learning(
        [FromQuery] LearningStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetLearningAsync(query, ct);
        return HandleResult(result, "Lấy thống kê học tập thành công.");
    }

    /// <summary>
    /// Lấy thống kê toàn cảnh và phễu phụ huynh mới theo kỳ.
    /// </summary>
    [HttpGet("overview")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<OverviewStatsTabDto>>> Overview(
        [FromQuery] AdminStatisticsQueryDto query, CancellationToken ct)
    {
        var result = await adminStatistics.GetOverviewAsync(query, ct);
        return HandleResult(result, "Lấy thống kê toàn cảnh thành công.");
    }

    /// <summary>
    /// Lấy thống kê doanh thu theo kỳ, lọc theo gói và loại gói.
    /// Trả thêm số liệu kỳ trước khi <c>compare=true</c>. Danh sách giao dịch chỉ kèm tên người mua khi có quyền quản lý thanh toán.
    /// </summary>
    [HttpGet("revenue")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<RevenueStatsTabDto>>> Revenue(
        [FromQuery] RevenueStatsQuery query, [FromServices] IPermissionService permissions, CancellationToken ct)
    {
        var canSeePayers = await permissions.RoleHasAsync(GetCurrentUserRole() ?? "", Permissions.Admin.PaymentManage, ct);
        var result = await adminStatistics.GetRevenueAsync(query, canSeePayers, ct);
        return HandleResult(result, "Lấy thống kê doanh thu thành công.");
    }

    /// <summary>
    /// Lấy thống kê token và chi phí AI theo kỳ, lọc theo phạm vi truyện; kèm số liệu để chỉnh ngân sách token mỗi lượt.
    /// </summary>
    [HttpGet("ai-cost")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AiCostStatsTabDto>>> AiCost(
        [FromQuery] AiCostStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetAiCostAsync(query, ct);
        return HandleResult(result, "Lấy thống kê chi phí AI thành công.");
    }

    /// <summary>
    /// Lấy thống kê lỗi AI người dùng hay gặp theo kỳ, lọc theo phạm vi truyện, bước và nguồn lỗi.
    /// Chỉ tính lỗi còn được lưu; lỗi đã bị ghi đè khi thử lại không có ở đây.
    /// </summary>
    [HttpGet("ai-errors")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AiErrorStatsTabDto>>> AiErrors(
        [FromQuery] AiErrorStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetAiErrorsAsync(query, ct);
        return HandleResult(result, "Lấy thống kê lỗi AI thành công.");
    }

    /// <summary>
    /// Lấy thống kê nhà sáng tạo theo kỳ, lọc theo cấp và trạng thái tài khoản.
    /// Hỗ trợ tìm kiếm, sắp xếp và phân trang bảng nhà sáng tạo.
    /// </summary>
    [HttpGet("creators")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<CreatorsStatsTabDto>>> Creators(
        [FromQuery] CreatorsStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetCreatorsAsync(query, ct);
        return HandleResult(result, "Lấy thống kê nhà sáng tạo thành công.");
    }
}
