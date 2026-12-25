using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Administrator xem và sửa cấu hình vận hành. Không tạo hay xóa được khóa.</summary>
[Route("api/v1/admin/system-settings")]
[HasPermission(Permissions.Admin.SystemSettingManage)]
public class AdminSystemSettingsController(ISystemSettingAdminService service) : BaseApiController
{
    /// <summary>Danh sách cấu hình; lọc theo nhóm, role chịu ảnh hưởng hoặc từ khóa.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SystemSettingDto>>>> List(
        [FromQuery] string? group, [FromQuery] string? role, [FromQuery] string? search, CancellationToken cancellationToken) =>
        HandleResult(await service.ListAsync(group, role, search, cancellationToken), "Lấy cấu hình hệ thống thành công.");

    /// <summary>Đổi giá trị một cấu hình; 409 khi phiên bản gửi lên đã cũ.</summary>
    [HttpPut("{key}")]
    public async Task<ActionResult<ApiResponse<SystemSettingDto>>> Update(
        string key, [FromBody] UpdateSystemSettingRequestDto request, CancellationToken cancellationToken) =>
        HandleResult(await service.UpdateAsync(GetCurrentUserId(), key, request, cancellationToken), "Đã cập nhật cấu hình.");

    /// <summary>Lịch sử thay đổi của một cấu hình, mới nhất trước.</summary>
    [HttpGet("{key}/history")]
    public async Task<ActionResult<ApiResponse<PagedResult<SystemSettingHistoryDto>>>> History(
        string key, [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        HandleResult(await service.GetHistoryAsync(key, pageIndex, pageSize, cancellationToken), "Lấy lịch sử cấu hình thành công.");
}
