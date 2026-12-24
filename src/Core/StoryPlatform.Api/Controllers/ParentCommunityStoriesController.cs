using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.ParentCommunity;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Phụ huynh chia sẻ truyện của gia đình lên thư viện cộng đồng (chỉ hiện sau khi moderator duyệt).</summary>
[Authorize]
[Route("api/v1/parent/community-stories")]
[HasPermission(Permissions.Parent.CommunityPublish)]
public sealed class ParentCommunityStoriesController(
    IParentCommunityStoryService service, ITokenQuotaService quotas) : BaseApiController
{
    /// <summary>Tạo bản chia sẻ riêng từ một truyện của gia đình.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<CommunityShareDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<CommunityShareDto>>> Create(
        [FromBody] CreateCommunityShareRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, ApiResponse<CommunityShareDto>.Ok(
            await service.CreateAsync(GetCurrentUserId(), request, ct), "Đã tạo bản chia sẻ. Truyện chưa công khai."));

    /// <summary>Các bản chia sẻ của mình, lọc được theo truyện gốc.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<CommunityShareDto>>>> List(
        CancellationToken ct, [FromQuery] int? sourceStoryId = null, [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20) =>
        HandleResult(await service.ListAsync(GetCurrentUserId(), sourceStoryId, pageIndex, pageSize, ct));

    /// <summary>Tên bé, tên phụ huynh và thông tin liên hệ còn trong phiên bản hiện hành.</summary>
    [HttpGet("{storyId:int}/personal-info")]
    public async Task<ActionResult<ApiResponse<PersonalInfoReportDto>>> PersonalInfo(int storyId, CancellationToken ct) =>
        HandleResult(await service.GetPersonalInfoAsync(GetCurrentUserId(), storyId, ct));

    /// <summary>Sửa phần giới thiệu của bản chia sẻ chưa công khai và không đang chờ duyệt.</summary>
    [HttpPut("{storyId:int}/description")]
    [ProducesResponseType(typeof(ApiResponse<CommunityShareDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<CommunityShareDto>>> UpdateDescription(
        int storyId, [FromBody] UpdateCommunityShareDescriptionRequest request, CancellationToken ct) =>
        HandleResult(await service.UpdateDescriptionAsync(GetCurrentUserId(), storyId, request, ct), "Đã lưu phần giới thiệu.");

    /// <summary>Gửi bản chia sẻ cho moderator. Truyện chỉ công khai sau khi được duyệt.</summary>
    [HttpPost("{storyId:int}/submit")]
    [ProducesResponseType(typeof(ApiResponse<PublicStorySubmissionResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<PublicStorySubmissionResultDto>>> Submit(
        int storyId, [FromBody] SubmitCommunityShareRequest request, CancellationToken ct) =>
        HandleResult(await service.SubmitAsync(GetCurrentUserId(), storyId, request, ct),
            "Đã gửi kiểm duyệt viên. Truyện chỉ xuất hiện trong thư viện sau khi được duyệt.");

    /// <summary>Số lượt gửi duyệt còn lại trong tháng.</summary>
    [HttpGet("quota")]
    public async Task<ActionResult<ApiResponse<ParentSubmitQuotaDto>>> Quota(CancellationToken ct) =>
        HandleResult(await quotas.GetParentSubmitQuotaAsync(GetCurrentUserId(), ct));
}
