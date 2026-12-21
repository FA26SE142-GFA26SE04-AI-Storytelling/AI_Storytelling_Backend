using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Features.MediaGeneration;

public sealed class SttAlignedTtsProviderTests
{
    private static readonly byte[] Wav = [0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45, 0x66, 0x6D, 0x74, 0x20, 0, 0, 0, 0];

    private sealed class FakeInner(byte[]? bytes = null, string? fingerprint = "fp") : ITtsProvider
    {
        public string? ConfigurationFingerprint => fingerprint;
        public Task<GeneratedMedia> GenerateAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new GeneratedMedia(bytes ?? Wav, "audio/wav",
                new Dictionary<string, string> { ["provider"] = "GeminiTTS", ["hasWordTimings"] = "false" }));
    }

    private sealed class FakeAligner(Func<IReadOnlyList<TimedWord>> heard) : IAudioWordAligner
    {
        public int Calls;
        public Task<IReadOnlyList<TimedWord>> RecognizeWordsAsync(byte[] audio, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(heard());
        }
    }

    private static SttAlignedTtsProvider Create(ITtsProvider inner, IAudioWordAligner aligner, TtsServiceOptions? options = null)
    {
        var services = new ServiceCollection().AddScoped(_ => aligner).BuildServiceProvider();
        return new SttAlignedTtsProvider(inner, services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Options.Options.Create(options ?? new TtsServiceOptions { AlignWordTimingsWithStt = true }),
            NullLogger<SttAlignedTtsProvider>.Instance);
    }

    private static IReadOnlyList<TimedWord> Heard(params string[] words) =>
        words.Select((w, i) => new TimedWord(w, i * 0.5, i * 0.5 + 0.4)).ToList();

    [Fact]
    public async Task AddsWordTimings_AndPassesTheQualityGate()
    {
        var provider = Create(new FakeInner(), new FakeAligner(() => Heard("thỏ", "con", "đi", "lạc")));

        var audio = await provider.GenerateAsync("Thỏ con đi lạc.");

        Assert.Equal("true", audio.GetMetadata("hasWordTimings"));
        Assert.Equal("GeminiTTS", audio.GetMetadata("provider"));
        Assert.NotNull(audio.GetMetadata("wordTimingsJson"));
        var gate = new BinaryAudioQualityGate().Validate(audio, SsmlTokenizer.Tokenize("Thỏ con đi lạc."));
        Assert.True(gate.IsPass, gate.Reason);
    }

    [Fact]
    public async Task AlignerFailure_ReturnsOriginalAudioWithoutTimings()
    {
        var aligner = new FakeAligner(() => throw new InvalidOperationException("stt down"));
        var audio = await Create(new FakeInner(), aligner).GenerateAsync("Thỏ con");

        Assert.Equal("false", audio.GetMetadata("hasWordTimings"));
        Assert.Null(audio.GetMetadata("wordTimingsJson"));
        Assert.Equal(Wav, audio.Content);
    }

    [Fact]
    public async Task PoorAlignment_ReturnsOriginalAudioWithoutTimings()
    {
        var audio = await Create(new FakeInner(), new FakeAligner(() => Heard("xe", "buýt")))
            .GenerateAsync("Thỏ con đi lạc vào rừng");

        Assert.Equal("false", audio.GetMetadata("hasWordTimings"));
        Assert.Null(audio.GetMetadata("wordTimingsJson"));
    }

    [Fact]
    public async Task OnlyAnAnsweredRejection_IsReportedAsRejected()
    {
        async Task<string?> Mark(Func<IReadOnlyList<TimedWord>> heard) =>
            (await Create(new FakeInner(), new FakeAligner(heard)).GenerateAsync("Thỏ con đi lạc vào rừng")).GetMetadata("wordTimingRejected");

        Assert.Equal("true", await Mark(() => Heard("xe", "buýt")));
        Assert.Equal("true", await Mark(() => []));
        Assert.Null(await Mark(() => throw new InvalidOperationException("stt down")));
        Assert.Null(await Mark(() => Heard("thỏ", "con", "đi", "lạc", "vào", "rừng")));
    }

    [Fact]
    public async Task Disabled_DoesNotCallTheAligner()
    {
        var aligner = new FakeAligner(() => Heard("thỏ"));
        var audio = await Create(new FakeInner(), aligner, new TtsServiceOptions { AlignWordTimingsWithStt = false })
            .GenerateAsync("Thỏ");

        Assert.Equal(0, aligner.Calls);
        Assert.Equal("false", audio.GetMetadata("hasWordTimings"));
    }

    [Fact]
    public async Task AudioLargerThanTheLimit_SkipsAlignment()
    {
        var aligner = new FakeAligner(() => Heard("thỏ"));
        var big = new byte[100];
        Wav.CopyTo(big, 0);
        var options = new TtsServiceOptions { AlignWordTimingsWithStt = true, MaxAlignedAudioBytes = 50 };

        var audio = await Create(new FakeInner(big), aligner, options).GenerateAsync("Thỏ");

        Assert.Equal(0, aligner.Calls);
        Assert.Equal("false", audio.GetMetadata("hasWordTimings"));
    }

    [Fact]
    public async Task TextWithoutWords_SkipsAlignment()
    {
        var aligner = new FakeAligner(() => Heard("x"));
        await Create(new FakeInner(), aligner).GenerateAsync("...");
        Assert.Equal(0, aligner.Calls);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var aligner = new FakeAligner(() => throw new OperationCanceledException());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Create(new FakeInner(), aligner).GenerateAsync("Thỏ con", cts.Token));
    }

    /// <summary>WAV 24 kHz 16-bit mono: tín hiệu vuông biên độ lớn, im lặng ở các khoảng (giây) cho trước.</summary>
    private static byte[] MakeWav(int seconds, params (double From, double To)[] silences)
    {
        const int rate = 24_000;
        var pcm = new byte[seconds * rate * 2];
        for (var i = 0; i < seconds * rate; i++)
        {
            var t = (double)i / rate;
            var silent = silences.Any(s => t >= s.From && t < s.To);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2),
                silent ? (short)0 : (short)(i % 40 < 20 ? 8000 : -8000));
        }
        return PcmAudioConverter.WrapAsWav(pcm, "audio/L16;codec=pcm;rate=24000");
    }

    [Fact]
    public void SplitWav_CutsAtQuietPoints_AndKeepsEverySample()
    {
        var wav = MakeWav(100, (39, 41), (79, 81));

        var slices = PcmAudioConverter.SplitWavAtQuietPoints(wav, 40, 5)!;

        Assert.Equal(3, slices.Count);
        Assert.Equal(0, slices[0].StartSeconds);
        Assert.InRange(slices[1].StartSeconds, 39, 41);
        Assert.InRange(slices[2].StartSeconds, 79, 81);
        Assert.All(slices, s => Assert.True(s.Wav.Length <= 2_800_000));
        Assert.Equal(wav.Length - 44, slices.Sum(s => s.Wav.Length - 44));
    }

    [Fact]
    public void SplitWav_MergesShortTailIntoPreviousSlice()
    {
        // Yên lặng ở 36–38 s nên chỗ cắt đầu rơi sớm (≈36 s); phần còn lại (≈44 s) không đáng thành 2 lát.
        var wav = MakeWav(80, (36, 38));

        var slices = PcmAudioConverter.SplitWavAtQuietPoints(wav, 40, 5)!;

        Assert.Equal(2, slices.Count);
        Assert.InRange(slices[1].StartSeconds, 36, 38);
        Assert.Equal(wav.Length - 44, slices.Sum(s => s.Wav.Length - 44));
    }

    [Fact]
    public void SplitWav_DoesNotMergeTail_WhenMergedSliceWouldExceedSttLimit()
    {
        // 130 s, yên lặng ở 44–46 s và 89–91 s: lát cuối ngắn (~40 s) nhưng gộp vào lát trước sẽ vượt 55 s.
        var wav = MakeWav(130, (44, 46), (89, 91));

        var slices = PcmAudioConverter.SplitWavAtQuietPoints(wav, 40, 5)!;

        Assert.All(slices, s => Assert.True(s.Wav.Length - 44 <= 55 * 48_000));
    }

    [Fact]
    public void SplitWav_ReturnsNull_WhenNotPcmWav()
    {
        Assert.Null(PcmAudioConverter.SplitWavAtQuietPoints(Wav, 40, 5));
        Assert.Null(PcmAudioConverter.SplitWavAtQuietPoints([1, 2, 3], 40, 5));
    }

    [Fact]
    public async Task LongAudio_IsAlignedInSlices_WithOffsetsAdded()
    {
        var wav = MakeWav(100, (39, 41), (79, 81));
        var slices = PcmAudioConverter.SplitWavAtQuietPoints(wav, 40, 5)!;
        // Mỗi lát "nghe" cùng hai chữ ở giây 1 và 2 (cục bộ); văn bản có đúng 3 lần như vậy.
        var aligner = new FakeAligner(() => [new TimedWord("xin", 1, 1.4), new TimedWord("chào", 2, 2.4)]);

        var audio = await Create(new FakeInner(wav), aligner).GenerateAsync("Xin chào xin chào xin chào");

        Assert.Equal(3, aligner.Calls);
        Assert.Equal("true", audio.GetMetadata("hasWordTimings"));
        Assert.Equal(wav, audio.Content);
        var words = System.Text.Json.JsonDocument.Parse(audio.GetMetadata("wordTimingsJson")!).RootElement
            .EnumerateArray().Select(e => e.GetProperty("start").GetDouble()).ToArray();
        Assert.Equal(6, words.Length);
        Assert.Equal(1 + slices[0].StartSeconds, words[0], 2);
        Assert.Equal(1 + slices[1].StartSeconds, words[2], 2);
        Assert.Equal(1 + slices[2].StartSeconds, words[4], 2);
        Assert.True(words.SequenceEqual(words.OrderBy(w => w)));
    }

    [Fact]
    public async Task LongAudio_OneSliceFails_ReturnsOriginalAudioWithoutTimings()
    {
        var wav = MakeWav(100, (39, 41), (79, 81));
        var calls = 0;
        var aligner = new FakeAligner(() => Interlocked.Increment(ref calls) == 2
            ? throw new InvalidOperationException("stt down")
            : [new TimedWord("xin", 1, 1.4)]);

        var audio = await Create(new FakeInner(wav), aligner).GenerateAsync("Xin xin xin");

        Assert.Equal("false", audio.GetMetadata("hasWordTimings"));
        Assert.Null(audio.GetMetadata("wordTimingsJson"));
        Assert.Equal(wav, audio.Content);
    }

    [Fact]
    public async Task LongAudio_BeyondChunkedLimit_SkipsAlignment()
    {
        var wav = MakeWav(100, (39, 41), (79, 81));
        var aligner = new FakeAligner(() => Heard("xin"));
        var options = new TtsServiceOptions { AlignWordTimingsWithStt = true, MaxChunkedAudioBytes = 1_000_000 };

        var audio = await Create(new FakeInner(wav), aligner, options).GenerateAsync("Xin");

        Assert.Equal(0, aligner.Calls);
        Assert.Equal("false", audio.GetMetadata("hasWordTimings"));
    }

    [Fact]
    public void Fingerprint_ChangesWhenAligned_AndStaysNullWhenInnerHasNone()
    {
        Assert.Equal("fp+stt1", Create(new FakeInner(), new FakeAligner(() => Heard())).ConfigurationFingerprint);
        Assert.Null(Create(new FakeInner(fingerprint: null), new FakeAligner(() => Heard())).ConfigurationFingerprint);
    }
}
