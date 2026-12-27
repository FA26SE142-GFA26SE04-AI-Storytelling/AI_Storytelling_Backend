using StoryPlatform.Api.Extensions;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

[ApiController]
[HasPermission(Permissions.Shared.MediaGenerate)]
[Route("api/v1/stories/{storyId:int}/media")]
[StoryAiUsage]
public sealed class MediaGenerationController : ControllerBase
{
    private readonly IMediaGenerationService _service;
    private readonly IStorytellingPackageService _storytelling;

    public MediaGenerationController(IMediaGenerationService service, IStorytellingPackageService storytelling)
    {
        _service = service;
        _storytelling = storytelling;
    }

    [HttpGet("progress")]
    public async Task<ActionResult<ApiResponse<MediaGenerationProgress>>> GetProgress(
        int storyId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        var result = await _service.GetProgressAsync(userId, storyId, cancellationToken);
        return Ok(ApiResponse<MediaGenerationProgress>.Ok(result));
    }

    [HttpGet("package")]
    public async Task<ActionResult<ApiResponse<StoryMediaPackage>>> GetPackage(
        int storyId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        var result = await _service.GetPackageAsync(userId, storyId, cancellationToken);
        return Ok(ApiResponse<StoryMediaPackage>.Ok(result));
    }

    /// <summary>Ảnh và âm thanh của các tương tác lúc nghe, để người tạo xem và nghe thử trước khi xác nhận gói media.</summary>
    [HttpGet("listening")]
    public async Task<ActionResult<ApiResponse<ListeningMediaPreview>>> GetListeningMedia(
        int storyId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        var result = await _service.GetListeningMediaAsync(userId, storyId, cancellationToken);
        return Ok(ApiResponse<ListeningMediaPreview>.Ok(result));
    }

    [HttpPost("illustration-beats/{beatId:int}/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegenerateIllustrationBeat(
        int storyId, int beatId, RegenerateMediaRequest request, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        await _service.RegenerateIllustrationBeatAsync(userId, storyId, beatId, request, cancellationToken);
        return Accepted();
    }

    [HttpPost("confirm")]
    [HasPermission(Permissions.Shared.MediaGenerate)]
    [ProducesResponseType(typeof(ApiResponse<MediaGenerationProgress>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<MediaGenerationProgress>>> Confirm(
        int storyId, ConfirmMediaPackageRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<MediaGenerationProgress>.Ok(await _service.ConfirmAsync(userId, storyId, request, ct)));
    }

    [HttpPost("segments/{segmentId:int}/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegenerateSegmentAudio(
        int storyId, int segmentId, RegenerateMediaRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        await _service.RegenerateSegmentAudioAsync(userId, storyId, segmentId, request, ct);
        return Accepted();
    }

    /// <summary>Nghe thử một phần của bản thảo khi duyệt, bằng đúng giọng sẽ kể cho bé. Phần đã nghe được lưu lại, không tạo lần hai.</summary>
    [HttpPost("draft-narration")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ApiResponse<DraftNarrationAudio>>> GetDraftNarration(
        int storyId, DraftNarrationRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<DraftNarrationAudio>.Ok(await _service.GetDraftNarrationAsync(userId, storyId, request, ct)));
    }

    [HttpPost("retry")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(typeof(ApiResponse<MediaGenerationProgress>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<MediaGenerationProgress>>> Retry(
        int storyId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        var result = await _service.RetryAsync(userId, storyId, cancellationToken);
        return Ok(ApiResponse<MediaGenerationProgress>.Ok(result, "Đã đưa tác vụ media vào hàng đợi xử lý lại."));
    }

    [HttpPost("listening-interactions/{interactionId:int}/skip")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(typeof(ApiResponse<MediaGenerationProgress>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<MediaGenerationProgress>>> SkipListeningInteraction(
        int storyId, int interactionId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<MediaGenerationProgress>.Ok(
            await _service.SkipListeningInteractionAsync(userId, storyId, interactionId, cancellationToken), "Đã bỏ tương tác. Phần còn lại của gói vẫn giữ nguyên."));
    }

    [HttpPost("replacements/{candidateAssetId:int}/keep-current")]
    [ProducesResponseType(typeof(ApiResponse<MediaGenerationProgress>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<MediaGenerationProgress>>> KeepCurrent(
        int storyId, int candidateAssetId, KeepCurrentMediaRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<MediaGenerationProgress>.Ok(await _service.KeepCurrentAsync(userId, storyId, candidateAssetId, request, ct)));
    }

    [HttpGet("storytelling")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> GetStorytellingPackage(
        int storyId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.GetAsync(userId, storyId, ct)));
    }

    [HttpPost("storytelling/generate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> GenerateStorytellingPackage(
        int storyId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.GenerateAsync(userId, storyId, ct)));
    }

    [HttpPut("storytelling/items/{itemId}")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> UpdateStorytellingItem(
        int storyId, string itemId, UpdateStorytellingItemRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.UpdateItemAsync(userId, storyId, itemId, request, ct)));
    }

    /// <summary>Xoá một mục hỏi–đáp hoặc nhân vật do AI soạn khỏi gói hội thoại nháp.</summary>
    [HttpDelete("storytelling/items/{itemId}")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> DeleteStorytellingItem(
        int storyId, string itemId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.DeleteItemAsync(userId, storyId, itemId, ct)));
    }

    [HttpPost("storytelling/items/{itemId}/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> RegenerateStorytellingItem(
        int storyId, string itemId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.RegenerateItemAsync(userId, storyId, itemId, ct)));
    }

    [HttpPost("storytelling/confirm")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> ConfirmStorytellingPackage(
        int storyId, ConfirmStorytellingPackageRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.ConfirmAsync(userId, storyId, request, ct)));
    }

    /// <summary>Mở lại gói đã xác nhận để bổ sung; bé vẫn dùng bản cũ tới khi xác nhận bản mới.</summary>
    [HttpPost("storytelling/reopen")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> ReopenStorytellingPackage(int storyId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.ReopenAsync(userId, storyId, ct)));
    }

    /// <summary>Thêm một câu hỏi–đáp do người tạo tự viết và tạo giọng đọc cho câu đó.</summary>
    [HttpPost("storytelling/questions")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> AddStorytellingQuestion(
        int storyId, AddStorytellingQuestionRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.AddQuestionAsync(userId, storyId, request, ct)));
    }

    [HttpPost("storytelling/questions/suggest")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> SuggestStorytellingQuestions(int storyId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.SuggestQuestionsAsync(userId, storyId, ct)));
    }

    /// <summary>Số câu bé hỏi chưa có lời đáp, theo cảnh và loại câu hỏi; không có lời bé.</summary>
    [HttpGet("storytelling/unanswered")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StorytellingUnansweredDto>>>> GetUnansweredStorytellingQuestions(
        int storyId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<IReadOnlyList<StorytellingUnansweredDto>>.Ok(await _storytelling.GetUnansweredAsync(userId, storyId, ct)));
    }

    [HttpPost("storytelling/facts/suggest")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> SuggestStorytellingFacts(
        int storyId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.SuggestFactsAsync(userId, storyId, ct)));
    }

    [HttpPost("storytelling/facts")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> AddStorytellingFact(
        int storyId, UpsertStorytellingFactRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.AddFactAsync(userId, storyId, request, ct)));
    }

    [HttpPut("storytelling/facts/{factId}")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> UpdateStorytellingFact(
        int storyId, string factId, UpsertStorytellingFactRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.UpdateFactAsync(userId, storyId, factId, request, ct)));
    }

    [HttpPost("storytelling/facts/{factId}/approve")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> ApproveStorytellingFact(
        int storyId, string factId, ApproveStorytellingFactRequest request, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.SetFactApprovalAsync(userId, storyId, factId, request, ct)));
    }

    [HttpDelete("storytelling/facts/{factId}")]
    public async Task<ActionResult<ApiResponse<StorytellingPackageDto>>> DeleteStorytellingFact(
        int storyId, string factId, CancellationToken ct)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<StorytellingPackageDto>.Ok(await _storytelling.DeleteFactAsync(userId, storyId, factId, ct)));
    }

    [HttpGet("findings/{findingId:int}/image-options")]
    [ProducesResponseType(typeof(ApiResponse<FindingImageOptionsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<FindingImageOptionsDto>>> GetFindingImageOptions(
        int storyId, int findingId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<FindingImageOptionsDto>.Ok(await _service.GetFindingImageOptionsAsync(userId, storyId, findingId, cancellationToken)));
    }

    [HttpPost("findings/{findingId:int}/image-regeneration")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegenerateFindingImage(
        int storyId, int findingId, FindingImageRegenerationRequest request, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        await _service.RegenerateIllustrationForFindingAsync(userId, storyId, findingId, request, cancellationToken);
        return Accepted();
    }
}
