using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Thống kê theo kỳ cho Administrator, mỗi tab có một API riêng.
/// </summary>
public class AdminStatisticsController(IAdminStatisticsService adminStatistics) : BaseApiController
{
    /// <summary>
    /// Lấy thống kê doanh thu theo kỳ, lọc theo gói, loại gói, trạng thái giao dịch và cách xác nhận thanh toán.
    /// Trả thêm số liệu kỳ trước khi <c>compare=true</c>.
    /// </summary>
    [HttpGet("revenue")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<RevenueStatsTabDto>>> Revenue(
        [FromQuery] RevenueStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetRevenueAsync(query, ct);
        return HandleResult(result, "Lấy thống kê doanh thu thành công.");
    }

    /// <summary>
    /// Lấy thống kê tài khoản phụ huynh theo kỳ, lọc theo trạng thái tài khoản và tình trạng mua gói.
    /// Trả thêm số liệu kỳ trước khi <c>compare=true</c>.
    /// </summary>
    [HttpGet("users")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<UsersStatsTabDto>>> Users(
        [FromQuery] UsersStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetUsersAsync(query, ct);
        return HandleResult(result, "Lấy thống kê người dùng thành công.");
    }

    /// <summary>
    /// Lấy thống kê truyện và lượt đọc hoàn thành theo kỳ, lọc theo trạng thái, danh mục, nguồn và phạm vi truyện.
    /// Trả thêm số liệu kỳ trước khi <c>compare=true</c>.
    /// </summary>
    [HttpGet("content")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<ContentStatsTabDto>>> Content(
        [FromQuery] ContentStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetContentAsync(query, ct);
        return HandleResult(result, "Lấy thống kê nội dung thành công.");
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

    /// <summary>
    /// Lấy thống kê lượt AI đã cấp, đã dùng và đã hoàn trả theo kỳ, lọc theo nguồn cấp.
    /// Trả thêm số liệu kỳ trước khi <c>compare=true</c>.
    /// </summary>
    [HttpGet("credits")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<CreditsStatsTabDto>>> Credits(
        [FromQuery] CreditsStatsQuery query, CancellationToken ct)
    {
        var result = await adminStatistics.GetCreditsAsync(query, ct);
        return HandleResult(result, "Lấy thống kê lượt AI thành công.");
    }
}
