using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Administration.DTOs;
using StoryPlatform.Application.Features.Administration.Interfaces;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Api.Controllers;

[HasPermission(Permissions.Admin.ParentAccountManage)]
[Route("api/v1/admin/parents")]
public class ParentAccountController(IParentAccountService service) : BaseApiController
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<ParentAccountDto>>>> List(
        [FromQuery] AccountStatus? status, [FromQuery] string? plan, [FromQuery] string? search,
        [FromQuery] bool? hasChildren,
        [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default)
    {
        var result = await service.ListAsync(GetCurrentUserId(), status, plan, search, pageIndex, pageSize, hasChildren, cancellationToken);
        return HandleResult(result, "Lấy danh sách tài khoản phụ huynh thành công.");
    }

    [HttpGet("{parentUserId:int}")]
    public async Task<ActionResult<ApiResponse<ParentAccountDetailDto>>> Get(int parentUserId, CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(GetCurrentUserId(), parentUserId, cancellationToken);
        return HandleResult(result, "Lấy thông tin tài khoản phụ huynh thành công.");
    }

    [HttpPost("{parentUserId:int}/lock")]
    public async Task<ActionResult<ApiResponse<ParentAccountDto>>> Lock(
        int parentUserId, [FromBody] LockParentAccountRequestDto request, CancellationToken cancellationToken)
    {
        var result = await service.LockAsync(GetCurrentUserId(), parentUserId, request, cancellationToken);
        return HandleResult(result, "Đã khóa tài khoản phụ huynh.");
    }

    [HttpPost("{parentUserId:int}/unlock")]
    public async Task<ActionResult<ApiResponse<ParentAccountDto>>> Unlock(int parentUserId, CancellationToken cancellationToken)
    {
        var result = await service.UnlockAsync(GetCurrentUserId(), parentUserId, cancellationToken);
        return HandleResult(result, "Đã mở khóa tài khoản phụ huynh.");
    }
}
