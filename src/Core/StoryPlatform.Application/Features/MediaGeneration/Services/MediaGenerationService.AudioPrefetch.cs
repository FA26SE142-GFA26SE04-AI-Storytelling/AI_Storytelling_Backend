using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private sealed record ReusableSpeechAsset(string Url, string MimeType, string Provider, string Model, string? WordTimings);

    // Một processor chỉ phục vụ một lượt worker nên các trường này không bị chia sẻ giữa các tác vụ.
    private AudioPrefetch? _audioPrefetch;
    // Câu xuất hiện nhiều lần trong lượt này (vd. "Bé thử lại nhé.") và audio đã đạt kiểm tra của câu đó. Null là chưa có bản đọc đạt.
    // Cùng chữ, cùng giọng, không kèm chỉ dẫn diễn cảm nên dùng chung bản đọc; mỗi media vẫn có tệp riêng trong kho khi không có fingerprint.
    private Dictionary<string, GeneratedMedia?> _repeatedSpeech = new(StringComparer.Ordinal);
    // Audio đạt kiểm tra có cùng ttsConfigurationFingerprint + speechTextHash (dùng lại URL chéo truyện, 0 TTS, 0 upload).
    private Dictionary<string, ReusableSpeechAsset> _reusableCrossStoryAudio = new(StringComparer.Ordinal);

    private sealed record PrefetchedAudio(GeneratedMedia Audio, (string Direction, string Source)? Narration = null);

    private static bool AudioDeferred(Exception error) => error is TransientMediaGenerationException
        { ErrorCode: "MEDIA_CIRCUIT_OPEN" or "MEDIA_PROVIDER_COOLDOWN" };

    /// <summary>
    /// Chỉ gọi nhà cung cấp song song. Một consumer kiểm tra, upload và ghi DB theo thứ tự hoàn thành.
    /// </summary>
    private sealed class AudioPrefetch(
        IReadOnlyList<(string Key, Func<CancellationToken, Task<PrefetchedAudio>> Generate)> clips, int window,
        CancellationToken ct, ILogger logger, int jobId) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private readonly Dictionary<string, int> _positions = clips.Select((clip, index) => (clip.Key, index))
            .ToDictionary(x => x.Key, x => x.index, StringComparer.Ordinal);
        private readonly Dictionary<string, Task<PrefetchedAudio>> _active = new(StringComparer.Ordinal);
        private readonly long _queued = Stopwatch.GetTimestamp();
        private int _next;
        private bool _scheduled;

        private async Task<PrefetchedAudio> GenerateAsync(string key, Func<CancellationToken, Task<PrefetchedAudio>> generate)
        {
            var start = Stopwatch.GetTimestamp();
            string? code = null;
            try { return await generate(_stop.Token); }
            catch (Exception ex) { code = PublicErrorCode(ex); throw; }
            finally
            {
                logger.LogInformation("Audio clip Job={JobId} Clip={Clip} QueueMs={QueueMs} GenerationMs={GenerationMs} ErrorCode={ErrorCode}",
                    jobId, key, Stopwatch.GetElapsedTime(_queued, start).TotalMilliseconds,
                    Stopwatch.GetElapsedTime(start).TotalMilliseconds, code);
            }
        }

        private void Fill()
        {
            while (_active.Count < window && _next < clips.Count)
            {
                _stop.Token.ThrowIfCancellationRequested();
                var (key, generate) = clips[_next++];
                _active.Add(key, GenerateAsync(key, generate));
            }
        }

        public async Task RunAsync(Dictionary<string, Func<Task>> work)
        {
            _scheduled = true;
            ExceptionDispatchInfo? failure = null;
            var consecutiveFailures = 0;
            Fill();
            while (_active.Count != 0)
            {
                await Task.WhenAny(_active.Values).WaitAsync(_stop.Token);
                _stop.Token.ThrowIfCancellationRequested();
                var (key, task) = _active.First(x => x.Value.IsCompleted);
                var consume = work[key];
                work.Remove(key);
                try
                {
                    // The consumer records the attempt and validates the current revision before accepting the result.
                    await consume();
                    consecutiveFailures = 0;
                }
                catch (Exception ex) when (!_stop.IsCancellationRequested && !IsStale(ex) && !IsTerminalBranchFailure(ex)
                    && ex is TimeoutException or OperationCanceledException or TransientMediaGenerationException)
                {
                    failure ??= ExceptionDispatchInfo.Capture(ex);
                    if (++consecutiveFailures >= window) _next = clips.Count;
                    if (AudioDeferred(ex) || ex is TransientMediaGenerationException { RetryAfter: not null })
                    {
                        // Respect provider-wide backoff. Keep completed siblings, but do not start more calls.
                        if (failure.SourceException is not TransientMediaGenerationException { RetryAfter: { } previous } ||
                            ex is TransientMediaGenerationException { RetryAfter: { } delay } && delay > previous)
                            failure = ExceptionDispatchInfo.Capture(ex);
                        _next = clips.Count;
                    }
                }
                finally
                {
                    _active.Remove(key);
                    _ = task.Exception;
                }
                Fill();
            }
            failure?.Throw();
            // Resolve previews and cache hits after their dependencies have passed validation.
            foreach (var consume in work.Values) await consume();
        }

        /// <summary>Kết quả của câu này, hoặc null nếu câu không nằm trong kế hoạch (khi đó gọi TTS như thường).</summary>
        public Task<PrefetchedAudio>? Take(string key)
        {
            if (!_positions.Remove(key, out var position)) return null;
            if (_scheduled) return _active[key];
            // Package selection callers consume the plan in order and can skip cached clips.
            while (_next < Math.Min(clips.Count, position + window))
            {
                var clip = clips[_next++];
                _active.Add(clip.Key, GenerateAsync(clip.Key, clip.Generate));
            }
            return _active[key];
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            // Câu gọi trước nhưng không dùng tới: chờ hủy xong và bỏ qua lỗi của nó.
            try { await Task.WhenAll(_active.Values); } catch { }
            _stop.Dispose();
        }
    }

    private static string SegmentClipKey(int segmentId) => $"segment:{segmentId}";
    private static string VocabularyClipKey(int wordId) => $"vocabulary:{wordId}";
    private static string ListeningClipKey(int interactionId, ListeningAudioPart part) =>
        $"listening:{interactionId}:{part.OptionId}:{part.PartKey}";

    private async Task<AudioPrefetch?> PlanAudioPrefetchAsync(StoryGenerationJob job, int versionId,
        IReadOnlyList<(StoryScene Scene, StorySegment Segment)> segments, IReadOnlyList<StoryVocabulary> vocabulary,
        CancellationToken ct, bool includeListening = true)
    {
        _repeatedSpeech = new(StringComparer.Ordinal);
        _reusableCrossStoryAudio = new(StringComparer.Ordinal);
        var packageId = _parentMediaScope == null ? null : (int?)_parentMediaScope.Id;
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.StoryVersionId == versionId &&
            x.ParentStoryPackageId == packageId && !x.IsDeleted &&
            (x.Type == MediaType.TtsAudio || x.Type == MediaType.VocabularyAudio || x.Type == MediaType.ListeningAudio) &&
            (x.IsCurrent || x.ReplacesMediaAssetId != null && x.ReplacementResolvedAt == null), cancellationToken: ct);
        bool NeedsAudio(MediaAsset? asset) => asset is null ||
            asset.Status is not (MediaStatus.Ready or MediaStatus.ManualReview) && asset.AttemptCount < _assetMaxAttempts;

        var neededWords = vocabulary
            .Where(word => NeedsAudio(assets.FirstOrDefault(x => x.Type == MediaType.VocabularyAudio && x.StoryVocabularyId == word.Id && x.IsCurrent)))
            .ToArray();

        var neededListening = new List<(ListeningInteraction Interaction, ListeningAudioPart Part, bool NeedsWordTimings)>();
        if (includeListening)
        {
            var interactions = await LoadListeningInteractionsAsync(versionId, ct);
            if (interactions.Count > 0)
            {
                var options = await LoadListeningOptionsAsync(interactions, ct);
                foreach (var interaction in interactions.OrderBy(x => x.AnchorOffset))
                    foreach (var part in ListeningAudioParts.For(interaction, options))
                        if (NeedsAudio(assets.Where(x => x.Type == MediaType.ListeningAudio && x.ListeningInteractionId == interaction.Id &&
                                x.ListeningInteractionOptionId == part.OptionId && x.AudioPartKey == part.PartKey)
                                .OrderByDescending(x => x.Id).FirstOrDefault()))
                            neededListening.Add((interaction, part, ListeningAudioParts.NeedsWordTimings(interaction.Type, part.OptionId, part.PartKey)));
            }
        }

        await LoadCrossStoryAudioAsync(
            neededWords.Select(x => x.Term).Concat(neededListening.Select(x => x.Part.Text)),
            ct);

        var clips = new List<(string, Func<CancellationToken, Task<PrefetchedAudio>>)>();
        var planned = new HashSet<string>(StringComparer.Ordinal);
        // Chỉ bản đầu của câu lặp được gọi trước. Kế hoạch cùng thứ tự với vòng lặp chính nên tới bản sau thì bản đầu đã xử lý xong.
        void AddPlain(string key, string text)
        {
            if (planned.Add(text)) clips.Add((key, async token => new(await GenerateSpeechAsync(text, null, token))));
            else _repeatedSpeech[text] = null;
        }
        var directed = NarrationModeSelection.Read(job) == NarrationModeSelection.Directed &&
            _options.EnableNarrationPreview && _ttsProvider.SupportsNarrationDirection;
        foreach (var (scene, segment) in segments)
        {
            // Cùng thứ tự chọn với GetOrCreateSegmentAudioAssetAsync: bản thay thế đang chờ được làm trước bản hiện tại.
            var current = assets.FirstOrDefault(x => x.StorySegmentId == segment.Id && x.IsCurrent);
            var target = current is null ? null
                : assets.FirstOrDefault(x => x.ReplacesMediaAssetId == current.Id && !x.IsCurrent) ?? current;
            // Bản nghe thử có kiểm tra riêng trước khi gọi TTS nên không gọi trước.
            if (!NeedsAudio(target) || NarrationPreviewFingerprint(target) is not null) continue;
            var useDirection = directed && HasValidOffsets(scene, segment);
            if (!useDirection) { AddPlain(SegmentClipKey(segment.Id), segment.TextContent); continue; }
            var isFirst = segments.Min(x => x.Scene.SceneIndex) == scene.SceneIndex;
            var isLast = segments.Max(x => x.Scene.SceneIndex) == scene.SceneIndex;
            clips.Add((SegmentClipKey(segment.Id), async token =>
            {
                var narration = await NarrationDirectionForAsync(scene, segment, isFirst, isLast, token);
                return new PrefetchedAudio(await GenerateSpeechAsync(segment.TextContent, narration.Direction, token), narration);
            }));
        }
        foreach (var word in neededWords)
        {
            if (TryGetCrossStoryAudio(word.Term, needsWordTimings: false, out _)) continue;
            AddPlain(VocabularyClipKey(word.Id), word.Term);
        }
        foreach (var (interaction, part, needsWordTimings) in neededListening)
        {
            if (TryGetCrossStoryAudio(part.Text, needsWordTimings, out _)) continue;
            AddPlain(ListeningClipKey(interaction.Id, part), part.Text);
        }
        var window = Math.Clamp(_options.AudioClipConcurrencyPerStory, 1, 8);
        return window == 1 || clips.Count < 2 ? null : new AudioPrefetch(clips, window, ct, _logger, job.Id);
    }

    private static string SpeechTextHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((text ?? string.Empty).Trim().Normalize(NormalizationForm.FormC))))
            .ToLowerInvariant();

    private static string? BuildSpeechValidationMetadata(string text, string? fingerprint) =>
        string.IsNullOrWhiteSpace(fingerprint)
            ? null
            : JsonSerializer.Serialize(new { ttsConfigurationFingerprint = fingerprint, speechTextHash = SpeechTextHash(text) });

    private bool TryGetCrossStoryAudio(string text, bool needsWordTimings, out ReusableSpeechAsset cached)
    {
        cached = null!;
        if (string.IsNullOrWhiteSpace(_ttsProvider.ConfigurationFingerprint) || string.IsNullOrWhiteSpace(text))
            return false;
        if (!_reusableCrossStoryAudio.TryGetValue(SpeechTextHash(text), out var found))
            return false;
        if (needsWordTimings && string.IsNullOrWhiteSpace(found.WordTimings))
            return false;
        cached = found;
        return true;
    }

    private void RememberUploadedSpeechAsset(string text, MediaAsset asset)
    {
        if (string.IsNullOrWhiteSpace(_ttsProvider.ConfigurationFingerprint) || string.IsNullOrWhiteSpace(text))
            return;
        if (string.IsNullOrWhiteSpace(asset.Url) || asset.Url.Length > 500 || asset.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return;
        var hash = SpeechTextHash(text);
        if (_reusableCrossStoryAudio.TryGetValue(hash, out var existing) && !string.IsNullOrWhiteSpace(existing.WordTimings))
            return;
        _reusableCrossStoryAudio[hash] = new ReusableSpeechAsset(
            asset.Url,
            asset.MimeType ?? "audio/mpeg",
            asset.Provider ?? "GoogleCloud",
            asset.Model ?? "unknown",
            asset.WordTimings);
    }

    private async Task LoadCrossStoryAudioAsync(IEnumerable<string> texts, CancellationToken ct)
    {
        var fingerprint = _ttsProvider.ConfigurationFingerprint;
        if (string.IsNullOrWhiteSpace(fingerprint)) return;

        var neededHashes = texts.Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(SpeechTextHash)
            .ToHashSet(StringComparer.Ordinal);
        if (neededHashes.Count == 0) return;

        var candidates = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            (x.Type == MediaType.VocabularyAudio || x.Type == MediaType.ListeningAudio) &&
            x.Status == MediaStatus.Ready &&
            x.ValidationStatus == ValidationStatus.Passed &&
            x.IsCurrent && !x.IsDeleted &&
            x.Url != null &&
            x.ValidationResultJson != null &&
            x.ValidationResultJson.Contains(fingerprint), cancellationToken: ct);

        foreach (var candidate in candidates.OrderByDescending(x => !string.IsNullOrWhiteSpace(x.WordTimings))
                     .ThenByDescending(x => x.CompletedAt ?? x.CreatedAt).ThenByDescending(x => x.Id))
        {
            if (string.IsNullOrWhiteSpace(candidate.Url) || candidate.Url.Length > 500 ||
                candidate.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var doc = JsonDocument.Parse(candidate.ValidationResultJson!);
                var root = doc.RootElement;
                if (!root.TryGetProperty("ttsConfigurationFingerprint", out var fpEl) || fpEl.GetString() != fingerprint)
                    continue;
                if (!root.TryGetProperty("speechTextHash", out var hashEl))
                    continue;
                var hash = hashEl.GetString();
                if (string.IsNullOrEmpty(hash) || !neededHashes.Contains(hash))
                    continue;
                _reusableCrossStoryAudio.TryAdd(hash, new ReusableSpeechAsset(
                    candidate.Url,
                    candidate.MimeType ?? "audio/mpeg",
                    candidate.Provider ?? "GoogleCloud",
                    candidate.Model ?? "unknown",
                    candidate.WordTimings));
            }
            catch (JsonException) { }
        }
    }

    /// <summary>Một câu từ bản đọc giống hệt đã đạt, từ kết quả gọi trước, hoặc gọi TTS ngay nếu không có.</summary>
    private async Task<GeneratedMedia> TakeSpeechAsync(string clipKey, string text, CancellationToken ct) =>
        _repeatedSpeech.GetValueOrDefault(text) is { } spoken ? spoken
            : _audioPrefetch?.Take(clipKey) is { } prefetched
                ? (await prefetched.WaitAsync(ct)).Audio
                : await GenerateSpeechAsync(text, null, ct);

    // Gọi sau khi audio đạt kiểm tra, để một bản đọc hỏng không bị dùng lại.
    private void RememberSpeech(string text, GeneratedMedia audio)
    {
        if (_repeatedSpeech.ContainsKey(text)) _repeatedSpeech[text] = audio;
    }

    // Ngân sách thời gian tính riêng cho từng lời gọi TTS.
    private async Task<GeneratedMedia> GenerateSpeechAsync(string text, string? direction, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Audio.ProviderTimeoutSeconds, 1, 600)));
        var audio = await (direction is null
            ? _ttsProvider.GenerateAsync(text, timeout.Token)
            : _ttsProvider.GenerateAsync(text, direction, timeout.Token));
        timeout.Token.ThrowIfCancellationRequested();
        return audio;
    }

    private static bool HasValidOffsets(StoryScene scene, StorySegment segment) =>
        segment.StartOffset >= 0 && segment.EndOffset > segment.StartOffset && segment.EndOffset <= scene.SceneText.Length &&
        scene.SceneText.AsSpan(segment.StartOffset, segment.EndOffset - segment.StartOffset).SequenceEqual(segment.TextContent.AsSpan());
}
