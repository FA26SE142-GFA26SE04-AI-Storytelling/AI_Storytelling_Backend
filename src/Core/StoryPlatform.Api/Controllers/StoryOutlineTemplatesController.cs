using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.ParentAuthoring;

namespace StoryPlatform.Api.Controllers;

[ApiController]
[HasPermission(Permissions.Parent.StoryAuthor)]
[Route("api/v1/story-outline-templates")]
public sealed class StoryOutlineTemplatesController(StoryOutlineTemplateService service) : ControllerBase
{
    [HttpGet]
    public IActionResult Get(string locale = "vi", string? purpose = null, int age = 8) =>
        Ok(ApiResponse<StoryOutlineTemplatePage>.Ok(service.Get(locale, purpose, age)));

    [HttpGet("{templateId}")]
    public IActionResult GetById(string templateId, int age = 8) =>
        Ok(ApiResponse<StoryOutlineTemplate>.Ok(service.GetById(templateId, age)));

    [HttpPost("{templateId}/render")]
    public IActionResult Render(string templateId, RenderStoryOutlineRequest request, int age = 8) =>
        Ok(ApiResponse<RenderStoryOutlineResult>.Ok(service.Render(templateId, age, request)));
}
