using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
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

    public async Task<ListeningMediaPreview> GetListeningMediaAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
        var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Current story version", storyId);
        var interactions = await LoadListeningInteractionsAsync(version.Id, cancellationToken);
        if (interactions.Count == 0) return new(storyId, version.Id, []);
        var options = await LoadListeningOptionsAsync(interactions, cancellationToken);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.ParentStoryPackageId == null && x.StoryVersionId == version.Id && x.IsCurrent && !x.IsDeleted &&
            (x.Type == MediaType.ListeningAudio || x.Type == MediaType.ListeningImage), cancellationToken: cancellationToken);
        var sceneIndexes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == version.Id, cancellationToken: cancellationToken)).ToDictionary(x => x.Id, x => x.SceneIndex);

        // Tệp dùng được thì xem được; chưa có thì trả trạng thái của tệp đang tạo hoặc đã lỗi.
        static string StatusOf(MediaAsset? usable, MediaAsset? latest) =>
            usable is not null ? nameof(MediaStatus.Ready)
            : latest is null ? "Queued"
            : latest.Status == MediaStatus.Ready ? nameof(MediaStatus.ManualReview) : latest.Status.ToString();
        MediaAsset? Latest(MediaType type, int interactionId, int? optionId, string? partKey) => assets
            .Where(x => x.Type == type && x.ListeningInteractionOptionId == optionId &&
                (type == MediaType.ListeningImage || x.ListeningInteractionId == interactionId && x.AudioPartKey == partKey))
            .MaxBy(x => x.Id);

        // Truyện seed cũ lưu thẳng link https; mọi tệp khác là đường dẫn trong kho nên phải ký.
        static bool IsExternal(string path) => Uri.TryCreate(path, UriKind.Absolute, out _);
        var signed = await _mediaStorage.TryGetSignedUrlsAsync(assets.Where(ListeningMediaRequirements.IsUsable)
            .Select(x => x.Url!).Where(path => !IsExternal(path)), TimeSpan.FromMinutes(10), _logger, cancellationToken);
        string? UrlOf(MediaAsset? asset) => asset?.Url is not { } path ? null
            : !IsExternal(path) ? signed.GetValueOrDefault(path)
            : asset.RequestedPackageRevision == null && path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? path : null;

        return new(storyId, version.Id, interactions
            .Select(x => (Interaction: x, SceneIndex: x.StorySceneId is int sceneId && sceneIndexes.TryGetValue(sceneId, out var index) ? index : (int?)null))
            .OrderBy(x => x.Interaction.TargetAge).ThenBy(x => x.SceneIndex ?? int.MaxValue)
            .ThenBy(x => x.Interaction.AnchorOffset).ThenBy(x => x.Interaction.Id)
            .Select(x => new ListeningMediaItem(x.Interaction.Id, x.Interaction.Type.ToString(), x.Interaction.TargetAge, x.SceneIndex, x.Interaction.Prompt,
                ListeningMediaRequirements.ImageOptions(x.Interaction, options)
                    .Select(option => (option, Usable: ListeningMediaRequirements.FindImage(assets, option.Id), Latest: Latest(MediaType.ListeningImage, x.Interaction.Id, option.Id, null)))
                    // Phần không bắt buộc mà chưa có tệp thì không nêu, vì gói media không chờ phần đó.
                    .Where(item => item.Usable is not null || item.option.Role != ListeningOptionRole.Result)
                    .Select(item => new ListeningImageItem(item.option.Id, item.option.Text, StatusOf(item.Usable, item.Latest), UrlOf(item.Usable))).ToArray(),
                ListeningAudioParts.For(x.Interaction, options)
                    .Select(part => (part, Usable: ListeningMediaRequirements.FindAudio(assets, x.Interaction.Id, part.OptionId, part.PartKey),
                        Latest: Latest(MediaType.ListeningAudio, x.Interaction.Id, part.OptionId, part.PartKey)))
                    .Where(item => item.Usable is not null || item.part.Required)
                    .Select(item => new ListeningAudioItem(item.part.OptionId, item.part.PartKey, item.part.Text, StatusOf(item.Usable, item.Latest), UrlOf(item.Usable))).ToArray()))
            .ToArray());
    }
}
