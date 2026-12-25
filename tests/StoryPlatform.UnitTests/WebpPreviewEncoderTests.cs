using System.Buffers.Binary;
using SkiaSharp;
using StoryPlatform.Infrastructure.Storage;
using Xunit;

namespace StoryPlatform.UnitTests;

// Spec: docs/superpowers/specs/2026-12-25-cover-webp-preview-design.md (mục 5.2).
public sealed class WebpPreviewEncoderTests
{
    [Fact]
    public void Large_png_becomes_smaller_webp_of_same_size()
    {
        var png = Encode(Noise(320, 180), SKEncodedImageFormat.Png);

        var webp = WebpPreviewEncoder.TryEncode(png);

        Assert.NotNull(webp);
        Assert.True(webp.Length < png.Length * 0.8);
        using var codec = SKCodec.Create(new SKMemoryStream(webp));
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal((320, 180), (codec.Info.Width, codec.Info.Height));
    }

    [Fact]
    public void Keeps_transparency()
    {
        var source = Noise(200, 200);
        for (var x = 0; x < 100; x++)
            for (var y = 0; y < 100; y++) source.SetPixel(x, y, SKColors.Transparent);

        var webp = WebpPreviewEncoder.TryEncode(Encode(source, SKEncodedImageFormat.Png));

        Assert.NotNull(webp);
        using var decoded = SKBitmap.Decode(webp);
        Assert.Equal(0, decoded.GetPixel(20, 20).Alpha);
        Assert.Equal(255, decoded.GetPixel(180, 180).Alpha);
    }

    [Fact]
    public void Rotated_exif_image_is_kept()
    {
        var jpeg = Encode(Noise(320, 180), SKEncodedImageFormat.Jpeg, 100);
        Assert.NotNull(WebpPreviewEncoder.TryEncode(jpeg));

        Assert.Null(WebpPreviewEncoder.TryEncode(WithExifOrientation(jpeg, 6)));
    }

    [Fact]
    public void Too_many_pixels_is_kept()
    {
        // Chỉ sửa kích thước trong header: nếu giải mã thật thì test này tốn hơn 100 MB.
        var png = Encode(Noise(64, 64), SKEncodedImageFormat.Png);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 6000);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 5000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32(png.AsSpan(12, 17)));
        using (var codec = SKCodec.Create(new SKMemoryStream(png))) Assert.Equal(6000, codec.Info.Width);

        Assert.Null(WebpPreviewEncoder.TryEncode(png));
    }

    [Fact]
    public void Broken_file_is_kept()
    {
        var truncated = Encode(Noise(320, 180), SKEncodedImageFormat.Png)[..2000];

        Assert.Null(WebpPreviewEncoder.TryEncode([]));
        Assert.Null(WebpPreviewEncoder.TryEncode([1, 2, 3, 4, 5, 6, 7, 8]));
        Assert.Null(WebpPreviewEncoder.TryEncode(truncated));
    }

    [Fact]
    public void Little_gain_is_kept()
    {
        var webp = WebpPreviewEncoder.TryEncode(Encode(Noise(320, 180), SKEncodedImageFormat.Png));

        Assert.Null(WebpPreviewEncoder.TryEncode(webp!));
    }

    internal static byte[] NoisePng(int seed = 7) => Encode(Noise(160, 90, seed), SKEncodedImageFormat.Png);

    private static SKBitmap Noise(int width, int height, int seed = 7)
    {
        var random = new Random(seed);
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                bitmap.SetPixel(x, y, new SKColor(
                    (byte)(x * 200 / width + random.Next(40)), (byte)(y * 200 / height + random.Next(40)), (byte)(90 + random.Next(40))));
        return bitmap;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality = 100)
    {
        using (bitmap)
        using (var data = bitmap.Encode(format, quality)) return data.ToArray();
    }

    private static byte[] WithExifOrientation(byte[] jpeg, byte orientation)
    {
        // APP1 "Exif" + TIFF big-endian với đúng một thẻ Orientation (0x0112).
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0, 0x4D, 0x4D, 0, 0x2A, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}
