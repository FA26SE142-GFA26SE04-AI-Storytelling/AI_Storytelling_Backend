using StoryPlatform.Domain.Enums;
using StoryPlatform.Api.Extensions;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

[ApiController]
[Authorize]
[StoryAiUsage]
[Route("api/v1/stories/{storyId:int}/review")]
public sealed class ReviewController : ControllerBase
{
    private readonly IStoryReviewService _reviewService;
    private readonly IProposalService _proposalService;
    private readonly ILearningArtifactService _learningArtifactService;

    public ReviewController(
        IStoryReviewService reviewService,
        IProposalService proposalService,
        ILearningArtifactService? learningArtifactService = null)
    {
        _reviewService = reviewService;
        _proposalService = proposalService;
        _learningArtifactService = learningArtifactService!;
    }

    private int CurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return int.TryParse(value, out var userId) ? userId : throw new UnauthorizedAccessException();
    }

    #region Package

    [HttpGet]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ReviewPackageDto>>> GetReviewPackage(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.GetReviewPackageAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<ReviewPackageDto>.Ok(result));
    }

    #endregion

    #region Learning Artifacts Generation (Phase 4)

    [HttpPost("artifacts/generate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [HttpPost("~/api/v1/stories/{storyId:int}/artifacts/generate")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ArtifactGenerationResultDto>>> GenerateArtifacts(
        int storyId, [FromBody] GenerateArtifactsRequestDto? input, CancellationToken cancellationToken)
    {
        var result = await _learningArtifactService.GenerateArtifactsAsync(
            CurrentUserId(), storyId, input, cancellationToken);
        return Ok(ApiResponse<ArtifactGenerationResultDto>.Ok(result, "Tạo learning artifacts thành công."));
    }

    #endregion

    #region Story Review

    [HttpGet("story")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<StoryReviewDto>>> GetStory(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.GetStoryForReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<StoryReviewDto>.Ok(result));
    }

    [HttpPut("story")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<StoryReviewDto>>> UpdateStory(
        int storyId, [FromBody] UpdateStoryRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.UpdateStoryAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Ok(ApiResponse<StoryReviewDto>.Ok(result, "Story đã được cập nhật."));
    }

    [HttpPost("story/ai/partial-edit")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<CreateProposalResponseDto>>> PartialEdit(
        int storyId, [FromBody] PartialEditRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CreateProposalAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Accepted(ApiResponse<CreateProposalResponseDto>.Ok(result, "Đã tạo đề xuất AI để xem trước."));
    }

    [HttpPost("story/complete")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<bool>>> CompleteStory(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CompleteStoryReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(result, "Story review đã hoàn tất."));
    }

    #endregion

    #region Vocabulary Review

    [HttpGet("vocabulary")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<VocabularyReviewDto>>> GetVocabulary(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.GetVocabularyForReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<VocabularyReviewDto>.Ok(result));
    }

    [HttpGet("vocabulary/suggestions")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<VocabularySuggestionsDto>>> GetVocabularySuggestions(
        int storyId, [FromQuery] string? term, CancellationToken cancellationToken)
    {
        var result = await _reviewService.GetVocabularySuggestionsAsync(CurrentUserId(), storyId, term, cancellationToken);
        return Ok(ApiResponse<VocabularySuggestionsDto>.Ok(result));
    }

    [HttpPut("vocabulary")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<VocabularyReviewDto>>> UpdateVocabulary(
        int storyId, [FromBody] UpdateVocabularyRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.UpdateVocabularyAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Ok(ApiResponse<VocabularyReviewDto>.Ok(result, "Vocabulary đã được cập nhật."));
    }

    [HttpPost("vocabulary/ai/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<CreateProposalResponseDto>>> RegenerateVocabulary(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CreateVocabularyProposalAsync(CurrentUserId(), storyId, cancellationToken);
        return Accepted(ApiResponse<CreateProposalResponseDto>.Ok(result, "Đã tạo đề xuất vocabulary để xem trước."));
    }

    [HttpPost("vocabulary/complete")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<bool>>> CompleteVocabulary(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CompleteVocabularyReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(result, "Vocabulary review đã hoàn tất."));
    }

    #endregion

    #region Quiz Review

    [HttpGet("quiz")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<QuizReviewDto>>> GetQuiz(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.GetQuizForReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<QuizReviewDto>.Ok(result));
    }

    [HttpPut("quiz")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<QuizReviewDto>>> UpdateQuiz(
        int storyId, [FromBody] UpdateQuizRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.UpdateQuizAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Ok(ApiResponse<QuizReviewDto>.Ok(result, "Quiz đã được cập nhật."));
    }

    [HttpPost("quiz/ai/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<CreateProposalResponseDto>>> RegenerateQuiz(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CreateQuizProposalAsync(CurrentUserId(), storyId, cancellationToken);
        return Accepted(ApiResponse<CreateProposalResponseDto>.Ok(result, "Đã tạo đề xuất quiz để xem trước."));
    }

    [HttpPost("quiz/complete")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<bool>>> CompleteQuiz(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CompleteQuizReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(result, "Quiz review đã hoàn tất."));
    }

    #endregion

    #region Listening Review

    [HttpGet("listening")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ListeningReviewDto>>> GetListening(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.GetListeningForReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<ListeningReviewDto>.Ok(result));
    }

    [HttpPut("listening/{interactionId:int}")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ListeningReviewDto>>> UpdateListening(
        int storyId, int interactionId, [FromBody] UpdateListeningInteractionRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.UpdateListeningInteractionAsync(CurrentUserId(), storyId, interactionId, input, cancellationToken);
        return Ok(ApiResponse<ListeningReviewDto>.Ok(result, "Đã lưu tương tác lúc nghe."));
    }

    [HttpPost("listening/{type}/ai/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<CreateProposalResponseDto>>> RegenerateListening(
        int storyId, ListeningInteractionType type, CancellationToken cancellationToken, [FromQuery] int? targetAge = null)
    {
        var result = await _reviewService.CreateListeningProposalAsync(CurrentUserId(), storyId, type, cancellationToken, targetAge);
        return Accepted(ApiResponse<CreateProposalResponseDto>.Ok(result, "Đã tạo đề xuất tương tác lúc nghe để xem trước."));
    }

    [HttpPost("listening/{type}/skip")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ListeningReviewDto>>> SkipListening(
        int storyId, ListeningInteractionType type, [FromBody] ListeningSkipRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.SkipListeningTypeAsync(CurrentUserId(), storyId, type, input, cancellationToken);
        return Ok(ApiResponse<ListeningReviewDto>.Ok(result, "Đã bỏ hoạt động khi nghe."));
    }

    [HttpPost("listening/{type}/restore")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ListeningReviewDto>>> RestoreListening(
        int storyId, ListeningInteractionType type, [FromBody] ListeningSkipRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.RestoreListeningTypeAsync(CurrentUserId(), storyId, type, input, cancellationToken);
        return Ok(ApiResponse<ListeningReviewDto>.Ok(result, "Đã khôi phục hoạt động khi nghe."));
    }

    [HttpPost("listening/complete")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<bool>>> CompleteListening(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.CompleteListeningReviewAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(result, "Đã xác nhận duyệt tương tác lúc nghe."));
    }

    #endregion

    #region Validation & Approval

    [HttpGet("validation")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ValidationResultDto>>> Validate(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.ValidateAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<ValidationResultDto>.Ok(result));
    }

    [HttpPost("auto-publish-check")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ApproveResponseDto?>>> AutoPublishCheck(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.EvaluateAndApplyAutoPublishForUserAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<ApproveResponseDto?>.Ok(
            result,
            result is not null
                ? "Story đã đủ điều kiện auto-publish và được chuyển sang trạng thái Approved."
                : "Story giữ nguyên trạng thái ContentReview để review thủ công."));
    }

    /// <summary>Creator xác nhận bản nội dung hiện tại và xếp hàng media; không duyệt công khai.</summary>
    [HttpPost("/api/v1/creator/stories/{storyId:int}/generation/confirm-content")]
    [HasPermission(Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ConfirmCreatorContentResponseDto>>> ConfirmCreatorContent(
        int storyId, [FromBody] ConfirmCreatorContentRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.ConfirmCreatorContentAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Accepted(ApiResponse<ConfirmCreatorContentResponseDto>.Ok(result,
            "Đã xác nhận nội dung và xếp hàng tạo media. Truyện chưa được duyệt công khai."));
    }

    [HttpPost("approve")]
    [HasPermission(Permissions.Shared.StoryReviewApprove)]
    public async Task<ActionResult<ApiResponse<ApproveResponseDto>>> Approve(
        int storyId, CancellationToken cancellationToken)
    {
        var result = await _reviewService.ApproveAsync(CurrentUserId(), storyId, cancellationToken);
        return Ok(ApiResponse<ApproveResponseDto>.Ok(result, "Story đã được phê duyệt."));
    }

    [HttpPost("reject")]
    [HasPermission(Permissions.Shared.StoryReviewApprove)]
    public async Task<ActionResult<ApiResponse<RejectStoryResponseDto>>> Reject(
        int storyId, [FromBody] RejectStoryRequestDto input, CancellationToken cancellationToken)
    {
        var result = await _reviewService.RejectAsync(CurrentUserId(), storyId, input, cancellationToken);
        return Ok(ApiResponse<RejectStoryResponseDto>.Ok(result, "Đã từ chối truyện."));
    }

    #endregion

    #region Proposal Management

    [HttpGet("proposals/{proposalId}")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<AIProposalDto>>> GetProposal(
        int storyId, string proposalId, CancellationToken cancellationToken)
    {
        var result = await _proposalService.GetProposalAsync(CurrentUserId(), storyId, proposalId, cancellationToken);
        if (result == null)
        {
            return NotFound(ApiResponse<AIProposalDto>.Fail("Proposal không tìm thấy hoặc đã hết hạn."));
        }
        return Ok(ApiResponse<AIProposalDto>.Ok(result));
    }

    [HttpPost("proposals/{proposalId}/apply")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ApplyDiscardResponseDto>>> ApplyProposal(
        int storyId, string proposalId, CancellationToken cancellationToken)
    {
        var result = await _proposalService.ApplyProposalAsync(CurrentUserId(), storyId, proposalId, cancellationToken);
        return Ok(ApiResponse<ApplyDiscardResponseDto>.Ok(result, result.Message));
    }

    [HttpPost("proposals/{proposalId}/discard")]
    [HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]
    public async Task<ActionResult<ApiResponse<ApplyDiscardResponseDto>>> DiscardProposal(
        int storyId, string proposalId, CancellationToken cancellationToken)
    {
        var result = await _proposalService.DiscardProposalAsync(CurrentUserId(), storyId, proposalId, cancellationToken);
        return Ok(ApiResponse<ApplyDiscardResponseDto>.Ok(result, result.Message));
    }

    #endregion
}
