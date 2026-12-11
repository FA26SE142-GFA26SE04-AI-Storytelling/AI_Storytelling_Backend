using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Admin duyệt, từ chối và ngừng huy hiệu do Moderator gửi.</summary>
[HasPermission(Permissions.Admin.BadgeApprove)]
[Route("api/v1/admin/badges")]
public sealed class AdminBadgesController(IBadgeDefinitionService service) : BaseApiController
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<BadgeDefinitionDto>>>> List(
        [FromQuery] string? status, [FromQuery] string? criteriaType, CancellationToken ct, int pageIndex = 1, int pageSize = 20) =>
        HandleResult(await service.ListAsync(status, criteriaType, pageIndex, pageSize, ct), "Lấy danh sách huy hiệu thành công.");

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Get(int id, CancellationToken ct) =>
        HandleResult(await service.GetAsync(id, ct), "Lấy huy hiệu thành công.");

    [HttpPost("{id:int}/decision")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Decide(int id, [FromBody] BadgeDecisionRequest request, CancellationToken ct) =>
        HandleResult(await service.DecideAsync(GetCurrentUserId(), id, request, ct),
            request.Approved ? "Đã duyệt huy hiệu." : "Đã từ chối huy hiệu.");

    [HttpPost("{id:int}/retire")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Retire(int id, [FromBody] BadgeRetireRequest request, CancellationToken ct) =>
        HandleResult(await service.RetireAsync(GetCurrentUserId(), id, request, ct), "Đã ngừng huy hiệu.");
}
