using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.ReadingSessions.DTOs;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Administrator xem hoạt động của trợ lý kể chuyện. Bật/tắt và lịch sử dùng API cấu hình hệ thống, khóa Tale_Enabled.</summary>
[Route("api/v1/admin/tale-operations")]
[HasPermission(Permissions.Admin.SystemSettingManage)]
public class AdminTaleOperationsController(ITaleOperationsService service) : BaseApiController
{
    /// <summary>Trạng thái và số liệu trong 24h, 7d hoặc 30d.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<TaleOperationsDto>>> Get([FromQuery] string? period, CancellationToken cancellationToken) =>
        HandleResult(await service.GetAsync(period, cancellationToken), "Lấy hoạt động trợ lý kể chuyện thành công.");
}
