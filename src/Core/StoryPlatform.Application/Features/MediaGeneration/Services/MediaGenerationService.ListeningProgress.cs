using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    // Đếm theo đúng điều kiện hoàn tất gói: phần không bắt buộc (vd. ảnh kết quả của Làm theo lời) không tính.
    private async Task<ListeningMediaProgress> GetListeningProgressAsync(int versionId, CancellationToken ct)
    {
        var interactions = await LoadListeningInteractionsAsync(versionId, ct);
        if (interactions.Count == 0) return new(0, 0, 0, 0);
        var options = await LoadListeningOptionsAsync(interactions, ct);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.ParentStoryPackageId == null && x.StoryVersionId == versionId && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready &&
            (x.Type == MediaType.ListeningAudio || x.Type == MediaType.ListeningImage), cancellationToken: ct);
        var images = interactions.SelectMany(x => ListeningMediaRequirements.ImageOptions(x, options))
            .Where(x => x.Role != ListeningOptionRole.Result).ToArray();
        var audio = interactions.SelectMany(x => ListeningAudioParts.For(x, options).Where(part => part.Required)
            .Select(part => (x.Id, part.OptionId, part.PartKey))).ToArray();
        return new(images.Length, images.Count(x => ListeningMediaRequirements.FindImage(assets, x.Id) is not null),
            audio.Length, audio.Count(x => ListeningMediaRequirements.FindAudio(assets, x.Id, x.OptionId, x.PartKey) is not null));
    }
}
