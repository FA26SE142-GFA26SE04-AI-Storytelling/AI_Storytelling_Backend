using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;
namespace StoryPlatform.Api.Controllers;
[Authorize]
public sealed class CreatorPublicationController(ICreatorPublicationService service, IModerationFindingSuggestionService suggestions) : BaseApiController
{
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/publication")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationStatus>>> GetStatus(int storyId, CancellationToken ct) =>
        HandleResult(await service.GetStatusAsync(GetCurrentUserId(), storyId, ct));
    /// <summary>Báo cáo nội dung về truyện của Creator (ẩn danh người báo cáo) và quyết định của Moderator.</summary>
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("/api/v1/creator/content-reports")]
    public async Task<ActionResult<ApiResponse<List<CreatorContentReportDto>>>> ListContentReports(CancellationToken ct) =>
        HandleResult(await service.ListContentReportsAsync(GetCurrentUserId(), ct));
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/removal-requests")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationResult>>> RequestRemoval(int storyId, [FromBody] CreatorRemovalRequest input, CancellationToken ct) =>
        HandleResult(await service.RequestRemovalAsync(GetCurrentUserId(), storyId, input, ct));
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/revisions")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationResult>>> CreateRevision(int storyId, [FromBody] CreatorRevisionRequest input, CancellationToken ct) =>
        HandleResult(await service.CreateRevisionAsync(GetCurrentUserId(), storyId, input, ct));
    /// <summary>Mục lỗi của lần yêu cầu sửa mới nhất (không có thông tin moderator).</summary>
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/findings")]
    public async Task<ActionResult<ApiResponse<List<ModerationFindingDto>>>> ListFindings(int storyId, CancellationToken ct) =>
        HandleResult(await service.ListFindingsAsync(GetCurrentUserId(), storyId, ct));
    /// <summary>Phản hồi một mục lỗi: Fixed (text tùy chọn) hoặc Explained (bắt buộc text). Sửa được tới khi gửi duyệt lại.</summary>
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpPut("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/response")]
    public async Task<ActionResult<ApiResponse<ModerationFindingDto>>> RespondToFinding(int storyId, int findingId, [FromBody] FindingResponseRequest input, CancellationToken ct) =>
        HandleResult(await service.RespondToFindingAsync(GetCurrentUserId(), storyId, findingId, input, ct));
    [HasPermission(Permissions.Review.CreatorPublication)]
    [HttpPost("/api/v1/moderation/public-story-removals/{itemId:int}/decision")]
    public async Task<ActionResult<ApiResponse<CreatorPublicationResult>>> DecideRemoval(int itemId, [FromBody] RemovalDecisionRequest input, CancellationToken ct) =>
        HandleResult(await service.DecideRemovalAsync(GetCurrentUserId(), itemId, input, ct));

    /// <summary>Nhờ AI gợi ý cách sửa một mục lỗi (tối đa số lượt cấu hình, mặc định 3); body tùy chọn: creatorNote là ý muốn sửa của Creator. Chỉ lưu gợi ý, không đổi nội dung truyện.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionDto>>> CreateFindingSuggestion(int storyId, int findingId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CreateFindingSuggestionRequest? input, CancellationToken ct) =>
        HandleResult(await suggestions.CreateAsync(GetCurrentUserId(), storyId, findingId, input?.CreatorNote, ct));
    /// <summary>Các lượt gợi ý đã có của một mục lỗi, kèm số lượt đã dùng / tối đa.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionListDto>>> ListFindingSuggestions(int storyId, int findingId, CancellationToken ct) =>
        HandleResult(await suggestions.ListAsync(GetCurrentUserId(), storyId, findingId, ct));
    /// <summary>Áp dụng gợi ý vào bản nháp (body tùy chọn: editedJson là bản Creator tự chỉnh). Không gửi duyệt.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/apply")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionDto>>> ApplyFindingSuggestion(int storyId, int suggestionId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ApplyFindingSuggestionRequest? input, CancellationToken ct) =>
        HandleResult(await suggestions.ApplyAsync(GetCurrentUserId(), storyId, suggestionId, input, ct));
    /// <summary>Bỏ gợi ý (vẫn tính một lượt).</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/discard")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionDto>>> DiscardFindingSuggestion(int storyId, int suggestionId, CancellationToken ct) =>
        HandleResult(await suggestions.DiscardAsync(GetCurrentUserId(), storyId, suggestionId, ct));
}
