using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.Infrastructure.Storage;
using Xunit;

namespace StoryPlatform.UnitTests;

// Spec: docs/superpowers/specs/2026-12-25-narration-mp3-design.md (mục 5.2).
public class Mp3PreviewEncoderTests
{
    private readonly CountingLogger _logger = new();

    [Fact]
    public async Task Keeps_audio_that_is_not_16_bit_mono_wav()
    {
        var stereo = Speech(1);
        stereo[22] = 2;
        var sut = new Mp3PreviewEncoder(_logger) { Executable = "no-such-tool" };

        foreach (var audio in new[] { [], new byte[] { 1, 2, 3 }, new byte[] { 0xFF, 0xF3, 0x84, 0xC4 }, stereo })
            Assert.Null(await sut.TryEncodeAsync(audio, CancellationToken.None));

        Assert.True(sut.IsAvailable); // chưa từng chạy công cụ
    }

    [Fact]
    public async Task Missing_tool_disables_audio_once()
    {
        var sut = new Mp3PreviewEncoder(_logger) { Executable = "no-such-tool" };

        Assert.True(sut.IsAvailable);
        Assert.Null(await sut.TryEncodeAsync(Speech(1), CancellationToken.None));
        Assert.Null(await sut.TryEncodeAsync(Speech(1), CancellationToken.None));

        Assert.False(sut.IsAvailable);
        Assert.Equal(1, _logger.Warnings);
        Assert.Empty(TempFolders());
    }

    [Theory]
    [InlineData(80_000, 10, true)]
    [InlineData(81_000, 10, true)]
    [InlineData(72_000, 10, false)] // thiếu một giây
    [InlineData(88_000, 10, false)]
    [InlineData(0, 10, false)]
    public void Shortened_result_is_rejected(int mp3Bytes, double seconds, bool complete) =>
        Assert.Equal(complete, Mp3PreviewEncoder.IsComplete(mp3Bytes, seconds));

    [LameFact]
    public async Task Encodes_speech_to_64_kbps_mp3()
    {
        var mp3 = await new Mp3PreviewEncoder(_logger).TryEncodeAsync(Speech(5), CancellationToken.None);

        Assert.NotNull(mp3);
        Assert.Equal(MagicByteValidators.Mp3Mime, MagicByteValidators.ValidateAudio(mp3).DetectedMime);
        Assert.InRange(mp3.Length, 38_000, 44_000);
        Assert.Empty(TempFolders());
    }

    [LameFact]
    public async Task Cancel_and_timeout_leave_no_files()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Mp3PreviewEncoder(_logger).TryEncodeAsync(Speech(5), new CancellationToken(true)));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            new Mp3PreviewEncoder(_logger) { Timeout = TimeSpan.Zero }.TryEncodeAsync(Speech(120), CancellationToken.None));
        Assert.Empty(TempFolders());
    }

    private sealed class CountingLogger : ILogger<Mp3PreviewEncoder>
    {
        public int Warnings { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings++;
        }
    }

    private static string[] TempFolders() => Directory.GetDirectories(Path.GetTempPath(), "audio-preview-*");

    private static byte[] Speech(int seconds)
    {
        const int rate = 24_000;
        var pcm = new byte[seconds * rate * 2];
        for (var i = 0; i < pcm.Length / 2; i++)
            BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(9_000 * Math.Sin(i * 2 * Math.PI * (200 + i % 7_000 / 40) / rate)));
        return PcmAudioConverter.WrapAsWav(pcm, "audio/L16;codec=pcm;rate=24000");
    }
}

/// <summary>Test nén thật, bỏ qua khi máy không có lame.</summary>
public sealed class LameFactAttribute : FactAttribute
{
    private static readonly bool Installed = Probe();

    public LameFactAttribute()
    {
        if (!Installed) Skip = "Cài công cụ lame để chạy test này.";
    }

    private static bool Probe()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("lame", "--version") { RedirectStandardOutput = true, RedirectStandardError = true })!;
            return process.WaitForExit(5_000) && process.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }
    }
}
