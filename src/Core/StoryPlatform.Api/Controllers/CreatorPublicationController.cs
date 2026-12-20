using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;
namespace StoryPlatform.Api.Controllers;
[Authorize]
public sealed class CreatorPublicationController(ICreatorPublicationService service) : BaseApiController
{
    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/publication")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationStatus>>> GetStatus(int storyId, CancellationToken ct) =>
        HandleResult(await service.GetStatusAsync(GetCurrentUserId(), storyId, ct));
    /// <summary>Báo cáo nội dung về truyện của Creator (ẩn danh người báo cáo) và quyết định của Moderator.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("/api/v1/creator/content-reports")]
    public async Task<ActionResult<ApiResponse<List<CreatorContentReportDto>>>> ListContentReports(CancellationToken ct) =>
        HandleResult(await service.ListContentReportsAsync(GetCurrentUserId(), ct));
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/removal-requests")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationResult>>> RequestRemoval(int storyId, [FromBody] CreatorRemovalRequest input, CancellationToken ct) =>
        HandleResult(await service.RequestRemovalAsync(GetCurrentUserId(), storyId, input, ct));
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/revisions")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationResult>>> CreateRevision(int storyId, [FromBody] CreatorRevisionRequest input, CancellationToken ct) =>
        HandleResult(await service.CreateRevisionAsync(GetCurrentUserId(), storyId, input, ct));
    /// <summary>Mục lỗi của lần yêu cầu sửa mới nhất (không có thông tin moderator).</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/findings")]
    public async Task<ActionResult<ApiResponse<List<ModerationFindingDto>>>> ListFindings(int storyId, CancellationToken ct) =>
        HandleResult(await service.ListFindingsAsync(GetCurrentUserId(), storyId, ct));
    /// <summary>Phản hồi một mục lỗi: Fixed (text tùy chọn) hoặc Explained (bắt buộc text). Sửa được tới khi gửi duyệt lại.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPut("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/response")]
    public async Task<ActionResult<ApiResponse<ModerationFindingDto>>> RespondToFinding(int storyId, int findingId, [FromBody] FindingResponseRequest input, CancellationToken ct) =>
        HandleResult(await service.RespondToFindingAsync(GetCurrentUserId(), storyId, findingId, input, ct));
    [HasPermission(Permissions.Review.CreatorPublication)]
    [HttpPost("/api/v1/moderation/public-story-removals/{itemId:int}/decision")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationResult>>> DecideRemoval(int itemId, [FromBody] RemovalDecisionRequest input, CancellationToken ct) =>
        HandleResult(await service.DecideRemovalAsync(GetCurrentUserId(), itemId, input, ct));
}
