using Microsoft.AspNetCore.Mvc;
using StoryPlatform.AI.Application.OutlineExpansion;
using StoryPlatform.Contracts.AI.OutlineExpansion;

namespace StoryPlatform.AI.Api.Controllers;

[ApiController]
[Route("api/ai/outline-expansion")]
[RequestSizeLimit(1_000_000)]
public sealed class OutlineExpansionController(OutlineExpansionHandler handler) : ControllerBase
{
    [HttpPost]
    public Task<OutlineExpansionAiResult> Generate(OutlineExpansionAiRequest request, CancellationToken ct) =>
        handler.HandleAsync(request, ct);
}
