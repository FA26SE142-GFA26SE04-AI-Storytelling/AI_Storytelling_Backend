using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaStorage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed class ChildMediaUrlSigner : IChildMediaUrlSigner
{
    /// <summary>Bé có thể đọc một truyện khá lâu sau khi mở, nên link sống lâu hơn link xem trước của phụ huynh (10 phút).</summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(2);

    private readonly IMediaStorage _storage;
    private readonly ILogger<ChildMediaUrlSigner> _logger;

    public ChildMediaUrlSigner(IMediaStorage storage, ILogger<ChildMediaUrlSigner> logger)
    {
        _storage = storage;
        _logger = logger;
    }

    public Task<Func<string?, string?>> SignAsync(IEnumerable<string?> paths, CancellationToken cancellationToken = default) =>
        SignForAsync(paths, Expiry, cancellationToken);

    public async Task<Func<string?, string?>> SignForAsync(
        IEnumerable<string?> paths, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        var unique = paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!)
            .Distinct(StringComparer.Ordinal).ToList();
        // Một tranh/âm thanh lỗi không được làm hỏng cả phiên đọc: link đó là null để giao diện dùng hình/giọng mặc định.
        var signed = await _storage.TryGetSignedUrlsAsync(unique.Where(NeedsSigning), expiry, _logger, cancellationToken);
        return path => string.IsNullOrWhiteSpace(path) ? null
            : NeedsSigning(path) ? signed.GetValueOrDefault(path)
            : DirectUrl(path);
    }

    private static bool NeedsSigning(string path) =>
        !path.StartsWith("/api/", StringComparison.Ordinal) && !Uri.TryCreate(path, UriKind.Absolute, out _);

    private static string? DirectUrl(string path)
    {
        // URL proxy nội bộ của phụ huynh/bé (/api/...) đã dùng được trực tiếp, không ký như đường dẫn kho.
        if (path.StartsWith("/api/", StringComparison.Ordinal)) return path;

        // Dữ liệu seed cũ có thể lưu sẵn link https đầy đủ thay vì đường dẫn trong kho.
        return Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? path : null;
    }
}

/// <summary>Ký toàn bộ link media trong các DTO trả cho bé.</summary>
public static class ChildMediaUrlSigning
{
    /// <param name="displayPath">Đổi đường dẫn gốc sang bản nhẹ trước khi ký (xem <see cref="MediaPreview.DisplayPaths"/>).</param>
    public static async Task SignAsync(this IChildMediaUrlSigner? signer, ReadingContentDto content, CancellationToken ct,
        Func<string?, string?>? displayPath = null)
    {
        if (signer is null) return;
        var interactions = content.Scenes.Select(scene => scene.Interaction).OfType<ReadingInteractionDto>().ToList();
        var paths = content.Scenes.Select(scene => scene.IllustrationUrl)
            .Concat(content.Scenes.Select(scene => scene.StorytellingCue?.PromptAudioUrl))
            .Concat(content.Scenes.SelectMany(scene => scene.Illustrations).Select(picture => picture.Url))
            .Concat(content.Scenes.SelectMany(scene => scene.Segments).Select(segment => segment.AudioUrl))
            .Concat(content.Vocabulary.Select(word => word.AudioUrl))
            .Concat(interactions.Select(interaction => interaction.ModelAudioUrl))
            .Concat(interactions.Select(interaction => interaction.CharacterImageUrl))
            .Concat(interactions.Select(interaction => interaction.SearchImageUrl))
            .Concat(interactions.SelectMany(interaction => interaction.Statements ?? []).Select(item => item.AudioUrl))
            .Concat(interactions.SelectMany(interaction => interaction.ActionItems ?? []).SelectMany(item => new[] { item.ImageUrl, item.AudioUrl }))
            .Concat(interactions.SelectMany(interaction => interaction.ActionTarget is { } target ? new[] { target.ImageUrl, target.AudioUrl } : []))
            .Concat(interactions.Select(interaction => interaction.ActionResultImageUrl))
            .Concat(interactions.SelectMany(interaction => interaction.WordCards ?? []).Select(item => item.AudioUrl))
            .Concat(interactions.SelectMany(interaction => interaction.AudioUrls.Values))
            .Concat(interactions.SelectMany(interaction => interaction.LetterOptions ?? []).Select(option => option.SoundAudioUrl))
            .Concat(interactions.SelectMany(interaction => interaction.Speakers ?? []).SelectMany(speaker => new[] { speaker.ImageUrl, speaker.NameAudioUrl }))
            .Concat(interactions.SelectMany(interaction => interaction.Facts ?? []).Select(fact => fact.AudioUrl))
            .Concat(interactions.SelectMany(interaction => interaction.Subjects ?? []).SelectMany(subject => new[] { subject.ImageUrl, subject.AudioUrl }))
            .Concat(interactions.SelectMany(interaction => (interaction.CompareCards ?? []).Concat(interaction.PlanCards ?? []).Concat(interaction.ChainCards ?? []))
                .SelectMany(card => new[] { card.AudioUrl, card.ImageUrl, card.FeedbackAudioUrl }))
            .Concat(interactions.SelectMany(interaction => interaction.Tracks ?? []).SelectMany(track => track.Events).Select(entry => entry.AudioUrl))
            .Concat(interactions.SelectMany(interaction => interaction.Options)
                .SelectMany(option => new[] { option.ImageUrl, option.AudioUrl, option.FeedbackAudioUrl }))
            .Concat(interactions.SelectMany(AgeCards).SelectMany(option => new[] { option.ImageUrl, option.AudioUrl, option.FeedbackAudioUrl }))
            .Concat(interactions.SelectMany(interaction => interaction.Nodes ?? []).SelectMany(node => new[] { node.ImageUrl, node.AudioUrl }))
            .Concat(interactions.SelectMany(interaction => interaction.Lines ?? []).Select(line => line.AudioUrl))
            .Concat(interactions.SelectMany(interaction => (interaction.Effects ?? []).Concat(interaction.Causes ?? [])).Select(card => card.AudioUrl))
            .Concat(interactions.Select(interaction => interaction.SceneImageUrl))
            .Concat(new[] { content.ReadAloudPractice?.AudioUrl, content.ReadAloudPractice?.PraiseAudioUrl, content.LessonAudioUrl });
        var display = displayPath ?? (path => path);
        var signed = await signer.SignAsync(paths.Select(display), ct);
        string? url(string? path) => signed(display(path));

        foreach (var scene in content.Scenes)
        {
            scene.IllustrationUrl = url(scene.IllustrationUrl);
            if (scene.StorytellingCue is not null) scene.StorytellingCue.PromptAudioUrl = url(scene.StorytellingCue.PromptAudioUrl);
            foreach (var picture in scene.Illustrations) picture.Url = url(picture.Url);
            foreach (var segment in scene.Segments) segment.AudioUrl = url(segment.AudioUrl);
        }
        foreach (var word in content.Vocabulary) word.AudioUrl = url(word.AudioUrl);
        content.LessonAudioUrl = url(content.LessonAudioUrl);
        foreach (var interaction in interactions)
        {
            interaction.Facts = interaction.Facts?.Select(fact => fact with { AudioUrl = url(fact.AudioUrl) }).ToArray();
            interaction.Subjects = interaction.Subjects?.Select(subject => subject with { ImageUrl = url(subject.ImageUrl), AudioUrl = url(subject.AudioUrl) }).ToArray();
            interaction.Tracks = interaction.Tracks?.Select(track => track with { Events = track.Events.Select(entry => entry with { AudioUrl = url(entry.AudioUrl) }).ToArray() }).ToArray();
            foreach (var card in (interaction.CompareCards ?? []).Concat(interaction.PlanCards ?? []).Concat(interaction.ChainCards ?? []))
            {
                card.AudioUrl = url(card.AudioUrl);
                card.ImageUrl = url(card.ImageUrl);
                card.FeedbackAudioUrl = url(card.FeedbackAudioUrl);
            }
            interaction.ModelAudioUrl = url(interaction.ModelAudioUrl);
            interaction.CharacterImageUrl = url(interaction.CharacterImageUrl);
            interaction.SearchImageUrl = url(interaction.SearchImageUrl);
            foreach (var statement in interaction.Statements ?? []) statement.AudioUrl = url(statement.AudioUrl);
            foreach (var item in interaction.ActionItems ?? [])
            {
                item.ImageUrl = url(item.ImageUrl);
                item.AudioUrl = url(item.AudioUrl);
            }
            if (interaction.ActionTarget is { } target)
            {
                target.ImageUrl = url(target.ImageUrl);
                target.AudioUrl = url(target.AudioUrl);
            }
            if (interaction.ActionResultImageUrl is not null) interaction.ActionResultImageUrl = url(interaction.ActionResultImageUrl);
            foreach (var card in interaction.WordCards ?? []) card.AudioUrl = url(card.AudioUrl);
            foreach (var letter in interaction.LetterOptions ?? []) letter.SoundAudioUrl = url(letter.SoundAudioUrl);
            foreach (var speaker in interaction.Speakers ?? [])
            {
                speaker.ImageUrl = url(speaker.ImageUrl);
                speaker.NameAudioUrl = url(speaker.NameAudioUrl);
            }
            interaction.AudioUrls = interaction.AudioUrls
                .Select(pair => (pair.Key, Url: url(pair.Value)))
                .Where(pair => pair.Url is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Url!);
            foreach (var option in interaction.Options.Concat(AgeCards(interaction)))
            {
                option.ImageUrl = url(option.ImageUrl);
                option.AudioUrl = url(option.AudioUrl);
                option.FeedbackAudioUrl = url(option.FeedbackAudioUrl);
            }
            interaction.Nodes = interaction.Nodes?.Select(node => node with { ImageUrl = url(node.ImageUrl), AudioUrl = url(node.AudioUrl) }).ToArray();
            foreach (var line in interaction.Lines ?? []) line.AudioUrl = url(line.AudioUrl);
            foreach (var card in (interaction.Effects ?? []).Concat(interaction.Causes ?? [])) card.AudioUrl = url(card.AudioUrl);
            interaction.SceneImageUrl = url(interaction.SceneImageUrl);
        }
        if (content.ReadAloudPractice is { } practice)
        {
            practice.AudioUrl = url(practice.AudioUrl);
            practice.PraiseAudioUrl = url(practice.PraiseAudioUrl);
            if (string.IsNullOrWhiteSpace(practice.AudioUrl) || string.IsNullOrWhiteSpace(practice.PraiseAudioUrl))
                content.ReadAloudPractice = null;
        }
    }

    /// <summary>Thẻ chữ có tiếng của tuổi 9 (lý do, kết quả "nếu… thì…", câu biên tập, thẻ quan hệ) nằm ngoài Options nên phải ký riêng.</summary>
    private static IEnumerable<ReadingInteractionOptionDto> AgeCards(ReadingInteractionDto interaction) =>
        (interaction.Reasons ?? []).Concat(interaction.Outcomes ?? []).Concat(interaction.EditSentences ?? []).Concat(interaction.Cards ?? []);

    /// <summary>Ký các link trong một bảng tra (khoá → đường dẫn); link không ký được bị bỏ khỏi bảng.</summary>
    public static async Task<IReadOnlyDictionary<TKey, string>> SignValuesAsync<TKey>(
        this IChildMediaUrlSigner? signer, IEnumerable<KeyValuePair<TKey, string>> map, CancellationToken ct) where TKey : notnull
    {
        var pairs = map.ToList();
        if (signer is null) return pairs.ToDictionary(pair => pair.Key, pair => pair.Value);
        var url = await signer.SignAsync(pairs.Select(pair => (string?)pair.Value), ct);
        return pairs.Select(pair => (pair.Key, Url: url(pair.Value)))
            .Where(pair => pair.Url is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Url!);
    }

    /// <summary>Ký một link đơn lẻ (phản hồi tương tác, âm thanh từ vựng).</summary>
    public static async Task<string?> SignAsync(this IChildMediaUrlSigner? signer, string? path, CancellationToken ct)
    {
        if (signer is null || string.IsNullOrWhiteSpace(path)) return path;
        return (await signer.SignAsync(new[] { path }, ct))(path);
    }
}
