using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>Media bắt buộc của tương tác; readiness và API trẻ dùng chung.</summary>
public static class ListeningMediaRequirements
{
    public static IReadOnlyList<string> Missing(ListeningInteraction interaction,
        IReadOnlyList<ListeningInteractionOption> options, IReadOnlyList<MediaAsset> assets)
    {
        var missing = new List<string>();
        var ownAge10 = options.Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted).ToArray();
        if (interaction.Type == ListeningInteractionType.ParallelTracks &&
            ParallelTracksDefinition.TryParse(interaction.LayoutJson)?.IsValid(ownAge10.Count(x => x.Role == ListeningOptionRole.Node),
                ownAge10.Count(x => x.Role == ListeningOptionRole.Card)) != true)
            missing.Add($"{interaction.Id}:i:layout");
        if (interaction.Type == ListeningInteractionType.LogicPuzzle &&
            PuzzleLayout.TryParse(interaction.LayoutJson)?.IsValid(ownAge10.Count(x => x.Role == ListeningOptionRole.Fact)) != true)
            missing.Add($"{interaction.Id}:i:layout");
        foreach (var part in ListeningAudioParts.For(interaction, options).Where(x => x.Required))
            if (FindAudio(assets, interaction.Id, part.OptionId, part.PartKey) is null)
                missing.Add($"{interaction.Id}:{(part.OptionId is int optionId ? $"o{optionId}" : "i")}:{part.PartKey}");
        // Ảnh kết quả (Result) của Làm theo lời chỉ là phần thêm: thiếu thì bé vẫn làm được bằng cách hiện cũ, không chặn tương tác.
        foreach (var option in ImageOptions(interaction, options).Where(x => x.Role != ListeningOptionRole.Result))
            if (FindImage(assets, option.Id) is null)
                missing.Add($"{interaction.Id}:o{option.Id}:image");
        if (interaction.Type == ListeningInteractionType.PictureSearch)
        {
            var hotspot = HotspotBox.TryParse(interaction.HotspotJson);
            if (hotspot is null || !assets.Any(asset => asset.Id == hotspot.AssetId &&
                asset.Type == MediaType.Illustration && IsUsable(asset)))
                missing.Add($"{interaction.Id}:i:hotspot");
        }
        if (interaction.Type == ListeningInteractionType.RelationshipMap)
        {
            var own = options.Where(option => option.ListeningInteractionId == interaction.Id && !option.IsDeleted).ToArray();
            var nodes = own.Count(option => option.Role == ListeningOptionRole.Node);
            var cards = own.Count(option => option.Role == ListeningOptionRole.Card);
            if (own.Length != nodes + cards || RelationMap.TryParse(interaction.RelationsJson)?.IsValid(nodes, cards) != true)
                missing.Add($"{interaction.Id}:i:relations");
        }
        // Bong bóng suy nghĩ: bé nhìn nhân vật trong tranh của đoạn, nên cần tranh minh họa dùng được.
        if (interaction.Type == ListeningInteractionType.ThoughtBubble && !assets.Any(asset =>
                asset.Type == MediaType.Illustration && asset.StorySceneId == interaction.StorySceneId && IsUsable(asset)))
            missing.Add($"{interaction.Id}:i:picture");
        return missing;
    }

    /// <summary>Loại có tranh gắn với đáp án: Đoán tranh, Chạm vào nhân vật, Chữ cái (chân dung) và điểm dừng nghĩa đen tuổi 6.</summary>
    public static bool HasOptionImages(ListeningInteraction interaction) =>
        interaction.Type is ListeningInteractionType.PicturePrediction or ListeningInteractionType.WhoSaidIt
            or ListeningInteractionType.FollowAction
            or ListeningInteractionType.RelationshipMap
            or ListeningInteractionType.CompareTable or ListeningInteractionType.ParallelTracks
            or ListeningInteractionType.CharacterLetter ||
        interaction is { Type: ListeningInteractionType.Checkpoint, Kind: CheckpointKind.Literal };

    /// <summary>Loại có đáp án là một nhân vật: ảnh vẽ riêng chân dung nhân vật đó, không lấy cảnh truyện.</summary>
    public static bool UsesCharacterPortrait(ListeningInteraction interaction) =>
        interaction.Type is ListeningInteractionType.WhoSaidIt or ListeningInteractionType.RelationshipMap
            or ListeningInteractionType.CharacterLetter;

    public static IEnumerable<ListeningInteractionOption> ImageOptions(ListeningInteraction interaction,
        IReadOnlyList<ListeningInteractionOption> options) => options
        .Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted && HasOptionImages(interaction) &&
            (interaction.Type != ListeningInteractionType.CharacterLetter || x.IsMatch) &&
            (interaction.Type is not (ListeningInteractionType.RelationshipMap or ListeningInteractionType.CompareTable or ListeningInteractionType.ParallelTracks) || x.Role == ListeningOptionRole.Node))
        .OrderBy(x => x.SortOrder);

    public static MediaAsset? FindAudio(IReadOnlyList<MediaAsset> assets, int interactionId, int? optionId, string partKey) =>
        NewestUsable(assets.Where(asset => asset.Type == MediaType.ListeningAudio && asset.ListeningInteractionId == interactionId &&
            asset.ListeningInteractionOptionId == optionId && asset.AudioPartKey == partKey));

    public static MediaAsset? FindImage(IReadOnlyList<MediaAsset> assets, int optionId) =>
        NewestUsable(assets.Where(asset => asset.Type == MediaType.ListeningImage && asset.ListeningInteractionOptionId == optionId));

    internal static bool IsUsable(MediaAsset asset) =>
        asset.IsCurrent && !asset.IsDeleted && asset.Status == MediaStatus.Ready &&
        asset.ValidationStatus == ValidationStatus.Passed && !string.IsNullOrWhiteSpace(asset.Url);

    private static MediaAsset? NewestUsable(IEnumerable<MediaAsset> assets) =>
        assets.Where(IsUsable).OrderByDescending(asset => asset.CompletedAt ?? asset.CreatedAt)
            .ThenByDescending(asset => asset.Id).FirstOrDefault();
}
