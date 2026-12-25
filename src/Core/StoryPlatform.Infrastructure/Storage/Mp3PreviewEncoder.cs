using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using StoryPlatform.Infrastructure.AI;

namespace StoryPlatform.Infrastructure.Storage;

/// <summary>Đổi một file giọng đọc sang bản nhẹ để phát cho bé.</summary>
public interface IAudioPreviewEncoder
{
    /// <summary>False khi máy không có công cụ nén; giữ nguyên tới khi khởi động lại.</summary>
    bool IsAvailable { get; }

    /// <summary>Trả null khi nên giữ bản gốc. Ném lỗi khi nén hỏng hoặc quá giờ và nên thử lại sau.</summary>
    Task<byte[]?> TryEncodeAsync(byte[] wav, CancellationToken ct);
}

/// <summary>Đổi WAV sang MP3 bằng công cụ LAME, chạy như tiến trình riêng để treo hay hỏng cũng không ảnh hưởng API.</summary>
internal sealed class Mp3PreviewEncoder(ILogger<Mp3PreviewEncoder> logger) : IAudioPreviewEncoder
{
    // Bitrate cố định để trình duyệt tua đúng chỗ khi tô chữ và khi bé chạm vào chữ để nghe.
    private const int Kbps = 64;
    private const double MaxSizeRatio = 0.8;
    private const double MaxDurationDriftSeconds = 0.3;

    private volatile bool _available = true;

    internal string Executable { get; init; } = "lame";
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    public bool IsAvailable => _available;

    public async Task<byte[]?> TryEncodeAsync(byte[] wav, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_available || PcmAudioConverter.PcmWavSeconds(wav) is not { } seconds) return null;

        var folder = Directory.CreateTempSubdirectory("audio-preview-");
        try
        {
            var input = Path.Combine(folder.FullName, "in.wav");
            var output = Path.Combine(folder.FullName, "out.mp3");
            await File.WriteAllBytesAsync(input, wav, ct);
            if (!await RunAsync(input, output, ct)) return null;

            var mp3 = await File.ReadAllBytesAsync(output, ct);
            if (MagicByteValidators.ValidateAudio(mp3).DetectedMime != MagicByteValidators.Mp3Mime || !IsComplete(mp3.Length, seconds))
                throw new InvalidDataException("The encoded audio is not a complete MP3.");
            return mp3.Length > wav.Length * MaxSizeRatio ? null : mp3;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Bitrate cố định nên dung lượng cho biết thời lượng; chặn bản bị cụt.</summary>
    internal static bool IsComplete(int mp3Bytes, double wavSeconds) =>
        Math.Abs(mp3Bytes * 8 / (Kbps * 1000.0) - wavSeconds) <= MaxDurationDriftSeconds;

    /// <summary>Trả false khi máy không có công cụ.</summary>
    private async Task<bool> RunAsync(string input, string output, CancellationToken ct)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--quiet", "--cbr", "-b", Kbps.ToString(), "-m", "m", "-q", "2", input, output })
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            _available = false;
            logger.LogWarning("Audio encoder {Tool} is not installed; children keep hearing the original audio.", Executable);
            return false;
        }

        // Đọc hết stderr để tiến trình không bị chặn khi ghi.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            // Phải chờ tiến trình thoát hẳn rồi mới xóa được thư mục tạm.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("The audio encoder took too long.");
        }
        if (process.ExitCode != 0) throw new InvalidDataException("The audio encoder failed.");
        return true;
    }
}
