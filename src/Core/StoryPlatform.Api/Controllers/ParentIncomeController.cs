using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.ParentIncome;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Api.Controllers;

/// <summary>
/// Phụ huynh đăng ký nhận thu nhập từ truyện chia sẻ; Admin duyệt, tạm dừng và mở lại. Việc này không làm truyện nào công khai:
/// mọi truyện vẫn phải qua moderator.
/// </summary>
[Authorize]
[Route("api/v1/parent/income-enrollment")]
public sealed class ParentIncomeController(IParentIncomeService parents, IParentIncomeAdminService admins) : BaseApiController
{
    /// <summary>Trạng thái đăng ký của phụ huynh đang đăng nhập.</summary>
    [HttpGet]
    [HasPermission(Permissions.Parent.CommunityPublish)]
    public async Task<ActionResult<ApiResponse<ParentIncomeEnrollmentDto>>> GetMine(CancellationToken ct) =>
        HandleResult(await parents.GetMineAsync(GetCurrentUserId(), ct));

    /// <summary>Nộp đơn; cần có ít nhất một truyện đang ở thư viện cộng đồng.</summary>
    [HttpPost]
    [HasPermission(Permissions.Parent.CommunityPublish)]
    [ProducesResponseType(typeof(ApiResponse<ParentIncomeEnrollmentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<ParentIncomeEnrollmentDto>>> Submit(
        [FromBody] SubmitParentIncomeRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, ApiResponse<ParentIncomeEnrollmentDto>.Ok(
            await parents.SubmitAsync(GetCurrentUserId(), request, ct), "Đã gửi đơn nhận thu nhập."));

    /// <summary>Danh sách đơn; status = Pending, Approved hoặc Rejected để lọc (Pending: cũ nhất trước).</summary>
    [HttpGet("/api/v1/admin/parent-income-applications")]
    [HasPermission(Permissions.Admin.CreatorApplicationReview)]
    public async Task<ActionResult<ApiResponse<PagedResult<AdminParentIncomeApplicationDto>>>> List(
        [FromQuery] ParentIncomeApplicationStatus? status, [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default) =>
        HandleResult(await admins.ListAsync(status, pageIndex, pageSize, ct));

    /// <summary>Một đơn kèm truyện đang đăng và số truyện từng bị gỡ vì vi phạm.</summary>
    [HttpGet("/api/v1/admin/parent-income-applications/{id:int}")]
    [HasPermission(Permissions.Admin.CreatorApplicationReview)]
    public async Task<ActionResult<ApiResponse<AdminParentIncomeApplicationDto>>> Get(int id, CancellationToken ct) =>
        HandleResult(await admins.GetAsync(id, ct));

    /// <summary>Duyệt: bắt đầu tính tiền từ bây giờ và hiện bút danh trong thư viện.</summary>
    [HttpPost("/api/v1/admin/parent-income-applications/{id:int}/approve")]
    [HasPermission(Permissions.Admin.CreatorApplicationReview)]
    public async Task<ActionResult<ApiResponse<AdminParentIncomeApplicationDto>>> Approve(int id, CancellationToken ct) =>
        HandleResult(await admins.ApproveAsync(GetCurrentUserId(), id, ct), "Đã duyệt đơn nhận thu nhập.");

    /// <summary>Từ chối kèm lý do bắt buộc; phụ huynh thấy lý do và có thể nộp đơn mới.</summary>
    [HttpPost("/api/v1/admin/parent-income-applications/{id:int}/reject")]
    [HasPermission(Permissions.Admin.CreatorApplicationReview)]
    public async Task<ActionResult<ApiResponse<AdminParentIncomeApplicationDto>>> Reject(
        int id, [FromBody] ParentIncomeReasonRequest request, CancellationToken ct) =>
        HandleResult(await admins.RejectAsync(GetCurrentUserId(), id, request.Reason, ct), "Đã từ chối đơn nhận thu nhập.");

    /// <summary>Tạm dừng tính thu nhập mới; truyện và số dư giữ nguyên.</summary>
    [HttpPost("/api/v1/admin/parent-income-accounts/{userId:int}/suspend")]
    [HasPermission(Permissions.Admin.CreatorApplicationReview)]
    public async Task<ActionResult<ApiResponse<AdminParentIncomeApplicationDto>>> Suspend(
        int userId, [FromBody] ParentIncomeReasonRequest request, CancellationToken ct) =>
        HandleResult(await admins.SuspendAsync(GetCurrentUserId(), userId, request.Reason, ct), "Đã tạm dừng thu nhập.");

    /// <summary>Tính thu nhập lại từ bây giờ, không trả bù thời gian tạm dừng.</summary>
    [HttpPost("/api/v1/admin/parent-income-accounts/{userId:int}/resume")]
    [HasPermission(Permissions.Admin.CreatorApplicationReview)]
    public async Task<ActionResult<ApiResponse<AdminParentIncomeApplicationDto>>> Resume(int userId, CancellationToken ct) =>
        HandleResult(await admins.ResumeAsync(GetCurrentUserId(), userId, ct), "Đã mở lại thu nhập.");
}
