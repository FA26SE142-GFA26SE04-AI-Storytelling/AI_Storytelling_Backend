using System.Collections.Concurrent;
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
    /// Gọi nhà cung cấp và tải tệp lên song song, mỗi loại tối đa <c>window</c> câu. Kiểm tra và ghi DB vẫn lần lượt từng câu
    /// vì cả lượt dùng chung một DbContext: câu nào cũng giữ <c>_database</c>, chỉ nhả ra trong lúc tải tệp.
    /// </summary>
    private sealed class AudioPrefetch(
        IReadOnlyList<(string Key, Func<CancellationToken, Task<PrefetchedAudio>> Generate)> clips, int window,
        CancellationToken ct, ILogger logger, int jobId) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private readonly Dictionary<string, int> _positions = clips.Select((clip, index) => (clip.Key, index))
            .ToDictionary(x => x.Key, x => x.index, StringComparer.Ordinal);
        private readonly Dictionary<string, Task<PrefetchedAudio>> _active = new(StringComparer.Ordinal);
        // Câu đã đọc xong và đang được xử lý. Các câu chạy trên nhiều luồng nên không đọc thẳng _active, vốn chỉ RunAsync được sửa.
        private readonly ConcurrentDictionary<string, Task<PrefetchedAudio>> _ready = new(StringComparer.Ordinal);
        private readonly long _queued = Stopwatch.GetTimestamp();
        private readonly SemaphoreSlim _database = new(1, 1);
        private ExceptionDispatchInfo? _fatal;
        private int _next;
        private bool _scheduled;

        /// <summary>Số tệp có thể được tải lên cùng lúc.</summary>
        public int ParallelUploads => _scheduled ? window : 1;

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

        private void Fill(int consuming)
        {
            while (_active.Count - consuming < window && _next < clips.Count)
            {
                _stop.Token.ThrowIfCancellationRequested();
                var (key, generate) = clips[_next++];
                _active.Add(key, GenerateAsync(key, generate));
            }
        }

        private async Task ConsumeAsync(Func<Task> consume)
        {
            await _database.WaitAsync(_stop.Token);
            try
            {
                // Một câu đã hỏng hẳn thì câu còn đợi lượt không bắt đầu nữa, để không mất lượt thử.
                if (_fatal is null) await consume();
            }
            catch (Exception ex) when (!IsRetryable(ex))
            {
                _fatal ??= ExceptionDispatchInfo.Capture(ex);
                throw;
            }
            finally { _database.Release(); }
        }

        private bool IsRetryable(Exception ex) => !_stop.IsCancellationRequested && !IsStale(ex) && !IsTerminalBranchFailure(ex)
            && ex is TimeoutException or OperationCanceledException or TransientMediaGenerationException;

        /// <summary>Nhường DB cho câu khác trong lúc chạy <paramref name="action"/>. Việc bên trong không được đụng tới DB.</summary>
        public async Task<T> WithoutDatabaseAsync<T>(Func<Task<T>> action)
        {
            if (!_scheduled) return await action();
            _database.Release();
            try { return await action(); }
            // Luôn lấy lại, kể cả khi bị hủy, vì bước sau còn ghi DB và ConsumeAsync sẽ nhả thêm một lần.
            finally { await _database.WaitAsync(CancellationToken.None); }
        }

        public async Task RunAsync(Dictionary<string, Func<Task>> work)
        {
            _scheduled = true;
            ExceptionDispatchInfo? failure = null;
            var consecutiveFailures = 0;
            var consuming = new Dictionary<string, Task>(StringComparer.Ordinal);
            try
            {
                Fill(0);
                while (_active.Count != 0)
                {
                    if (_fatal is null)
                        foreach (var key in _active.Where(x => x.Value.IsCompleted && !consuming.ContainsKey(x.Key))
                                     .Select(x => x.Key).Take(window - consuming.Count).ToArray())
                        {
                            work.Remove(key, out var consume);
                            _ready[key] = _active[key];
                            // The consumer records the attempt and validates the current revision before accepting the result.
                            consuming.Add(key, ConsumeAsync(consume!));
                        }
                    else if (consuming.Count == 0) break;
                    // A clip that is ready no longer uses a provider slot. After a failed one, call nobody until its backoff is known.
                    if (_fatal is null && !_active.Values.Any(x => x.IsFaulted || x.IsCanceled))
                        Fill(consuming.Keys.Count(key => _active[key].IsCompletedSuccessfully));

                    var waiting = consuming.Values.ToList();
                    if (_fatal is null && consuming.Count < window)
                        waiting.AddRange(_active.Where(x => !consuming.ContainsKey(x.Key)).Select(x => x.Value));
                    await Task.WhenAny(waiting).WaitAsync(_stop.Token);
                    _stop.Token.ThrowIfCancellationRequested();

                    foreach (var (key, task) in consuming.Where(x => x.Value.IsCompleted).ToArray())
                    {
                        try
                        {
                            await task;
                            consecutiveFailures = 0;
                        }
                        catch (Exception ex) when (IsRetryable(ex))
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
                        catch
                        {
                            // Kept in _fatal. Nothing new may start, but uploads already running still own the shared DbContext.
                        }
                        finally
                        {
                            consuming.Remove(key);
                            _ready.TryRemove(key, out _);
                            _active.Remove(key, out var generation);
                            _ = generation!.Exception;
                        }
                    }
                }
            }
            finally
            {
                // The caller uses the same DbContext next, so no clip may outlive this method.
                try { await Task.WhenAll(consuming.Values); } catch { }
            }
            _fatal?.Throw();
            failure?.Throw();
            // Resolve previews and cache hits after their dependencies have passed validation.
            foreach (var consume in work.Values) await ConsumeAsync(consume);
        }

        /// <summary>Kết quả của câu này, hoặc null nếu câu không nằm trong kế hoạch (khi đó gọi TTS như thường).</summary>
        public Task<PrefetchedAudio>? Take(string key)
        {
            if (!_positions.Remove(key, out var position)) return null;
            if (_scheduled) return _ready[key];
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
            _database.Dispose();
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
