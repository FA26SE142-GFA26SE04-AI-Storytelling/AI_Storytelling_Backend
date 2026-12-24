using System.Buffers.Binary;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Tạo giọng cho lời đáp tại chỗ nhanh hơn: đọc các câu cùng lúc rồi ghép lại, nên thời gian chờ bằng câu lâu nhất chứ không
/// phải tổng các câu.
/// </summary>
public static partial class StorytellingReplySpeech
{
    private const int MaxParts = 4;
    /// <summary>Câu quá ngắn thì đọc chung với câu bên cạnh cho tự nhiên.</summary>
    private const int MinPartLength = 15;

    [GeneratedRegex(@"(?<=[.!?…][""”’]?)\s+(?=[\p{Lu}""“])", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceBreak();

    public static IReadOnlyList<string> Sentences(string text)
    {
        var parts = new List<string>();
        foreach (var sentence in SentenceBreak().Split(text.Trim()).Where(part => part.Length > 0))
        {
            if (parts.Count > 0 && (sentence.Length < MinPartLength || parts[^1].Length < MinPartLength || parts.Count == MaxParts))
                parts[^1] = $"{parts[^1]} {sentence}";
            else
                parts.Add(sentence);
        }

        return parts;
    }

    /// <summary>Các phần không ghép được (khác định dạng, không phải WAV) thì đọc lại cả lời trong một lần.</summary>
    public static async Task<GeneratedMedia> SynthesizeAsync(
        string text, Func<string, CancellationToken, Task<GeneratedMedia>> synthesize, CancellationToken ct)
    {
        var sentences = Sentences(text);
        if (sentences.Count < 2) return await synthesize(text, ct);

        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var speaking = sentences.Select(sentence => synthesize(sentence, all.Token)).ToArray();
        GeneratedMedia[] spoken;
        try
        {
            spoken = await Task.WhenAll(speaking);
        }
        catch
        {
            await all.CancelAsync();
            throw;
        }

        return Join(spoken) ?? await synthesize(text, ct);
    }

    /// <summary>Nối các file WAV PCM cùng định dạng; null khi có phần không đúng.</summary>
    public static GeneratedMedia? Join(IReadOnlyList<GeneratedMedia> parts)
    {
        var read = parts.Select(part => part is null ? null : Read(part.Content)).ToList();
        if (read.Count == 0 || read.Any(part => part is null)) return null;
        var format = read[0]!.Value.Format;
        if (read.Any(part => !part!.Value.Format.Span.SequenceEqual(format.Span))) return null;

        var length = read.Sum(part => part!.Value.Samples.Length);
        var wav = new byte[44 + length];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), 36 + length);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        format.Span.CopyTo(wav.AsSpan(20));
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), length);
        var at = 44;
        foreach (var part in read)
        {
            part!.Value.Samples.Span.CopyTo(wav.AsSpan(at));
            at += part.Value.Samples.Length;
        }

        return new GeneratedMedia(wav, "audio/wav", parts[0].Metadata);
    }

    private static (ReadOnlyMemory<byte> Format, ReadOnlyMemory<byte> Samples)? Read(byte[] wav)
    {
        if (wav.Length < 12 || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return null;
        ReadOnlyMemory<byte>? format = null;
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(at + 4));
            var body = at + 8;
            if (size < 0) return null;
            if (wav.AsSpan(at, 4).SequenceEqual("fmt "u8))
            {
                // Chỉ nối PCM thường (mã 1), phần mô tả đúng 16 byte.
                if (size < 16 || body + 16 > wav.Length || BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(body)) != 1) return null;
                format = wav.AsMemory(body, 16);
            }
            else if (wav.AsSpan(at, 4).SequenceEqual("data"u8))
            {
                var available = Math.Min(size, wav.Length - body);
                return format is { } known && available > 0 ? (known, wav.AsMemory(body, available)) : null;
            }

            if (size > wav.Length - body) return null;
            at = body + size + (size & 1);
        }

        return null;
    }
}
