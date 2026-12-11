using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Interfaces;
using StoryPlatform.Application.Features.Badges.Services;
using StoryPlatform.Application.Common.Exceptions;

namespace StoryPlatform.Api.Controllers;

/// <summary>Moderator soạn huy hiệu cho trẻ và gửi Admin duyệt.</summary>
[HasPermission(Permissions.Moderation.BadgeManage)]
[Route("api/v1/moderation/badges")]
public sealed class ModerationBadgesController(IBadgeDefinitionService service) : BaseApiController
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<BadgeDefinitionDto>>>> List(
        [FromQuery] string? status, [FromQuery] string? criteriaType, CancellationToken ct, int pageIndex = 1, int pageSize = 20) =>
        HandleResult(await service.ListAsync(status, criteriaType, pageIndex, pageSize, ct), "Lấy danh sách huy hiệu thành công.");

    [HttpGet("criteria-types")]
    public ActionResult<ApiResponse<IReadOnlyList<BadgeCriteriaTypeDto>>> CriteriaTypes() =>
        HandleResult(service.CriteriaTypes(), "Lấy loại điều kiện thành công.");

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Get(int id, CancellationToken ct) =>
        HandleResult(await service.GetAsync(id, ct), "Lấy huy hiệu thành công.");

    [HttpPost]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Create([FromBody] BadgeDefinitionWriteRequest request, CancellationToken ct)
    {
        var result = await service.CreateAsync(GetCurrentUserId(), request, ct);
        return StatusCode(StatusCodes.Status201Created, ApiResponse<BadgeDefinitionDto>.Ok(result, "Tạo huy hiệu nháp thành công."));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Update(int id, [FromBody] BadgeDefinitionWriteRequest request, CancellationToken ct) =>
        HandleResult(await service.UpdateAsync(GetCurrentUserId(), id, request, ct), "Cập nhật huy hiệu thành công.");

    [HttpDelete("{id:int}")]
    public async Task<ActionResult<ApiResponse<object?>>> Delete(int id, CancellationToken ct)
    {
        await service.DeleteAsync(GetCurrentUserId(), id, ct);
        return HandleResult<object?>(null, "Xóa huy hiệu nháp thành công.");
    }

    /// <summary>Tải ảnh huy hiệu nháp lên (JPG, PNG hoặc WebP, tối đa 10 MB); thay ảnh cũ.</summary>
    [HttpPost("{id:int}/icon")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(BadgeIcons.MaxBytes + 65536)]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> UploadIcon(int id, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length <= 0 || file.Length > BadgeIcons.MaxBytes)
            throw new BadRequestException("Ảnh huy hiệu phải nhỏ hơn 10 MB.");

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        return HandleResult(await service.UploadIconAsync(GetCurrentUserId(), id, buffer.ToArray(), ct),
            "Cập nhật ảnh huy hiệu thành công.");
    }

    [HttpPost("{id:int}/submit-approval")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Submit(int id, CancellationToken ct) =>
        HandleResult(await service.SubmitAsync(GetCurrentUserId(), id, ct), "Đã gửi huy hiệu chờ Admin duyệt.");
}
