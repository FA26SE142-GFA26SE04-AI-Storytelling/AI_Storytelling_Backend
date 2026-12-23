using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;

namespace StoryPlatform.Api.Controllers;

[Authorize(Policy = ServiceExtensions.ChildSessionPolicy)]
[Route("api/v1/child/manual-stories/{confirmationId:int}/assets")]
public sealed class ChildPackageAssetsController(ParentStoryPackageReader reader, IMediaStorage storage) : ControllerBase
{
    [HttpGet("{assetId:int}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(int confirmationId, int assetId, CancellationToken ct)
    {
        var childId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var value) ? value : throw new UnauthorizedAccessException();
        var asset = await reader.AuthorizeAssetAsync(childId, confirmationId, assetId, ct);
        var binary = await storage.ReadAsync(asset.Url!, ct);
        // Revalidate after I/O: revocation cannot finish a newly authorized response unnoticed.
        await reader.AuthorizeAssetAsync(childId, confirmationId, assetId, ct);
        return File(binary.Content, binary.MimeType, enableRangeProcessing: true);
    }
}
