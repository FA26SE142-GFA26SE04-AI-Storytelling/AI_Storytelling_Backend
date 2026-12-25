namespace StoryPlatform.Application.Features.MediaStorage;

/// <summary>
/// Bản WebP nhẹ nằm cạnh ảnh gốc, dùng cho ảnh bìa trong danh sách. Khóa file suy ra từ khóa ảnh gốc nên khi ảnh gốc bị thay,
/// bản nhẹ cũ tự hết hiệu lực mà không cần xóa.
/// </summary>
public static class MediaPreview
{
    public static string KeyFor(string url) => url + ".preview.webp";

    /// <summary>Khóa bản nhẹ nếu nó đúng là của ảnh gốc hiện tại, ngược lại null.</summary>
    public static string? ValidKey(string? url, string? previewUrl) =>
        url is not null && previewUrl == KeyFor(url) ? previewUrl : null;
}
