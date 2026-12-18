using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

/// <summary>Thư viện chung: truyện của Creator đã được duyệt và công khai, cho mọi vai trò đăng nhập.</summary>
[HasPermission(Permissions.Shared.CommunityView)]
[Route("api/v1/Story/community")]
public class StoryCommunityController : BaseApiController
{
    private readonly IStoryService _storyService;
    private readonly IMediaGenerationService _mediaService;

    private readonly IStoryReviewService _reviewService;

    public StoryCommunityController(IStoryService storyService, IMediaGenerationService mediaService, IStoryReviewService reviewService)
    {
        _storyService = storyService;
        _mediaService = mediaService;
        _reviewService = reviewService;
    }

    /// <summary>Danh sách truyện Creator đã công khai, có lọc, phân trang và lượt xem/yêu thích; orderBy = views | favorites.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<CommunityStoryDto>>>> GetStories(
        [FromQuery] StoryFilterRequestDto filter, CancellationToken cancellationToken)
    {
        var result = await _storyService.GetPublishedCreatorStoriesAsync(filter, cancellationToken);
        return HandleResult(result, "Lấy thư viện cộng đồng thành công.");
    }

    /// <summary>
    /// Truyện cộng đồng xem nhiều nhất cho trang giới thiệu, khách chưa đăng nhập gọi được.
    /// Chỉ trả tên, bìa và tuổi: nội dung truyện vẫn phải đăng nhập mới xem. Cache 60 giây trong RAM (khách chưa đăng nhập).
    /// </summary>
    [AllowAnonymous]
    [OutputCache(PolicyName = OutputCachePolicies.CommunityShowcase)]
    [HttpGet("showcase")]
    public async Task<ActionResult<ApiResponse<List<CommunityShowcaseStoryDto>>>> GetShowcase(
        [FromQuery] int pageSize = 12, CancellationToken cancellationToken = default)
    {
        var filter = new StoryFilterRequestDto { PageSize = Math.Clamp(pageSize, 1, 24), OrderBy = "views", IsDescending = true };
        var page = await _storyService.GetPublishedCreatorStoriesAsync(filter, cancellationToken);
        var result = page.Items.Select(s => new CommunityShowcaseStoryDto(s.Id, s.Title, s.CoverImageUrl, s.AgeBand, s.TargetAge)).ToList();
        return HandleResult(result, "Lấy truyện cộng đồng nổi bật thành công.");
    }

    /// <summary>Truyện công khai hợp với mục "Bé thích đọc về" của một bé; chỉ phụ huynh sở hữu hồ sơ bé gọi được.</summary>
    [HasPermission(Permissions.Parent.ChildProfileManage)]
    [HttpGet("recommended")]
    public async Task<ActionResult<ApiResponse<ChildRecommendedStoriesDto>>> GetRecommendedForChild(
        [FromQuery] int childProfileId, [FromQuery] PageRequest page, CancellationToken cancellationToken)
    {
        var result = await _storyService.GetRecommendedForChildAsync(GetCurrentUserId(), childProfileId, page, cancellationToken);
        return HandleResult(result, "Lấy truyện đề xuất cho bé thành công.");
    }

    /// <summary>Truyện đang công khai của chính Creator, kèm lượt xem/yêu thích.</summary>
    [HasPermission(Permissions.Creator.CommunityManage)]
    [HttpGet("/api/v1/creator/stories/published")]
    public async Task<ActionResult<ApiResponse<PagedResult<CommunityStoryDto>>>> GetMyPublishedStories(
        [FromQuery] StoryFilterRequestDto filter, CancellationToken cancellationToken)
    {
        var result = await _storyService.GetMyPublishedCreatorStoriesAsync(GetCurrentUserId(), filter, cancellationToken);
        return HandleResult(result, "Lấy danh sách truyện đã đăng thành công.");
    }

    /// <summary>Ảnh minh họa và giọng đọc (chỉ đọc) của một truyện Creator đã công khai.</summary>
    [HttpGet("{id:int}/media")]
    public async Task<ActionResult<ApiResponse<StoryMediaPackage>>> GetStoryMedia(
        int id, CancellationToken cancellationToken)
    {
        var package = await _mediaService.GetPublishedCreatorPackageAsync(id, cancellationToken);
        return HandleResult(package, "Lấy tranh và giọng đọc thành công.");
    }

    /// <summary>Tương tác lúc nghe và câu đố (chỉ đọc) của một truyện Creator đã công khai.</summary>
    [HttpGet("{id:int}/learning")]
    public async Task<ActionResult<ApiResponse<CommunityLearningPreviewDto>>> GetStoryLearning(
        int id, CancellationToken cancellationToken)
    {
        var preview = await _reviewService.GetPublishedLearningPreviewAsync(id, cancellationToken);
        return HandleResult(preview, "Lấy tương tác và câu đố thành công.");
    }
}
