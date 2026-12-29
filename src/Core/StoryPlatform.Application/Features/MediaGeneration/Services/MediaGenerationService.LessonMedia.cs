using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>Giọng đọc lời nhắn cho bé. Khoá gồm dấu vân tay của chữ để bé không nghe giọng đọc của đoạn chữ khác.</summary>
public static class LessonAudioParts
{
    /// <summary>Câu nói trước bài học để bé biết đây là phần gì; trùng tiêu đề trang bài học ở app của bé.</summary>
    public const string Intro = "Bài học từ truyện.";
    /// <summary>Bản thu có câu mở đầu. Bản cũ (khoá "lesson:") không có câu này nên được thu lại.</summary>
    public const string KeyPrefix = "lesson-intro:";
    private const string OldKeyPrefix = "lesson:";

    public static string KeyFor(string text) => KeyPrefix + Fingerprint(text);

    /// <summary>Đúng những gì máy đọc: câu mở đầu rồi tới chữ đã duyệt.</summary>
    public static string SpokenText(string text) => $"{Intro} {text.Trim()}";

    /// <summary>
    /// Bỏ mốc của câu mở đầu, chỉ giữ mốc của chữ bé nhìn thấy. Số mốc không khớp số chữ thì trả null: vẫn nghe được, chỉ không tô chữ.
    /// </summary>
    public static string? TimingsWithoutIntro(string? timingsJson, string text)
    {
        if (string.IsNullOrWhiteSpace(timingsJson)) return null;
        var timings = JsonSerializer.Deserialize<List<JsonElement>>(timingsJson) ?? [];
        var introWords = SsmlTokenizer.Tokenize(Intro).Count(token => token.IsWord);
        return timings.Count == introWords + SsmlTokenizer.Tokenize(text.Trim()).Count(token => token.IsWord)
            ? JsonSerializer.Serialize(timings.Skip(introWords))
            : null;
    }

    private static string Fingerprint(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Trim())))[..16];

    public static async Task<MediaAsset?> FindAsync(IUnitOfWork unitOfWork, int versionId, string text, CancellationToken ct)
    {
        var key = KeyFor(text);
        // Bản cũ vẫn dùng tạm tới khi thu xong bản mới.
        var oldKey = OldKeyPrefix + Fingerprint(text);
        return (await unitOfWork.Repository<MediaAsset>().FindAsync(
                asset => asset.StoryVersionId == versionId && asset.Type == MediaType.LessonAudio && (asset.AudioPartKey == key || asset.AudioPartKey == oldKey)
                         && asset.ParentStoryPackageId == null && asset.IsCurrent && !asset.IsDeleted
                         && asset.Status == MediaStatus.Ready && asset.ValidationStatus == ValidationStatus.Passed,
                cancellationToken: ct))
            .Where(asset => !string.IsNullOrWhiteSpace(asset.Url)).OrderByDescending(asset => asset.AudioPartKey == key)
            .ThenByDescending(asset => asset.Id).FirstOrDefault();
    }
}

// Giọng đọc lời nhắn cho bé sau truyện. Tạo ở nền, không chặn việc truyện sẵn sàng; thiếu giọng thì app tự đọc bằng giọng máy.
public sealed partial class MediaGenerationService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DraftNarrationLocks = new(StringComparer.Ordinal);
    // Kho media chỉ nhận ảnh và audio nên mốc chữ của bản nghe thử giữ trong bộ nhớ; mất thì căn lại từ audio đã lưu.
    // Giá trị null: đã nghe audio này mà không căn được, không trả tiền nghe lại.
    private static readonly ConcurrentDictionary<string, string?> DraftNarrationTimings = new(StringComparer.Ordinal);
    private const int MaxDraftNarrationTimings = 2_000;
    private static readonly TimeSpan DraftNarrationAlignTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Các phần đọc to của bản thảo: tiêu đề, từng đoạn văn, rồi bài học. Thứ tự và cách tách đoạn phải khớp listeningParts ở web.
    /// </summary>
    public static IReadOnlyList<string> DraftNarrationParts(StoryVersion version) =>
    [
        version.Title.Trim(),
        .. (version.Content ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        (string.IsNullOrWhiteSpace(version.LessonMessage) ? version.Lesson ?? string.Empty : version.LessonMessage).Trim()
    ];

    /// <summary>
    /// Người lớn nghe thử bản thảo lúc duyệt bằng đúng giọng sẽ kể cho bé. Chữ lấy từ phiên bản đang duyệt, không nhận chữ từ client.
    /// Audio lưu theo nội dung nên nghe lại không gọi TTS nữa; không ghi MediaAsset nên bé không bao giờ nhận bản này.
    /// </summary>
    public async Task<DraftNarrationAudio> GetDraftNarrationAsync(
        int userId, int storyId, DraftNarrationRequest request, CancellationToken ct = default)
    {
        await LoadAuthorizedStoryAsync(userId, storyId, ct);
        var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        if (version is null || version.Id != request.StoryVersionId) throw new ConflictException("STALE_STORY_VERSION");
        var parts = DraftNarrationParts(version);
        if (request.PartIndex < 0 || request.PartIndex >= parts.Count || parts[request.PartIndex].Length == 0)
            throw new BadRequestException("Phần truyện này không có nội dung để đọc.");
        var text = parts[request.PartIndex];
        var isLesson = request.PartIndex == parts.Count - 1;

        // Đổi giọng, đổi kiểu đọc hoặc đổi chữ thì ra khoá khác, không nghe nhầm bản cũ.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{_ttsProvider.ConfigurationFingerprint}\n{(isLesson ? "lesson" : "story")}\n{text}"))).ToLowerInvariant();
        var basePath = $"{storyId}/draft-narration/{key}";
        var gate = DraftNarrationLocks.GetOrAdd(basePath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            string path;
            string? timings;
            if (await FindDraftNarrationAsync(basePath, ct) is { } saved)
            {
                path = saved.Path;
                timings = await DraftNarrationTimingsAsync(storyId, basePath, text, saved.Audio, ct);
            }
            else
            {
                var audio = await GenerateDraftNarrationAsync(text, isLesson, ct);
                await using var content = audio.OpenReadStream();
                path = await _mediaStorage.UploadAsync(basePath + audio.SuggestedExtension, content, audio.MimeType, ct);
                timings = audio.GetMetadata("wordTimingsJson");
                if (timings is not null || audio.GetMetadata("wordTimingRejected") == "true") RememberDraftTimings(basePath, timings);
            }
            return new(version.Id, request.PartIndex, await _mediaStorage.GetSignedUrlAsync(path, TimeSpan.FromHours(1), ct), timings);
        }
        finally { gate.Release(); }
    }

    private static void RememberDraftTimings(string basePath, string? timings)
    {
        if (DraftNarrationTimings.Count >= MaxDraftNarrationTimings) DraftNarrationTimings.Clear();
        DraftNarrationTimings[basePath] = timings;
    }

    /// <summary>Mốc chữ của bản nghe thử đã lưu. Chưa nhớ thì nghe lại audio bằng STT để căn; lỗi thì trả null, vẫn nghe được.</summary>
    private async Task<string?> DraftNarrationTimingsAsync(
        int storyId, string basePath, string text, GeneratedMedia audio, CancellationToken ct)
    {
        if (DraftNarrationTimings.TryGetValue(basePath, out var known)) return known;
        if (_audioWordAligner is null || audio.SuggestedExtension != ".wav" || audio.Content.Length > WordTimingBackfillMaxBytes) return null;
        using var usage = BeginMediaUsage(storyId, null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DraftNarrationAlignTimeout);
        try
        {
            var heard = await _audioWordAligner.RecognizeWordsAsync(audio.Content, timeout.Token);
            var timings = WordTimingAligner.BuildWordTimingsJson(SsmlTokenizer.Tokenize(text), heard, WordTimingBackfillMinCoverage);
            RememberDraftTimings(basePath, timings);
            return timings;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Draft narration word alignment failed Error={Error}; audio kept without timings", exception.GetType().Name);
            return null;
        }
    }

    private async Task<(string Path, GeneratedMedia Audio)?> FindDraftNarrationAsync(string basePath, CancellationToken ct)
    {
        foreach (var extension in new[] { ".wav", ".mp3" })
        {
            try
            {
                var audio = await _mediaStorage.ReadAsync(basePath + extension, ct);
                if (audio.Content.Length > 0) return (basePath + extension, audio);
            }
            // Chưa có tệp thì kho báo lỗi: coi như chưa tạo.
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        return null;
    }

    private async Task<GeneratedMedia> GenerateDraftNarrationAsync(string text, bool isLesson, CancellationToken ct)
    {
        GeneratedMedia audio;
        try
        {
            // Lời kể đọc như gói media thường; bài học đọc như giọng sau truyện.
            audio = await GenerateSpeechAsync(text,
                isLesson && _ttsProvider.SupportsNarrationDirection ? NarrationDirection.Base : null, ct);
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new TransientMediaGenerationException("TTS_TIMEOUT", exception);
        }
        var check = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(text));
        if (!check.IsPass)
        {
            _logger.LogWarning("Draft narration rejected by the audio quality gate: {Reason}", check.Reason);
            throw new TransientMediaGenerationException("AUDIO_QUALITY_GATE_FAILED");
        }
        return audio;
    }

    /// <summary>
    /// Tạo bù giọng đọc lời nhắn của một truyện đã duyệt. Worker gọi lúc rảnh. Trả true nếu đã làm một truyện.
    /// Chỉ đọc lại đúng chữ người lớn đã duyệt, không gọi AI viết thêm.
    /// </summary>
    public async Task<bool> BackfillLessonAudioAsync(CancellationToken ct = default)
    {
        var version = LessonAudioBackfillCandidates(
                _unitOfWork.Repository<StoryVersion>().Query(), _unitOfWork.Repository<Story>().Query(),
                _unitOfWork.Repository<MediaAsset>().Query(), _assetMaxAttempts,
                _clock.GetUtcNow().UtcDateTime - InstructionBackfillStale)
            .FirstOrDefault();
        if (version is null) return false;

        var claimed = await ClaimLessonAudioAsync(version.Id, version.StoryId, ct);
        if (claimed is null) return false;
        var (asset, text) = claimed.Value;
        using var usage = BeginMediaUsage(version.StoryId, null);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Audio.ProviderTimeoutSeconds, 1, 600)));
            var spoken = LessonAudioParts.SpokenText(text);
            var audio = await GenerateAfterReadingSpeechAsync(spoken, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            var gate = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(spoken));
            if (!gate.IsPass) throw new InvalidOperationException(gate.Reason ?? "AUDIO_QUALITY_GATE_FAILED");

            var path = $"{version.StoryId}/versions/{version.Id}/lesson-asset-{asset.Id}-{Guid.NewGuid():N}-a{asset.AttemptCount}{audio.SuggestedExtension}";
            await using (var content = audio.OpenReadStream())
                asset.Url = await _mediaStorage.UploadAsync(path, content, audio.MimeType, ct);
            asset.MimeType = audio.MimeType;
            asset.WordTimings = LessonAudioParts.TimingsWithoutIntro(audio.GetMetadata("wordTimingsJson"), text);
            asset.Provider = audio.GetMetadata("provider") ?? "GoogleCloud";
            asset.Model = audio.GetMetadata("model") ?? "unknown";
            asset.Status = MediaStatus.Ready;
            asset.ValidationStatus = ValidationStatus.Passed;
            asset.LastValidationReason = null;
            asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
            // Bản mới dùng được rồi mới thôi dùng bản cũ; tệp cũ không bị xoá.
            foreach (var old in await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
                         x.StoryVersionId == version.Id && x.ParentStoryPackageId == null && x.Type == MediaType.LessonAudio &&
                         x.Id != asset.Id && x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
            {
                old.IsCurrent = false;
                _unitOfWork.Repository<MediaAsset>().Update(old);
            }
        }
        catch (TransientMediaGenerationException exception) when (!ct.IsCancellationRequested)
        {
            // Nhà cung cấp tạm bận hoặc hết hạn mức: trả lượt thử, chờ vòng rảnh sau.
            asset.AttemptCount = Math.Max(0, asset.AttemptCount - 1);
            asset.Status = MediaStatus.Failed;
            asset.LastValidationReason = exception.ErrorCode;
            await SaveInstructionAssetAsync(asset, ct);
            return false;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            asset.Status = MediaStatus.Failed;
            asset.ValidationStatus = ValidationStatus.Failed;
            asset.LastValidationReason = exception.Message.Length > 200 ? exception.Message[..200] : exception.Message;
            _logger.LogWarning(exception, "Lesson audio failed Story={StoryId} Version={VersionId} Asset={AssetId} Attempt={Attempt}",
                version.StoryId, version.Id, asset.Id, asset.AttemptCount);
        }
        await SaveInstructionAssetAsync(asset, ct);
        return true;
    }

    /// <summary>
    /// Phiên bản đang dùng của truyện đã sẵn sàng, có lời nhắn mà giọng đọc chưa xong. Truyện đã sẵn sàng không sửa chữ tại chỗ
    /// (sửa là ra phiên bản mới) nên mỗi phiên bản chỉ cần một audio; bản cũ chưa có câu mở đầu thì không tính. Public để test dịch được sang SQL.
    /// </summary>
    public static IQueryable<StoryVersion> LessonAudioBackfillCandidates(IQueryable<StoryVersion> versions,
        IQueryable<Story> stories, IQueryable<MediaAsset> assets, int maxAttempts, DateTime staleBefore) =>
        versions
            .Where(version => version.IsCurrent && !version.IsDeleted && version.LessonMessage != null && version.LessonMessage != ""
                && stories.Any(story => story.Id == version.StoryId && !story.IsDeleted && story.Status == StoryStatus.Ready)
                && !assets.Any(a => a.StoryVersionId == version.Id && a.Type == MediaType.LessonAudio
                    && a.AudioPartKey != null && a.AudioPartKey.StartsWith(LessonAudioParts.KeyPrefix)
                    && a.ParentStoryPackageId == null && a.IsCurrent && !a.IsDeleted
                    && (a.Status == MediaStatus.Ready || a.Status == MediaStatus.ManualReview || a.AttemptCount >= maxAttempts
                        || (a.Status == MediaStatus.Processing && (a.UpdatedAt ?? a.CreatedAt) > staleBefore))))
            .OrderBy(version => version.Id);

    // Giữ khoá truyện khi nhận việc để hai worker không cùng tạo một giọng đọc.
    private async Task<(MediaAsset Asset, string Text)?> ClaimLessonAudioAsync(int versionId, int storyId, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var now = _clock.GetUtcNow().UtcDateTime;
            var version = await FreshAsync<StoryVersion>(versionId, ct);
            var existing = (await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
                    x.StoryVersionId == versionId && x.ParentStoryPackageId == null && x.Type == MediaType.LessonAudio &&
                    x.AudioPartKey != null && x.AudioPartKey.StartsWith(LessonAudioParts.KeyPrefix) &&
                    x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
                .OrderByDescending(x => x.Id).FirstOrDefault();
            var settled = existing is not null && (existing.Status is MediaStatus.Ready or MediaStatus.ManualReview ||
                existing.AttemptCount >= _assetMaxAttempts ||
                (existing.Status == MediaStatus.Processing && (existing.UpdatedAt ?? existing.CreatedAt) > now - InstructionBackfillStale));
            if (settled || version is null || !version.IsCurrent || string.IsNullOrWhiteSpace(version.LessonMessage))
            {
                await _unitOfWork.CommitTransactionAsync(ct);
                return null;
            }

            var asset = existing ?? new MediaAsset
            {
                StoryVersionId = versionId,
                RequestedPackageRevision = version.MediaState.MediaPackageRevision,
                Type = MediaType.LessonAudio
            };
            asset.AudioPartKey = LessonAudioParts.KeyFor(version.LessonMessage);
            asset.Status = MediaStatus.Processing;
            asset.ValidationStatus = ValidationStatus.Pending;
            asset.AttemptCount++;
            asset.UpdatedAt = now;
            if (existing is null) await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, ct);
            else _unitOfWork.Repository<MediaAsset>().Update(asset);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            return (asset, version.LessonMessage.Trim());
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }
}
