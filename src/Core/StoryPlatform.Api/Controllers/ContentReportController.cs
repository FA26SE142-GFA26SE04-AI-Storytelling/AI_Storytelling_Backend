using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ContentReports.DTOs;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

/// <summary>Người giám sát báo cáo truyện đã công khai (WF-L4E, UC-L4E-01).</summary>
[HasPermission(Permissions.Parent.ContentReportSubmit)]
public class ContentReportController : BaseApiController
{
    private readonly IContentReportService _reportService;

    public ContentReportController(IContentReportService reportService)
    {
        _reportService = reportService;
    }

    /// <summary>Báo cáo một truyện mà con của người gọi truy cập được.</summary>
    /// <remarks>
    /// Báo cáo được tạo ở trạng thái Pending và đưa vào hàng đợi Moderator. SafetyConcern có ưu tiên High;
    /// các lý do khác có ưu tiên Medium. Thao tác này không tự ẩn hoặc Archive truyện. Reason phải gửi dưới
    /// dạng chuỗi enum; AttachmentUrl, nếu có, phải là URL http/https tuyệt đối.
    /// </remarks>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<ContentReportResultDto>>> Create(
        [FromBody] CreateContentReportRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _reportService.CreateAsync(GetCurrentUserId(), request, cancellationToken);
        return HandleResult(result, "Đã gửi báo cáo. Cảm ơn bạn đã giúp giữ an toàn cho trẻ.");
    }

    /// <summary>Các báo cáo người gọi đã gửi, mới nhất trước; dùng để hiện trạng thái "Đã báo cáo" và danh sách đã báo cáo.</summary>
    [HttpGet("mine")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<MyContentReportDto>>>> GetMine(CancellationToken cancellationToken)
    {
        var result = await _reportService.GetMineAsync(GetCurrentUserId(), cancellationToken);
        return HandleResult(result);
    }
}
