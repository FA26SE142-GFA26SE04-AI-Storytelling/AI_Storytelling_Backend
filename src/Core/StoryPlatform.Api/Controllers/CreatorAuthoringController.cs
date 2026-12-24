using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Domain.Enums;
using Microsoft.AspNetCore.RateLimiting;
using StoryPlatform.Api.Extensions;

namespace StoryPlatform.Api.Controllers;

[Authorize]
[StoryAiUsage]
[Route("api/v1/creator/stories")]
public sealed class CreatorAuthoringController(ICreatorAuthoringService service) : BaseApiController
{
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("{storyId:int}/history")]
    public async Task<ActionResult<ApiResponse<List<SavedStoryVersion>>>> History(
        int storyId, [FromServices] StoryHistoryService history, CancellationToken ct) =>
        Ok(ApiResponse<List<SavedStoryVersion>>.Ok(
            await history.ListAsync(GetCurrentUserId(), storyId, StoryScope.Creator, ct)));

    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("{storyId:int}/history/compare")]
    public async Task<ActionResult<ApiResponse<PublicVersionComparisonDto>>> CompareSaved(
        int storyId, [FromQuery] int from, [FromQuery] int to, [FromServices] StoryHistoryService history, CancellationToken ct) =>
        Ok(ApiResponse<PublicVersionComparisonDto>.Ok(
            await history.CompareAsync(GetCurrentUserId(), storyId, StoryScope.Creator, from, to, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("{storyId:int}/manual/listening")]
    public async Task<ActionResult<ApiResponse<ManualListeningStatusDto>>> ListeningStatus(int storyId,
        [FromServices] CreatorManualListeningService listening, CancellationToken ct) =>
        Ok(ApiResponse<ManualListeningStatusDto>.Ok(await listening.GetStatusAsync(GetCurrentUserId(), storyId, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/manual/listening/{type}")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<ManualListeningStatusDto>>> GenerateListening(int storyId, string type,
        [FromServices] CreatorManualListeningService listening, CancellationToken ct)
    {
        if (!Enum.TryParse<ListeningInteractionType>(type, true, out var parsed) || !Enum.IsDefined(parsed))
            throw new BadRequestException("LISTENING_TYPE_INVALID");
        return Ok(ApiResponse<ManualListeningStatusDto>.Ok(
            await listening.GenerateAsync(GetCurrentUserId(), storyId, parsed, ct)));
    }

    /// <summary>Chốt bản thủ công và xếp hàng Phase 5 ảnh/audio; không duyệt công khai.</summary>
    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpPost("{storyId:int}/manual/confirm-content")]
    [ProducesResponseType(typeof(ApiResponse<StoryPlatform.Application.Features.CreatorAuthoring.Services.ConfirmManualContentResult>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ConfirmContent(int storyId,
        StoryPlatform.Application.Features.CreatorAuthoring.Services.ConfirmManualContentRequest request,
        [FromServices] StoryPlatform.Application.Features.CreatorAuthoring.Services.CreatorManualMediaService media,
        CancellationToken ct) => Accepted(ApiResponse<StoryPlatform.Application.Features.CreatorAuthoring.Services.ConfirmManualContentResult>.Ok(
            await media.ConfirmAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("manual")]
    public async Task<ActionResult<ApiResponse<CreatorDraftDto>>> Create(CreateCreatorDraftRequest request, CancellationToken ct) =>
        StatusCode(201, ApiResponse<CreatorDraftDto>.Ok(await service.CreateDraftAsync(GetCurrentUserId(), request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<CreatorDraftDto>>>> Mine(
        CancellationToken ct, [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20) =>
        Ok(ApiResponse<PagedResult<CreatorDraftDto>>.Ok(await service.GetMineAsync(GetCurrentUserId(), pageIndex, pageSize, ct)));

    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("{storyId:int}")]
    public async Task<ActionResult<ApiResponse<CreatorDraftDto>>> Get(int storyId, CancellationToken ct) =>
        Ok(ApiResponse<CreatorDraftDto>.Ok(await service.GetDraftAsync(GetCurrentUserId(), storyId, ct)));

    /// <summary>Đặt tuổi cụ thể của truyện; chỉ trong nhóm tuổi đã duyệt, không đổi nhóm tuổi.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPut("{storyId:int}/target-age")]
    public async Task<ActionResult<ApiResponse<CreatorDraftDto>>> UpdateTargetAge(int storyId, UpdateCreatorTargetAgeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<CreatorDraftDto>.Ok(await service.UpdateTargetAgeAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpPost("{storyId:int}/manual/versions")]
    public async Task<ActionResult<ApiResponse<CreatorContentSavedDto>>> Save(int storyId, SaveCreatorContentRequest request, CancellationToken ct) =>
        StatusCode(201, ApiResponse<CreatorContentSavedDto>.Ok(await service.SaveContentAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("{storyId:int}/manual/learning")]
    public async Task<ActionResult<ApiResponse<ManualLearningPackageDto>>> GetLearningPackage(
        int storyId, [FromServices] CreatorManualLearningService learning, CancellationToken ct) =>
        Ok(ApiResponse<ManualLearningPackageDto>.Ok(await learning.GetPackageAsync(GetCurrentUserId(), storyId, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/manual/learning/vocabulary/generate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<ManualLearningPackageDto>>> GenerateLearningVocabulary(
        int storyId, [FromServices] CreatorManualLearningService learning, CancellationToken ct) =>
        Ok(ApiResponse<ManualLearningPackageDto>.Ok(await learning.GenerateVocabularyAsync(GetCurrentUserId(), storyId, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPut("{storyId:int}/manual/learning/vocabulary")]
    public async Task<ActionResult<ApiResponse<ManualLearningPackageDto>>> UpdateLearningVocabulary(
        int storyId, UpdateManualVocabularyRequestDto request, [FromServices] CreatorManualLearningService learning, CancellationToken ct) =>
        Ok(ApiResponse<ManualLearningPackageDto>.Ok(await learning.UpdateVocabularyAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/manual/learning/quiz/generate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<ManualLearningPackageDto>>> GenerateLearningQuiz(
        int storyId, [FromServices] CreatorManualLearningService learning, CancellationToken ct) =>
        Ok(ApiResponse<ManualLearningPackageDto>.Ok(await learning.GenerateQuizAsync(GetCurrentUserId(), storyId, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPut("{storyId:int}/manual/learning/quiz")]
    public async Task<ActionResult<ApiResponse<ManualLearningPackageDto>>> UpdateLearningQuiz(
        int storyId, UpdateManualQuizRequestDto request, [FromServices] CreatorManualLearningService learning, CancellationToken ct) =>
        Ok(ApiResponse<ManualLearningPackageDto>.Ok(await learning.UpdateQuizAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/manual/learning/listening/{type}/generate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<ManualLearningPackageDto>>> GenerateLearningListening(
        int storyId, string type, [FromServices] CreatorManualLearningService learning, CancellationToken ct)
    {
        if (!Enum.TryParse<ListeningInteractionType>(type, true, out var parsed) || !Enum.IsDefined(parsed))
            throw new BadRequestException("LISTENING_TYPE_INVALID");
        return Ok(ApiResponse<ManualLearningPackageDto>.Ok(await learning.GenerateListeningAsync(GetCurrentUserId(), storyId, parsed, ct)));
    }

    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("{storyId:int}/content/versions")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CreatorVersionDto>>>> Versions(int storyId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CreatorVersionDto>>.Ok(await service.GetVersionsAsync(GetCurrentUserId(), storyId, ct)));

    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpGet("{storyId:int}/content/versions/{versionId:int}")]
    public async Task<ActionResult<ApiResponse<CreatorVersionDto>>> Version(int storyId, int versionId, CancellationToken ct) =>
        Ok(ApiResponse<CreatorVersionDto>.Ok(await service.GetVersionAsync(GetCurrentUserId(), storyId, versionId, ct)));

    [HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)]
    [HttpPost("{storyId:int}/content/restore")]
    public async Task<ActionResult<ApiResponse<CreatorContentSavedDto>>> Restore(int storyId, RestoreCreatorVersionRequest request, CancellationToken ct) =>
        StatusCode(201, ApiResponse<CreatorContentSavedDto>.Ok(await service.RestoreVersionAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/imports/preview")]
    public async Task<ActionResult<ApiResponse<CreatorImportPreviewDto>>> Preview(int storyId, PreviewCreatorImportRequest request, CancellationToken ct) =>
        StatusCode(201, ApiResponse<CreatorImportPreviewDto>.Ok(await service.PreviewImportAsync(GetCurrentUserId(), storyId, request, ct)));

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/imports/preview-file")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(5_250_000)]
    public async Task<ActionResult<ApiResponse<CreatorImportPreviewDto>>> PreviewFile(
        int storyId, [FromForm] CreatorImportFileForm form, CancellationToken ct)
    {
        await using var stream = form.File.OpenReadStream();
        var result = await service.PreviewFileAsync(GetCurrentUserId(), storyId, form.RevisionToken,
            form.OperationId, form.File.FileName, stream, ct);
        return StatusCode(201, ApiResponse<CreatorImportPreviewDto>.Ok(result));
    }

    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("{storyId:int}/imports/confirm")]
    public async Task<ActionResult<ApiResponse<CreatorContentSavedDto>>> Confirm(int storyId, ConfirmCreatorImportRequest request, CancellationToken ct) =>
        StatusCode(201, ApiResponse<CreatorContentSavedDto>.Ok(await service.ConfirmImportAsync(GetCurrentUserId(), storyId, request, ct)));
}

public sealed class CreatorImportFileForm
{
    [Required] public IFormFile File { get; set; } = null!;
    [Required] public string RevisionToken { get; set; } = string.Empty;
    [Required, StringLength(100)] public string OperationId { get; set; } = string.Empty;
}
