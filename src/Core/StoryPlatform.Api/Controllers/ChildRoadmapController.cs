using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Api.Controllers;

/// <summary>Lộ trình của con, phía phụ huynh (Luồng 4 — WF-L4A).</summary>
[HasPermission(Permissions.Parent.ChildProfileManage)]
public class ChildRoadmapController : BaseApiController
{
    private readonly IChildRoadmapService _roadmapService;
    private readonly IChildRoadmapEnrollmentService _enrollmentService;
    private readonly IChildSkillReportService _skillReportService;

    public ChildRoadmapController(IChildRoadmapService roadmapService, IChildRoadmapEnrollmentService enrollmentService,
        IChildSkillReportService skillReportService)
    {
        _roadmapService = roadmapService;
        _enrollmentService = enrollmentService;
        _skillReportService = skillReportService;
    }

    [HttpGet("{childProfileId:int}/enrollments")]
    public async Task<ActionResult<ApiResponse<List<ChildRoadmapEnrollmentDto>>>> ListEnrollments(
        int childProfileId, [FromQuery] string? status, CancellationToken cancellationToken)
    {
        var result = await _enrollmentService.ListAsync(GetCurrentUserId(), childProfileId, status, cancellationToken);
        return HandleResult(result, "Lấy danh sách lộ trình của con thành công.");
    }

    [HttpGet("{childProfileId:int}/enrollments/{enrollmentId:int}")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapEnrollmentDetailDto>>> GetEnrollment(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var result = await _enrollmentService.GetAsync(GetCurrentUserId(), childProfileId, enrollmentId, cancellationToken);
        return HandleResult(result, "Lấy chi tiết lộ trình của con thành công.");
    }

    [HttpPost("{childProfileId:int}/enrollments/{enrollmentId:int}/cancel")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapEnrollmentDetailDto>>> CancelEnrollment(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var result = await _enrollmentService.CancelAsync(GetCurrentUserId(), childProfileId, enrollmentId, cancellationToken);
        return HandleResult(result, "Đã hủy lộ trình của con.");
    }

    [HttpGet("{childProfileId:int}/skills")]
    public async Task<ActionResult<ApiResponse<ChildSkillProfileDto>>> GetSkills(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _skillReportService.GetSkillProfileAsync(GetCurrentUserId(), childProfileId, cancellationToken);
        return HandleResult(result, "Lấy hồ sơ kỹ năng của con thành công.");
    }

    [HttpGet("{childProfileId:int}/enrollments/{enrollmentId:int}/report")]
    public async Task<ActionResult<ApiResponse<ChildEnrollmentReportDto>>> GetEnrollmentReport(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var result = await _skillReportService.GetEnrollmentReportAsync(
            GetCurrentUserId(), childProfileId, enrollmentId, cancellationToken);
        return HandleResult(result, "Lấy báo cáo lộ trình của con thành công.");
    }

    [HttpGet("{childProfileId:int}/recommendations")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapRecommendationsDto>>> GetRecommendations(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _skillReportService.GetRecommendationsAsync(GetCurrentUserId(), childProfileId, cancellationToken);
        return HandleResult(result, "Lấy gợi ý lộ trình cho con thành công.");
    }

    [HttpPost("stories")]
    public async Task<ActionResult<ApiResponse<AddRoadmapStoryResultDto>>> AddStory(
        [FromBody] AddRoadmapStoryRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _roadmapService.AddStoryAsync(GetCurrentUserId(), request, cancellationToken);
        return HandleResult(result, "Đã xử lý yêu cầu thêm truyện vào lộ trình.");
    }

    [HttpGet("{childProfileId:int}")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapDto>>> Get(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _roadmapService.GetAsync(GetCurrentUserId(), childProfileId, cancellationToken);
        return HandleResult(result, "Lấy lộ trình của con thành công.");
    }

    [HttpDelete("{childProfileId:int}/items/{itemId:int}")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapDto>>> Remove(
        int childProfileId, int itemId, CancellationToken cancellationToken)
    {
        var result = await _roadmapService.RemoveAsync(GetCurrentUserId(), childProfileId, itemId, cancellationToken);
        return HandleResult(result, "Đã gỡ truyện khỏi lộ trình.");
    }

    [HttpPut("{childProfileId:int}/order")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapDto>>> Reorder(
        int childProfileId, [FromBody] ReorderRoadmapRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _roadmapService.ReorderAsync(GetCurrentUserId(), childProfileId, request, cancellationToken);
        return HandleResult(result, "Đã đổi thứ tự lộ trình.");
    }

    [HttpDelete("{childProfileId:int}/items")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapDto>>> Clear(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _roadmapService.ClearAsync(GetCurrentUserId(), childProfileId, cancellationToken);
        return HandleResult(result, "Đã làm trống lộ trình.");
    }
}
