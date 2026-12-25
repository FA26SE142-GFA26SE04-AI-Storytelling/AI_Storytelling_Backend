using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.MediaStorage;

/// <summary>
/// Bản WebP nhẹ nằm cạnh ảnh gốc, dùng cho ảnh bìa và tranh trong màn đọc. Khóa file suy ra từ khóa ảnh gốc nên khi ảnh gốc bị thay,
/// bản nhẹ cũ tự hết hiệu lực mà không cần xóa.
/// </summary>
public static class MediaPreview
{
    public const string Suffix = ".preview.webp";

    /// <summary>Đuôi bản nhẹ của giọng đọc WAV.</summary>
    public const string AudioSuffix = ".preview.mp3";
    public const string AudioSourceExtension = ".wav";

    public static bool IsAudioSource(string url) => url.EndsWith(AudioSourceExtension, StringComparison.OrdinalIgnoreCase);

    public static string KeyFor(string url) => url + (IsAudioSource(url) ? AudioSuffix : Suffix);

    /// <summary>Khóa bản nhẹ nếu nó đúng là của ảnh gốc hiện tại, ngược lại null.</summary>
    public static string? ValidKey(string? url, string? previewUrl) =>
        url is not null && previewUrl == KeyFor(url) ? previewUrl : null;

    /// <summary>Đường dẫn để hiển thị: bản nhẹ khi có, ngược lại ảnh gốc. Chỉ dùng lúc tạo link, không gán vào <see cref="MediaAsset.Url"/>.</summary>
    public static string? DisplayPath(MediaAsset asset) => ValidKey(asset.Url, asset.PreviewUrl) ?? asset.Url;

    /// <summary>Hàm tra đường dẫn gốc → đường dẫn hiển thị; đường dẫn không có bản nhẹ được trả nguyên.</summary>
    public static Func<string?, string?> DisplayPaths(IEnumerable<MediaAsset> assets)
    {
        var previews = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var asset in assets)
            if (ValidKey(asset.Url, asset.PreviewUrl) is { } key) previews[asset.Url!] = key;
        return path => path is not null && previews.TryGetValue(path, out var preview) ? preview : path;
    }
}
