using Microsoft.Extensions.Logging;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private async Task EnsureVocabularyAudioAsync(
        int jobId, string claimedToken, int storyId, int versionId, MediaContext mediaContext,
        StoryVocabulary word, CancellationToken cancellationToken, bool required = false)
    {
        var asset = await GetOrCreateVocabularyAudioAssetAsync(versionId, word, cancellationToken);
        if (asset.Status == MediaStatus.Ready && (!required || asset.ValidationStatus == ValidationStatus.Passed && !string.IsNullOrWhiteSpace(asset.Url))) return;
        if (asset.Status == MediaStatus.ManualReview || asset.AttemptCount >= _assetMaxAttempts)
        {
            if (required) throw new InvalidOperationException("VOCABULARY_AUDIO_RETRY_EXHAUSTED");
            return;
        }

        var attempt = asset.AttemptCount;
        try
        {
            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, cancellationToken);
            if (TryGetCrossStoryAudio(word.Term, needsWordTimings: false, out var cached))
            {
                asset.Url = cached.Url;
                asset.MimeType = cached.MimeType;
                asset.Provider = cached.Provider;
                asset.Model = cached.Model;
                asset.ValidationResultJson = BuildSpeechValidationMetadata(word.Term, _ttsProvider.ConfigurationFingerprint);
                asset.Status = MediaStatus.Ready;
                asset.ValidationStatus = ValidationStatus.Passed;
                asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
                await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);
                return;
            }
            await StartAssetAttemptAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);

            var audio = await MeasureMediaStageAsync("VocabularyTtsGeneration", jobId, asset,
                () => TakeSpeechAsync(VocabularyClipKey(word.Id), word.Term, cancellationToken));

            var gateResult = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(word.Term));
            if (!gateResult.IsPass)
            {
                asset.LastValidationReason = gateResult.Reason ?? "AUDIO_QUALITY_GATE_FAILED";
                asset.ValidationStatus = ValidationStatus.Failed;
                throw new InvalidOperationException("AUDIO_QUALITY_GATE_FAILED");
            }
            RememberSpeech(word.Term, audio);

            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, cancellationToken);
            var storagePath = $"{storyId}/versions/{versionId}/v{mediaContext.Revision}/vocab-{word.Id}-asset-{asset.Id}-{Guid.NewGuid():N}-a{attempt + 1}{audio.SuggestedExtension}";
            asset.Url = await UploadGeneratedMediaAsync("VocabularyAudioUpload", jobId, claimedToken, mediaContext.Id, asset,
                storagePath, audio, cancellationToken);
            asset.MimeType = audio.MimeType;
            asset.Provider = audio.GetMetadata("provider") ?? "GoogleCloud";
            asset.Model = audio.GetMetadata("model") ?? "unknown";
            asset.ValidationResultJson = BuildSpeechValidationMetadata(word.Term, _ttsProvider.ConfigurationFingerprint);
            asset.Status = MediaStatus.Ready;
            asset.ValidationStatus = ValidationStatus.Passed;
            asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
            await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);
            RememberUploadedSpeechAsset(word.Term, asset);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && !IsStale(exception))
        {
            await RecordAssetFailureAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken, AudioDeferred(exception));
            _logger.LogWarning(exception,
                "Vocabulary audio failed Story={StoryId} Version={VersionId} Vocabulary={VocabularyId} Asset={AssetId} Attempt={Attempt} Code={Code} Required={Required}",
                storyId, versionId, word.Id, asset.Id, asset.AttemptCount, PublicErrorCode(exception), required);
            if (required) throw;
        }
    }

    private async Task<MediaAsset> GetOrCreateVocabularyAudioAssetAsync(
        int versionId, StoryVocabulary word, CancellationToken cancellationToken)
    {
        var existing = await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(
            x => x.ParentStoryPackageId == (_parentMediaScope == null ? null : (int?)_parentMediaScope.Id) && x.StoryVocabularyId == word.Id && x.Type == MediaType.VocabularyAudio && x.IsCurrent,
            cancellationToken: cancellationToken);
        if (existing is not null) return existing;
        var asset = new MediaAsset
        {
            StoryVersionId = versionId,
            ParentStoryPackageId = _parentMediaScope?.Id,
            RequestedPackageRevision = _parentMediaScope?.Revision ?? (await FreshAsync<StoryVersion>(versionId, cancellationToken))!.MediaState.MediaPackageRevision,
            StoryVocabularyId = word.Id,
            Type = MediaType.VocabularyAudio,
            Status = MediaStatus.Queued,
            ValidationStatus = ValidationStatus.Pending
        };
        await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return asset;
    }
}
