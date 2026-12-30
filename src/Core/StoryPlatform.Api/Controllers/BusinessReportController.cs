using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.BusinessReports.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Tổng hợp và publish Business Report định kỳ (Bước 5.5) và thống kê doanh thu (F-15) và tài khoản người dùng (F-16) theo kỳ.
/// </summary>
public class BusinessReportController : BaseApiController
{
    private readonly IBusinessReportService _businessReportService;
    private readonly IRevenueStatisticsService _revenueStatisticsService;
    private readonly IUserAccountStatisticsService _userAccountStatisticsService;
    private readonly ICreatorStatisticsService _creatorStatisticsService;

    public BusinessReportController(
        IBusinessReportService businessReportService, IRevenueStatisticsService revenueStatisticsService,
        IUserAccountStatisticsService userAccountStatisticsService, ICreatorStatisticsService creatorStatisticsService)
    {
        _businessReportService = businessReportService;
        _revenueStatisticsService = revenueStatisticsService;
        _userAccountStatisticsService = userAccountStatisticsService;
        _creatorStatisticsService = creatorStatisticsService;
    }

    /// <summary>
    /// Tổng hợp một Business Report mới cho một kỳ (trạng thái Compiling), kèm số liệu doanh thu, tài khoản và Creator.
    /// Kỳ đã kết thúc thì số liệu được chốt ngay, trừ báo cáo của tháng vừa hết phải chờ chốt thu nhập tác giả
    /// (AwaitingEarningsClose = true); chưa chốt thì báo cáo là tạm tính (IsFinalized = false), mỗi lần đọc tính lại. Kỳ tính trọn ngày theo UTC, gồm cả ngày PeriodEnd, và không được chồng lên báo cáo đã có.
    /// </summary>
    [HttpPost("generate")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AdminBusinessReportDto>>> Generate(
        [FromBody] GenerateBusinessReportRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _businessReportService.GenerateAsync(GetCurrentUserId(), request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created,
            ApiResponse<AdminBusinessReportDto>.Ok(result, "Tổng hợp Business Report thành công."));
    }

    /// <summary>
    /// Publish một Business Report đang Compiling: đánh dấu là bản chính thức, không hoàn tác.
    /// Kỳ chưa kết thúc hoặc thu nhập tác giả của tháng chưa chốt trả 409; báo cáo chưa chốt được chốt số liệu trước khi publish.
    /// </summary>
    [HttpPost("{reportId:int}/publish")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AdminBusinessReportDto>>> Publish(
        int reportId, CancellationToken cancellationToken)
    {
        var result = await _businessReportService.PublishAsync(GetCurrentUserId(), reportId, cancellationToken);
        return HandleResult(result, "Publish Business Report thành công.");
    }

    /// <summary>
    /// Lấy Business Report được publish gần nhất, không kèm doanh thu. Hiện chưa có màn hình nào dùng.
    /// </summary>
    [HttpGet("latest-published")]
    [Authorize]
    public async Task<ActionResult<ApiResponse<BusinessReportDto>>> GetLatestPublished(
        CancellationToken cancellationToken)
    {
        var result = await _businessReportService.GetLatestPublishedAsync(cancellationToken);
        return HandleResult(result, "Lấy Business Report mới nhất thành công.");
    }

    /// <summary>
    /// Administrator xem doanh thu của một kỳ bất kỳ, tính trực tiếp từ giao dịch Paid (theo PaidAt) và sổ lượt.
    /// </summary>
    [HttpGet("admin/revenue")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<RevenueStatisticsDto>>> GetRevenue(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken cancellationToken)
    {
        var result = await _revenueStatisticsService.GetAsync(periodStart, periodEnd, cancellationToken);
        return HandleResult(result, "Lấy thống kê doanh thu thành công.");
    }

    /// <summary>
    /// Administrator xem thống kê tài khoản phụ huynh của một kỳ bất kỳ: tổng số, mới đăng ký, đang hoạt động, bị vô hiệu, số hồ sơ trẻ.
    /// </summary>
    [HttpGet("admin/accounts")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<UserAccountStatisticsDto>>> GetAccounts(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken cancellationToken)
    {
        var result = await _userAccountStatisticsService.GetAsync(periodStart, periodEnd, cancellationToken);
        return HandleResult(result, "Lấy thống kê tài khoản thành công.");
    }

    /// <summary>
    /// Administrator xem thống kê Creator của một kỳ bất kỳ (Luồng 5, 5e): tổng hợp và từng Creator — số truyện tạo trong
    /// kỳ, truyện đang Published, lượt xem, lượt yêu thích, lượt đọc hợp lệ, cấp Creator và thu nhập dự kiến từ quỹ.
    /// </summary>
    [HttpGet("admin/creators")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AdminCreatorStatisticsDto>>> GetCreators(
        [FromQuery] DateTime periodStart, [FromQuery] DateTime periodEnd, CancellationToken cancellationToken)
    {
        var result = await _creatorStatisticsService.GetAdminOverviewAsync(periodStart, periodEnd, cancellationToken);
        return HandleResult(result, "Lấy thống kê nhà sáng tạo thành công.");
    }

    /// <summary>
    /// Administrator xem mọi Business Report, kỳ mới nhất trước. Báo cáo đã chốt trả số liệu đã lưu; báo cáo tạm tính
    /// tính trực tiếp; báo cáo chưa chốt mà đủ điều kiện chốt được chốt ngay khi đọc.
    /// </summary>
    [HttpGet("admin")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<PagedResult<AdminBusinessReportDto>>>> List(
        [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default)
    {
        var result = await _businessReportService.ListAsync(pageIndex, pageSize, cancellationToken);
        return HandleResult(result, "Lấy danh sách Business Report thành công.");
    }

    /// <summary>
    /// Administrator xem chi tiết một Business Report (cùng quy tắc tạm tính / chốt như danh sách).
    /// </summary>
    [HttpGet("admin/{reportId:int}")]
    [HasPermission(Permissions.Admin.BusinessReportView)]
    public async Task<ActionResult<ApiResponse<AdminBusinessReportDto>>> GetById(
        int reportId, CancellationToken cancellationToken)
    {
        var result = await _businessReportService.GetByIdAsync(reportId, cancellationToken);
        return HandleResult(result, "Lấy Business Report thành công.");
    }
}
