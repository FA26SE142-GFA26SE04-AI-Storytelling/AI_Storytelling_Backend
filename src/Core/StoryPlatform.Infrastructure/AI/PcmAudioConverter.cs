using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace StoryPlatform.Infrastructure.AI;

internal static partial class PcmAudioConverter
{
    private const double MinTailSeconds = 20;
    private const double MaxMergedSliceSeconds = 55;

    public static bool IsLinear16(string? mimeType) =>
        !string.IsNullOrWhiteSpace(mimeType) &&
        (mimeType.StartsWith("audio/L16", StringComparison.OrdinalIgnoreCase) ||
         mimeType.Contains("codec=pcm", StringComparison.OrdinalIgnoreCase));

    public static byte[] WrapAsWav(byte[] pcm, string? mimeType)
    {
        const short channels = 1;
        const short bitsPerSample = 16;
        var sampleRate = ParseSampleRate(mimeType) ?? 24_000;
        var byteRate = sampleRate * channels * bitsPerSample / 8;
        var blockAlign = (short)(channels * bitsPerSample / 8);
        var output = new byte[44 + pcm.Length];

        "RIFF"u8.CopyTo(output.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), 36 + pcm.Length);
        "WAVE"u8.CopyTo(output.AsSpan(8, 4));
        "fmt "u8.CopyTo(output.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(32, 2), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(34, 2), bitsPerSample);
        "data"u8.CopyTo(output.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(40, 4), pcm.Length);
        pcm.CopyTo(output, 44);
        return output;
    }

    /// <summary>
    /// Cắt WAV PCM 16-bit mono thành các lát dài khoảng <paramref name="targetSeconds"/>, mỗi chỗ cắt chọn điểm
    /// yên lặng nhất trong ±<paramref name="searchSeconds"/> để ít cắt giữa chữ. Trả null nếu không phải WAV PCM 16-bit mono.
    /// </summary>
    public static List<(byte[] Wav, double StartSeconds)>? SplitWavAtQuietPoints(byte[] wav, double targetSeconds, double searchSeconds)
    {
        if (!TryParsePcmWav(wav, out var rate, out var dataOffset, out var dataLength) || targetSeconds <= 0) return null;

        var pcm = wav.AsSpan(dataOffset, dataLength);
        var bytesPerSecond = rate * 2;
        var frame = Math.Max(2, rate / 50 * 2);   // khung 20 ms, căn theo mẫu 16-bit
        var cuts = new List<int> { 0 };
        while (true)
        {
            var wanted = cuts[^1] + (int)(targetSeconds * bytesPerSecond) / 2 * 2;
            if (wanted + frame >= dataLength) break;
            var from = Math.Max(cuts[^1] + frame, wanted - (int)(searchSeconds * bytesPerSecond));
            var to = Math.Min(dataLength - frame, wanted + (int)(searchSeconds * bytesPerSecond));
            var best = Math.Min(wanted, to);
            var bestEnergy = long.MaxValue;
            for (var position = from / 2 * 2; position <= to; position += frame)
            {
                long energy = 0;
                for (var i = position; i < position + frame; i += 2)
                    energy += Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i, 2)));
                if (energy < bestEnergy) { bestEnergy = energy; best = position; }
            }
            cuts.Add(best);
        }
        // Lát đuôi ngắn không đáng một lần STT: gộp vào lát trước nếu lát gộp vẫn dưới giới hạn STT đồng bộ.
        if (cuts.Count > 1
            && dataLength - cuts[^1] < MinTailSeconds * bytesPerSecond
            && dataLength - cuts[^2] <= MaxMergedSliceSeconds * bytesPerSecond)
            cuts.RemoveAt(cuts.Count - 1);
        cuts.Add(dataLength);

        var mime = $"audio/L16;codec=pcm;rate={rate}";
        var slices = new List<(byte[], double)>(cuts.Count - 1);
        for (var i = 0; i < cuts.Count - 1; i++)
            slices.Add((WrapAsWav(pcm[cuts[i]..cuts[i + 1]].ToArray(), mime), (double)cuts[i] / bytesPerSecond));
        return slices;
    }

    /// <summary>Thời lượng của WAV PCM 16-bit mono; null nếu là loại khác.</summary>
    public static double? PcmWavSeconds(byte[] wav) =>
        TryParsePcmWav(wav, out var rate, out _, out var dataLength) ? dataLength / (rate * 2.0) : null;

    private static bool TryParsePcmWav(byte[] wav, out int sampleRate, out int dataOffset, out int dataLength)
    {
        sampleRate = dataOffset = dataLength = 0;
        if (wav.Length < 44 || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return false;

        var isPcm16Mono = false;
        var position = 12;
        while (position + 8 <= wav.Length)
        {
            var id = wav.AsSpan(position, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(position + 4, 4));
            if (size < 0) return false;
            var body = position + 8;
            if (id.SequenceEqual("fmt "u8) && size >= 16 && body + 16 <= wav.Length)
            {
                isPcm16Mono = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(body, 2)) == 1
                    && BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(body + 2, 2)) == 1
                    && BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(body + 14, 2)) == 16;
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(body + 4, 4));
            }
            else if (id.SequenceEqual("data"u8))
            {
                dataOffset = body;
                dataLength = Math.Min(size, wav.Length - body) / 2 * 2;
                return isPcm16Mono && sampleRate is >= 8_000 and <= 192_000 && dataLength > 0;
            }
            position = body + size + (size & 1);
        }
        return false;
    }

    private static int? ParseSampleRate(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType)) return null;
        var match = SampleRateRegex().Match(mimeType);
        return match.Success && int.TryParse(match.Groups[1].Value, out var rate) && rate is >= 8_000 and <= 192_000
            ? rate
            : null;
    }

    [GeneratedRegex(@"(?:^|[;\s])rate=(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SampleRateRegex();
}
