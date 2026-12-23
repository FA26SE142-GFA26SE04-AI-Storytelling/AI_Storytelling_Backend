using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Bọc nhà cung cấp TTS không có mốc từng chữ (Gemini): nghe lại audio bằng STT rồi căn vào văn bản gốc.
/// Lời kể nghe lại không đủ độ phủ (giọng đọc sót chữ) thì tạo lại một lần và giữ bản khớp hơn.
/// Mọi lỗi (trừ hủy) đều trả audio gốc không mốc; audio không bao giờ bị chặn vì căn mốc.
/// </summary>
internal sealed class SttAlignedTtsProvider(
    ITtsProvider inner, IServiceScopeFactory scopes, IOptions<TtsServiceOptions> options,
    ILogger<SttAlignedTtsProvider> logger) : ITtsProvider
{
    private readonly TtsServiceOptions _options = options.Value;

    public string? ConfigurationFingerprint =>
        inner.ConfigurationFingerprint is { } fingerprint && _options.AlignWordTimingsWithStt ? fingerprint + "+stt1" : inner.ConfigurationFingerprint;

    public bool SupportsNarrationDirection => inner.SupportsNarrationDirection;

    public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default) =>
        GenerateAsync(exactSceneText, null, cancellationToken);

    public async Task<GeneratedMedia> GenerateAsync(string exactSceneText, string? narrationDirection, CancellationToken cancellationToken = default)
    {
        var elapsed = Stopwatch.StartNew();
        var audio = await SpeakAsync(exactSceneText, narrationDirection, cancellationToken).ConfigureAwait(false);
        if (!CanAlign(audio)) return audio;

        var tokens = SsmlTokenizer.Tokenize(exactSceneText);
        var words = tokens.Count(t => t.IsWord);
        if (words == 0) return audio;

        try
        {
            var first = await AlignAsync(audio, tokens, cancellationToken).ConfigureAwait(false);
            if (first is null) return audio;   // audio quá dài mà không cắt được lát: giữ nguyên, không mốc
            if (first.Json is not null) return WithTimings(first);

            var best = first;
            if (words >= _options.RegenerateMinWords && _options.RegenerateBudgetSeconds > 0
                && elapsed.Elapsed < TimeSpan.FromSeconds(_options.RegenerateBudgetSeconds))
            {
                var second = await TryReadAgainAsync(exactSceneText, narrationDirection, tokens, cancellationToken).ConfigureAwait(false);
                logger.LogWarning(
                    "TTS narration read again after skipped words Words={Words} FirstCoverage={FirstCoverage} SecondCoverage={SecondCoverage}",
                    words, Math.Round(first.Coverage, 2), second is null ? null : Math.Round(second.Coverage, 2));
                if (second?.Json is not null) return WithTimings(second);
                if (second is not null && second.Coverage > first.Coverage) best = second;
            }

            logger.LogWarning(
                "TTS word alignment rejected (coverage below {MinCoverage}); audio kept without timings Words={Words} Coverage={Coverage}",
                _options.MinAlignmentCoverage, words, Math.Round(best.Coverage, 2));
            // Đã nghe xong mà không khớp: báo cho nơi lưu để lúc rảnh không trả tiền nghe lại đúng audio này.
            return WithMetadata(best.Audio, ("wordTimingRejected", "true"),
                ("wordTimingCoverage", best.Coverage.ToString("0.###", CultureInfo.InvariantCulture)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("TTS word alignment failed Error={Error}; audio kept without timings", exception.GetType().Name);
            return audio;
        }
    }

    private sealed record Alignment(GeneratedMedia Audio, string? Json, double Coverage);

    private Task<GeneratedMedia> SpeakAsync(string text, string? direction, CancellationToken cancellationToken) =>
        direction is null ? inner.GenerateAsync(text, cancellationToken) : inner.GenerateAsync(text, direction, cancellationToken);

    private bool CanAlign(GeneratedMedia audio) =>
        _options.AlignWordTimingsWithStt
        && !string.Equals(audio.GetMetadata("hasWordTimings"), "true", StringComparison.OrdinalIgnoreCase)
        && audio.Content.Length > 0 && audio.Content.Length <= _options.MaxChunkedAudioBytes;

    private async Task<Alignment?> AlignAsync(GeneratedMedia audio, IReadOnlyList<TimingMark> tokens, CancellationToken cancellationToken)
    {
        var heard = await RecognizeAsync(audio.Content, cancellationToken).ConfigureAwait(false);
        if (heard is null) return null;
        var (json, coverage) = WordTimingAligner.Align(tokens, heard, _options.MinAlignmentCoverage);
        return new Alignment(audio, json, coverage);
    }

    /// <summary>Đọc lại một lần. Null nếu lần này lỗi, quá giờ hoặc không nghe kiểm được; khi đó bản đầu vẫn dùng được.</summary>
    private async Task<Alignment?> TryReadAgainAsync(
        string text, string? direction, IReadOnlyList<TimingMark> tokens, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(_options.RegenerateBudgetSeconds));
        try
        {
            var audio = await SpeakAsync(text, direction, budget.Token).ConfigureAwait(false);
            return CanAlign(audio) ? await AlignAsync(audio, tokens, budget.Token).ConfigureAwait(false) : null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("TTS narration second reading failed Error={Error}; first audio kept", exception.GetType().Name);
            return null;
        }
    }

    private static GeneratedMedia WithTimings(Alignment alignment) =>
        WithMetadata(alignment.Audio, ("hasWordTimings", "true"), ("wordTimingsJson", alignment.Json!), ("timingSource", "stt"));

    private static GeneratedMedia WithMetadata(GeneratedMedia audio, params (string Key, string Value)[] entries)
    {
        var metadata = new Dictionary<string, string>(audio.Metadata ?? new Dictionary<string, string>());
        foreach (var (key, value) in entries) metadata[key] = value;
        return audio with { Metadata = metadata };
    }

    /// <summary>
    /// Audio ngắn: nghe một lần. Audio dài hơn giới hạn STT đồng bộ: cắt thành lát tại chỗ im lặng, nghe song song
    /// (giới hạn số lát cùng lúc) rồi cộng mốc bắt đầu của lát vào từng chữ. Trả null nếu không cắt được.
    /// </summary>
    private async Task<IReadOnlyList<TimedWord>?> RecognizeAsync(byte[] content, CancellationToken cancellationToken)
    {
        if (content.Length <= _options.MaxAlignedAudioBytes)
            return await RecognizeOneAsync(content, cancellationToken).ConfigureAwait(false);

        var slices = PcmAudioConverter.SplitWavAtQuietPoints(content, _options.AlignChunkSeconds, searchSeconds: 5);
        if (slices is null || slices.Any(s => s.Wav.Length > _options.MaxAlignedAudioBytes))
        {
            logger.LogWarning("TTS word alignment skipped: audio too long and cannot be sliced for STT");
            return null;
        }

        using var gate = new SemaphoreSlim(Math.Max(1, _options.AlignMaxParallelism));
        var tasks = slices.Select(async slice =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var words = await RecognizeOneAsync(slice.Wav, cancellationToken).ConfigureAwait(false);
                return words.Select(w => w with
                {
                    StartSeconds = w.StartSeconds + slice.StartSeconds,
                    EndSeconds = w.EndSeconds + slice.StartSeconds
                }).ToList();
            }
            finally { gate.Release(); }
        }).ToList();

        var perSlice = await Task.WhenAll(tasks).ConfigureAwait(false);
        return perSlice.SelectMany(words => words).ToList();
    }

    private async Task<IReadOnlyList<TimedWord>> RecognizeOneAsync(byte[] wav, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var aligner = scope.ServiceProvider.GetRequiredService<IAudioWordAligner>();
        return await aligner.RecognizeWordsAsync(wav, cancellationToken).ConfigureAwait(false);
    }
}
