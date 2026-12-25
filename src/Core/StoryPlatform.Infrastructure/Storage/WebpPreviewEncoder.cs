using SkiaSharp;

namespace StoryPlatform.Infrastructure.Storage;

/// <summary>Đổi một ảnh sang WebP nhẹ, giữ nguyên kích thước.</summary>
internal static class WebpPreviewEncoder
{
    public const int Quality = 85;
    public const int MaxPixels = 25_000_000;
    private const double MaxSizeRatio = 0.8;

    /// <summary>Trả null khi nên giữ ảnh gốc: ảnh xoay bằng EXIF, ảnh động, ảnh quá lớn, ảnh hỏng, hoặc nén không giảm được bao nhiêu.</summary>
    public static byte[]? TryEncode(byte[] image)
    {
        if (image.Length == 0) return null;
        using var source = SKData.CreateCopy(image);
        using var codec = SKCodec.Create(source);
        // Các kiểm tra này chỉ đọc header, chưa cấp bộ nhớ cho điểm ảnh.
        if (codec is null || codec.EncodedOrigin != SKEncodedOrigin.TopLeft || codec.FrameCount > 1
            || (long)codec.Info.Width * codec.Info.Height > MaxPixels) return null;

        using var colorSpace = SKColorSpace.CreateSrgb();
        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        using var bitmap = new SKBitmap(
            new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, alpha, colorSpace));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) return null;

        using var webp = bitmap.Encode(SKEncodedImageFormat.Webp, Quality);
        return webp is null || webp.Size > image.Length * MaxSizeRatio ? null : webp.ToArray();
    }
}
