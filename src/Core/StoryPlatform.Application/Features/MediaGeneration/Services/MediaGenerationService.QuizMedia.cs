using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

// Giọng đọc của câu đố sau truyện. Tạo ở nền, không chặn việc truyện sẵn sàng; thiếu giọng thì câu đố vẫn làm được.
public sealed partial class MediaGenerationService
{
    /// <summary>
    /// Tạo bù một đoạn audio của câu đố (câu hỏi, đáp án, lời phản hồi), theo thứ tự. Worker gọi lúc rảnh.
    /// Trả true nếu đã làm một đoạn (còn việc thì gọi tiếp ngay). Câu đố do hệ thống đã duyệt nên chỉ đọc lại đúng chữ đó;
    /// bỏ qua gói truyện của phụ huynh vì manifest đã chốt danh sách media.
    /// </summary>
    public async Task<bool> BackfillQuizAudioAsync(CancellationToken ct = default)
    {
        var item = QuizAudioBackfillCandidates(
                _unitOfWork.Repository<QuizItem>().Query(), _unitOfWork.Repository<StoryVersion>().Query(),
                _unitOfWork.Repository<Story>().Query(), _unitOfWork.Repository<MediaAsset>().Query(),
                _assetMaxAttempts, _clock.GetUtcNow().UtcDateTime - InstructionBackfillStale)
            .FirstOrDefault();
        if (item is null) return false;
        var storyId = _unitOfWork.Repository<StoryVersion>().Query()
            .Where(x => x.Id == item.StoryVersionId).Select(x => x.StoryId).First();

        var claimed = await ClaimQuizAudioAsync(item, storyId, ct);
        if (claimed is null) return false;
        var (asset, part) = claimed.Value;
        using var usage = BeginMediaUsage(storyId, null);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Audio.ProviderTimeoutSeconds, 1, 600)));
            var audio = await GenerateAfterReadingSpeechAsync(part.Text, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            var gate = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(part.Text));
            if (!gate.IsPass) throw new InvalidOperationException(gate.Reason ?? "AUDIO_QUALITY_GATE_FAILED");

            var path = $"{storyId}/versions/{item.StoryVersionId}/quiz-{item.Id}-{part.Key.Replace(':', '-')}-asset-{asset.Id}-{Guid.NewGuid():N}-a{asset.AttemptCount}{audio.SuggestedExtension}";
            await using (var content = audio.OpenReadStream())
                asset.Url = await _mediaStorage.UploadAsync(path, content, audio.MimeType, ct);
            asset.MimeType = audio.MimeType;
            // Bé nhìn chữ theo giọng đọc nên mọi đoạn của câu đố đều lấy mốc từng chữ nếu nhà cung cấp có.
            asset.WordTimings = audio.GetMetadata("wordTimingsJson");
            asset.Provider = audio.GetMetadata("provider") ?? "GoogleCloud";
            asset.Model = audio.GetMetadata("model") ?? "unknown";
            asset.Status = MediaStatus.Ready;
            asset.ValidationStatus = ValidationStatus.Passed;
            asset.LastValidationReason = null;
            asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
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
            _logger.LogWarning(exception, "Quiz audio failed Story={StoryId} QuizItem={QuizItemId} Part={PartKey} Asset={AssetId} Attempt={Attempt}",
                storyId, item.Id, part.Key, asset.Id, asset.AttemptCount);
        }
        await SaveInstructionAssetAsync(asset, ct);
        return true;
    }

    // Phần sau truyện (bài học, câu đố, gợi ý) đọc ấm áp như lời kể; nhà cung cấp không nhận chỉ dẫn thì đọc thường.
    private Task<GeneratedMedia> GenerateAfterReadingSpeechAsync(string text, CancellationToken ct) =>
        _ttsProvider.GenerateAsync(text, _ttsProvider.SupportsNarrationDirection ? NarrationDirection.Base : null, ct);

    /// <summary>
    /// Câu đố cần tạo bù audio, theo Id tăng dần: câu của truyện thư viện đang dùng mà đoạn cuối (notMatched) chưa xong.
    /// Các đoạn được tạo đúng thứ tự nên đoạn cuối xong nghĩa là cả câu xong. Public để test dịch được sang SQL.
    /// </summary>
    public static IQueryable<QuizItem> QuizAudioBackfillCandidates(IQueryable<QuizItem> items, IQueryable<StoryVersion> versions,
        IQueryable<Story> stories, IQueryable<MediaAsset> assets, int maxAttempts, DateTime staleBefore) =>
        items
            .Where(item => !item.IsDeleted && item.ParentStoryPackageId == null
                && versions.Any(version => version.Id == item.StoryVersionId && version.IsCurrent && !version.IsDeleted
                    && stories.Any(story => story.Id == version.StoryId && !story.IsDeleted && story.Status == StoryStatus.Ready))
                && !assets.Any(a => a.QuizItemId == item.Id && a.Type == MediaType.QuizAudio
                    && a.ParentStoryPackageId == null && a.AudioPartKey == QuizAudioParts.NotMatched && a.IsCurrent && !a.IsDeleted
                    && (item.UpdatedAt == null || a.CreatedAt >= item.UpdatedAt)
                    && (a.Status == MediaStatus.Ready || a.Status == MediaStatus.ManualReview || a.AttemptCount >= maxAttempts
                        || (a.Status == MediaStatus.Processing && (a.UpdatedAt ?? a.CreatedAt) > staleBefore))))
            .OrderBy(item => item.Id);

    // Giữ khoá truyện khi nhận việc để hai worker không cùng tạo một đoạn. Audio cũ hơn lần sửa cuối của câu đố bị bỏ.
    private async Task<(MediaAsset Asset, QuizAudioPart Part)?> ClaimQuizAudioAsync(QuizItem item, int storyId, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var now = _clock.GetUtcNow().UtcDateTime;
            var current = (await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
                    x.QuizItemId == item.Id && x.ParentStoryPackageId == null && x.Type == MediaType.QuizAudio &&
                    x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
                .OrderByDescending(x => x.Id).ToList();
            foreach (var stale in current.Where(x => !QuizAudioParts.IsFresh(x, item)))
            {
                stale.IsCurrent = false;
                stale.UpdatedAt = now;
                _unitOfWork.Repository<MediaAsset>().Update(stale);
            }

            foreach (var part in QuizAudioParts.For(item))
            {
                var existing = current.FirstOrDefault(x => x.AudioPartKey == part.Key && QuizAudioParts.IsFresh(x, item));
                var settled = existing is not null && (existing.Status is MediaStatus.Ready or MediaStatus.ManualReview ||
                    existing.AttemptCount >= _assetMaxAttempts ||
                    (existing.Status == MediaStatus.Processing && (existing.UpdatedAt ?? existing.CreatedAt) > now - InstructionBackfillStale));
                if (settled) continue;

                var asset = existing ?? new MediaAsset
                {
                    StoryVersionId = item.StoryVersionId,
                    RequestedPackageRevision = (await FreshAsync<StoryVersion>(item.StoryVersionId, ct))!.MediaState.MediaPackageRevision,
                    QuizItemId = item.Id,
                    AudioPartKey = part.Key,
                    Type = MediaType.QuizAudio
                };
                asset.Status = MediaStatus.Processing;
                asset.ValidationStatus = ValidationStatus.Pending;
                asset.AttemptCount++;
                asset.UpdatedAt = now;
                if (existing is null) await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, ct);
                else _unitOfWork.Repository<MediaAsset>().Update(asset);
                await _unitOfWork.SaveChangesAsync(ct);
                await _unitOfWork.CommitTransactionAsync(ct);
                return (asset, part);
            }

            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            return null;
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }
}
