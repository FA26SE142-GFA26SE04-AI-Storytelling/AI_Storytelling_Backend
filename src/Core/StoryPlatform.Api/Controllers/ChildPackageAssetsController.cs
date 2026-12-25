using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Api.Controllers;

[Authorize(Policy = ServiceExtensions.ChildSessionPolicy)]
[Route("api/v1/child/manual-stories/{confirmationId:int}/assets")]
public sealed class ChildPackageAssetsController(
    ParentStoryPackageReader reader, IMediaStorage storage, ILogger<ChildPackageAssetsController>? logger = null) : ControllerBase
{
    [HttpGet("{assetId:int}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(int confirmationId, int assetId, CancellationToken ct)
    {
        var childId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var value) ? value : throw new UnauthorizedAccessException();
        var asset = await reader.AuthorizeAssetAsync(childId, confirmationId, assetId, ct);
        var binary = await ReadAsync(asset, ct);
        // Revalidate after I/O: revocation cannot finish a newly authorized response unnoticed.
        await reader.AuthorizeAssetAsync(childId, confirmationId, assetId, ct);
        return File(binary.Content, binary.MimeType, enableRangeProcessing: true);
    }

    /// <summary>Đọc bản nhẹ của tranh nếu có; đọc lỗi thì quay về ảnh gốc để bé vẫn thấy tranh.</summary>
    private async Task<GeneratedMedia> ReadAsync(MediaAsset asset, CancellationToken ct)
    {
        if (MediaPreview.ValidKey(asset.Url, asset.PreviewUrl) is { } preview)
        {
            try
            {
                return await storage.ReadAsync(preview, ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger?.LogWarning("Picture preview of asset {AssetId} could not be read ({ExceptionType}); using the original.",
                    asset.Id, exception.GetType().Name);
            }
        }
        return await storage.ReadAsync(asset.Url!, ct);
    }
}
