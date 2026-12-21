using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Bọc nhà cung cấp TTS không có mốc từng chữ (Gemini): nghe lại audio bằng STT rồi căn vào văn bản gốc.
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
        var audio = await (narrationDirection is null
            ? inner.GenerateAsync(exactSceneText, cancellationToken)
            : inner.GenerateAsync(exactSceneText, narrationDirection, cancellationToken)).ConfigureAwait(false);
        if (!_options.AlignWordTimingsWithStt
            || string.Equals(audio.GetMetadata("hasWordTimings"), "true", StringComparison.OrdinalIgnoreCase)
            || audio.Content.Length == 0 || audio.Content.Length > _options.MaxChunkedAudioBytes)
            return audio;

        var tokens = SsmlTokenizer.Tokenize(exactSceneText);
        if (!tokens.Any(t => t.IsWord)) return audio;

        try
        {
            var heard = await RecognizeAsync(audio.Content, cancellationToken).ConfigureAwait(false);
            if (heard is null) return audio;   // audio quá dài mà không cắt được lát: giữ nguyên, không mốc
            var json = WordTimingAligner.BuildWordTimingsJson(tokens, heard, _options.MinAlignmentCoverage);
            if (json is null)
            {
                logger.LogWarning("TTS word alignment rejected (coverage below {MinCoverage}); audio kept without timings",
                    _options.MinAlignmentCoverage);
                // Đã nghe xong mà không khớp: báo cho nơi lưu để lúc rảnh không trả tiền nghe lại đúng audio này.
                return audio with
                {
                    Metadata = new Dictionary<string, string>(audio.Metadata ?? new Dictionary<string, string>()) { ["wordTimingRejected"] = "true" }
                };
            }

            var metadata = new Dictionary<string, string>(audio.Metadata ?? new Dictionary<string, string>())
            {
                ["hasWordTimings"] = "true",
                ["wordTimingsJson"] = json,
                ["timingSource"] = "stt"
            };
            return audio with { Metadata = metadata };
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
