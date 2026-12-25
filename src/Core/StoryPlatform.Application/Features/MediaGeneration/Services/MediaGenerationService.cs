using StoryPlatform.Application.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.ChildProfiles.Safety;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService : IMediaGenerationService, IMediaGenerationJobProcessor
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMediaContextBuilder _contextBuilder;
    private readonly IMediaContextExtractor? _contextExtractor;
    private readonly IProviderMediaContextProjector _contextProjector;
    private readonly IStoryBlockParser _blockParser;
    private readonly ISceneSegmentationProvider _segmenter;
    private readonly ISceneCoverageValidator _coverageValidator;
    private readonly ISceneSpecificationBuilder _specificationBuilder;
    private readonly IIllustrationBeatPlanner _beatPlanner;
    private readonly IImageGenerationProvider _imageProvider;
    private readonly ITtsProvider _ttsProvider;
    private readonly IMediaStorage _mediaStorage;
    private readonly IMediaAlignmentEvaluator _alignmentEvaluator;
    private readonly IPictureObjectLocator? _pictureObjectLocator;
    private readonly IAudioWordAligner? _audioWordAligner;
    private readonly INarrationDirector? _narrationDirector;
    private readonly IMediaSafetyEvaluator _safetyEvaluator;
    private readonly IAudioQualityGate _audioQualityGate;
    private readonly IStorySegmentService _segmentService;
    private readonly IMediaGenerationJobFailureFinalizer _failureFinalizer;
    private readonly IMediaReadinessService _readinessService;
    private readonly ILogger<MediaGenerationService> _logger;
    private readonly IChildProfileAccessGuard? _supervision;
    private readonly TimeSpan _jobLease;
    private readonly int _assetMaxAttempts;
    private readonly MediaGenerationOptions _options;
    private readonly TimeProvider _clock;
    private readonly StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService _aiActivity;

    private readonly IPlanSettingsProvider? _planSettings;
    private readonly StoryPlatform.Application.Features.SystemSettings.Interfaces.ISystemSettingsProvider _settings;
    private readonly StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService? _tokenQuota;

    public MediaGenerationService(
        IUnitOfWork unitOfWork,
        IMediaContextBuilder contextBuilder,
        IStoryBlockParser blockParser,
        ISceneSegmentationProvider segmenter,
        ISceneCoverageValidator coverageValidator,
        ISceneSpecificationBuilder specificationBuilder,
        IIllustrationBeatPlanner beatPlanner,
        IImageGenerationProvider imageProvider,
        ITtsProvider ttsProvider,
        IMediaStorage mediaStorage,
        IMediaAlignmentEvaluator alignmentEvaluator,
        IMediaSafetyEvaluator safetyEvaluator,
        IAudioQualityGate audioQualityGate,
        IStorySegmentService segmentService,
        IMediaGenerationJobFailureFinalizer failureFinalizer,
        IMediaReadinessService readinessService,
        MediaGenerationOptions options,
        ILogger<MediaGenerationService> logger, IChildProfileAccessGuard? supervision = null, TimeProvider? clock = null,
        IMediaUploadValidator? uploadValidator = null, IProviderMediaContextProjector? contextProjector = null,
        IPlanSettingsProvider? planSettings = null,
        StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService? tokenQuota = null,
        StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService? aiActivity = null,
        IPictureObjectLocator? pictureObjectLocator = null, IAudioWordAligner? audioWordAligner = null,
        INarrationDirector? narrationDirector = null,
        IMediaContextExtractor? contextExtractor = null,
        StoryPlatform.Application.Features.SystemSettings.Interfaces.ISystemSettingsProvider? settings = null)
    {
        _contextExtractor = contextExtractor;
        _audioWordAligner = audioWordAligner;
        _narrationDirector = narrationDirector;
        _planSettings = planSettings;
        _settings = settings ?? new StoryPlatform.Application.Features.SystemSettings.Services.SystemSettingsProvider(unitOfWork);
        _tokenQuota = tokenQuota;
        _unitOfWork = unitOfWork;
        _options = options;
        _clock = clock ?? TimeProvider.System;
        _supervision = supervision;
        _contextBuilder = contextBuilder;
        _contextProjector = contextProjector ?? new ProviderMediaContextProjector();
        _blockParser = blockParser;
        _segmenter = segmenter;
        _coverageValidator = coverageValidator;
        _specificationBuilder = specificationBuilder;
        _beatPlanner = beatPlanner;
        _imageProvider = imageProvider;
        _ttsProvider = ttsProvider;
        _mediaStorage = mediaStorage;
        _alignmentEvaluator = alignmentEvaluator;
        _pictureObjectLocator = pictureObjectLocator;
        _safetyEvaluator = safetyEvaluator;
        _audioQualityGate = audioQualityGate;
        _segmentService = segmentService;
        _failureFinalizer = failureFinalizer;
        _readinessService = readinessService;
        _logger = logger;
        _uploadValidator = uploadValidator;
        _aiActivity = aiActivity ?? new StoryPlatform.Application.Features.AiActivity.Services.AccountAiActivityService(unitOfWork, _clock);
        // An image attempt spends one provider budget on generation and a separate one on its checks.
        _jobLease = TimeSpan.FromSeconds(Math.Max(Math.Clamp(options.JobLeaseMinutes, 1, 30) * 60,
            Math.Max(Math.Clamp(options.Images.ProviderTimeoutSeconds, 1, 600) * 2,
                Math.Clamp(options.Audio.ProviderTimeoutSeconds, 1, 600)) + 180));
        _assetMaxAttempts = Math.Clamp(options.AssetMaxAttempts, 1, 5);
    }

    public async Task<MediaGenerationProgress> GetProgressAsync(
        int userId, int storyId, CancellationToken cancellationToken = default)
    {
        var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
        var currentVersion = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: cancellationToken);
        var job = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
                x => x.StoryId == storyId && x.Operation == GenerationJobOperation.GenerateMediaPackage &&
                     currentVersion != null && x.StoryVersionId == currentVersion.Id,
                cancellationToken: cancellationToken))
            .OrderByDescending(x => x.Id).FirstOrDefault();
        if (job?.StoryVersionId is not int versionId)
            return new MediaGenerationProgress(storyId, null, story.Status.ToString(), "NotStarted", 0, 0, 0, false, null);
        var readiness = await _readinessService.CheckAsync(versionId, expectedSceneCount: null, cancellationToken);
        var version = await FreshAsync<StoryVersion>(versionId, cancellationToken)
                      ?? throw new NotFoundException("StoryVersion", versionId);
        var confirmed = MediaPackageConfirmation.IsConfirmed(version);
        var regeneration = await StoryRegenerationLimits.GetUsageAsync(_unitOfWork, _planSettings, storyId, cancellationToken);
        var listeningIssues = await GetListeningMediaIssuesAsync(job, version.MediaState.MediaPackageRevision, cancellationToken);
        var missingListeningAges = MissingListeningAges(readiness);
        var recoveringListening = job.Status == GenerationJobStatus.Failed && missingListeningAges.Count > 0
            && await ListeningMediaRecovery.HasActiveJobAsync(_unitOfWork, storyId, versionId, cancellationToken);
        var errorCode = recoveringListening ? null :
            ListeningMediaRecovery.IsWaiting(job) ? ListeningMediaRecovery.IncompleteCode : job.ErrorCode;
        return new MediaGenerationProgress(
            storyId, versionId, story.Status.ToString(),
            recoveringListening ? nameof(GenerationJobStatus.Pending) : job.Status.ToString(), readiness.SceneCount,
            readiness.ReadyIllustrations, readiness.ReadyAudio,
            story.Status == StoryStatus.Ready && readiness.IsReady && confirmed, errorCode, readiness.RequiredIllustrations,
            readiness.MissingIllustrationBeatIds, readiness.MissingAudioSegmentIds,
            readiness.ManualReviewAssetIds, readiness.ScenesWithoutValidBeats)
        {
            PackageRevision = version.MediaState.MediaPackageRevision,
            ImageRegeneration = RegenerationCounterDto.From(regeneration.Images),
            AudioRegeneration = RegenerationCounterDto.From(regeneration.Audio),
            MediaMode = CreatorMediaSelection.Mode(job),
            NarrationMode = NarrationModeSelection.Read(job),
            IsAwaitingSelection = await HasUnselectedCreatorMediaAsync(job, cancellationToken),
            StorytellingAvailable = _options.EnableStorytellingAudio
                && story.Status is StoryStatus.MediaReview or StoryStatus.Ready
                && readiness.SceneCount > 0,
            IsGenerated = readiness.IsReady,
            IsAwaitingConfirmation = story.Status == StoryStatus.MediaReview && readiness.IsReady && !confirmed,
            IsConfirmed = readiness.IsReady && confirmed,
            ConfirmedByUserId = version.MediaState.MediaConfirmedByUserId,
            ConfirmedAt = version.MediaState.MediaConfirmedAt,
            Issues = readiness.IsReady ? [] : await GetMediaIssuesAsync(job, version.MediaState.MediaPackageRevision, cancellationToken),
            ListeningIssues = listeningIssues,
            Listening = await GetListeningProgressAsync(versionId, cancellationToken),
            MissingListeningAges = missingListeningAges,
            FailureMessage = listeningIssues.FirstOrDefault()?.Message,
            Images = await BranchProgressAsync(job, MediaType.Illustration, readiness.RequiredIllustrations, readiness.ReadyIllustrations, cancellationToken),
            Audio = await BranchProgressAsync(job, MediaType.TtsAudio, readiness.ReadyAudio + readiness.MissingAudioSegmentIds.Count, readiness.ReadyAudio, cancellationToken)
        };
    }

    // Readiness ghi tuổi thiếu bộ tương tác dạng "age:{tuổi}:listening-set".
    private static IReadOnlyList<int> MissingListeningAges(MediaReadinessResult readiness) =>
        readiness.MissingListeningMedia
            .Select(x => x.Split(':'))
            .Where(x => x is ["age", _, "listening-set"])
            .Select(x => int.TryParse(x[1], out var age) ? age : 0)
            .Where(age => age > 0)
            .ToArray();

    public async Task<StoryMediaPackage> GetPackageAsync(int userId, int storyId,
        CancellationToken cancellationToken = default)
    {
        var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
        return await BuildPackageAsync(story, storyId, cancellationToken);
    }

    /// <summary>
    /// Đọc gói media của truyện Creator đã công khai cho mọi vai trò đăng nhập (thư viện chung).
    /// Chỉ đọc: không trả thông tin quy trình tạo của Creator.
    /// </summary>
    public async Task<StoryMediaPackage> GetPublishedCreatorPackageAsync(int storyId,
        CancellationToken cancellationToken = default)
    {
        var story = await FreshAsync<Story>(storyId, cancellationToken);
        if (story is null || story.IsDeleted || story.Scope != StoryScope.Creator || !story.IsPublished
            || story.Status != StoryStatus.Ready || story.ArchivedAt != null)
            throw new NotFoundException("Story", storyId);
        var package = await BuildPackageAsync(story, storyId, cancellationToken);
        return package with { Replacements = [], ConfirmedByUserId = null };
    }

    private async Task<StoryMediaPackage> BuildPackageAsync(Story story, int storyId, CancellationToken cancellationToken)
    {
        var version = (await _unitOfWork.Repository<StoryVersion>().FindAsync(
            x => x.StoryId == storyId && x.IsCurrent, cancellationToken: cancellationToken)).FirstOrDefault()
            ?? throw new NotFoundException("Current story version", storyId);
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == version.Id, cancellationToken: cancellationToken))
            .OrderBy(x => x.SceneIndex).ToArray();
        var sceneIds = scenes.Select(scene => scene.Id).ToList();
        var beats = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(
            x => sceneIds.Contains(x.StorySceneId), cancellationToken: cancellationToken);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
            x => x.ParentStoryPackageId == null && x.StoryVersionId == version.Id,
            cancellationToken: cancellationToken);
        var segments = await _unitOfWork.Repository<StorySegment>().FindAsync(
            x => sceneIds.Contains(x.StorySceneId), cancellationToken: cancellationToken);
        var package = new StoryMediaPackage(storyId, version.Id, scenes.Select(scene =>
            new SceneMediaItem(scene.Id, scene.SceneIndex, beats.Where(b => b.StorySceneId == scene.Id)
                .OrderBy(b => b.BeatOrder).Select(beat =>
                {
                    var asset = assets.FirstOrDefault(a => a.IsCurrent && a.IllustrationBeatId == beat.Id && a.Type == MediaType.Illustration);
                    return new IllustrationBeatMediaItem(beat.Id, beat.BeatOrder, beat.StartOffset, beat.EndOffset,
                        beat.VisualFocus, asset?.Id, asset?.Source == MediaAssetSource.Unspecified ? "AwaitingSelection" : asset?.Status.ToString() ?? "Queued", asset?.Url)
                        { Source = asset?.Source.ToString() ?? "Unspecified" };
                }).ToArray())
            {
                Text = scene.SceneText,
                Audio = segments.Where(x => x.StorySceneId == scene.Id).OrderBy(x => x.SegmentOrder).Select(segment =>
                {
                    var audio = assets.FirstOrDefault(x => x.IsCurrent && x.StorySegmentId == segment.Id && x.Type == MediaType.TtsAudio);
                    var isPreview = NarrationPreviewFingerprint(audio) is not null;
                    var directionSource = NarrationDirectionSourceOf(audio);
                    return new AudioMediaItem(segment.Id, segment.SegmentOrder, segment.TextContent, audio?.Id,
                        audio?.Source == MediaAssetSource.Unspecified ? "AwaitingSelection" : audio?.Status.ToString() ?? "Queued", audio?.Url, audio?.WordTimings)
                        {
                            Source = audio?.Source.ToString() ?? "Unspecified",
                            CanPreviewNarration = !isPreview && directionSource is null && CanPreviewNarration(story, version, audio),
                            IsNarrationPreview = isPreview,
                            NarrationDirectionSource = directionSource
                        };
                }).ToArray()
            }).ToArray());
        var readiness = await _readinessService.CheckAsync(version.Id, null, cancellationToken);
        var confirmed = MediaPackageConfirmation.IsConfirmed(version);
        var mediaJob = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.ParentStoryPackageId == null &&
            x.StoryVersionId == version.Id && x.Operation == GenerationJobOperation.GenerateMediaPackage, cancellationToken: cancellationToken);
        package = package with
        {
            MediaMode = CreatorMediaSelection.Mode(mediaJob),
            NarrationMode = NarrationModeSelection.Read(mediaJob),
            IsAwaitingSelection = await HasUnselectedCreatorMediaAsync(mediaJob, cancellationToken),
            CanPrepareStorytelling = _options.EnableStorytellingAudio
                && story.Status is StoryStatus.MediaReview or StoryStatus.Ready
                && scenes.Length > 0,
            PackageRevision = version.MediaState.MediaPackageRevision,
            IsGenerated = readiness.IsReady,
            IsAwaitingConfirmation = story.Status == StoryStatus.MediaReview && readiness.IsReady && !confirmed,
            IsConfirmed = readiness.IsReady && confirmed,
            IsReady = story.Status == StoryStatus.Ready && readiness.IsReady && confirmed,
            ConfirmedByUserId = version.MediaState.MediaConfirmedByUserId,
            ConfirmedAt = version.MediaState.MediaConfirmedAt
        };
        package = package with { Replacements = assets.Where(x => x.ReplacesMediaAssetId.HasValue &&
            x.RequestedPackageRevision == version.MediaState.MediaPackageRevision).Select(x => new MediaReplacementItem(
                x.Id, x.ReplacesMediaAssetId!.Value, x.Type.ToString(), x.IllustrationBeatId ?? x.StorySegmentId!.Value,
                x.IsCurrent ? "Applied" : x.ReplacementResolvedAt.HasValue ? "Kept" :
                x.Status is MediaStatus.Failed or MediaStatus.ManualReview ? "Failed" : "Generating")).ToArray() };
        var vocabulary = await _unitOfWork.Repository<StoryVocabulary>().FindAsync(
            x => x.ParentStoryPackageId == null && x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: cancellationToken);
        package = package with { Vocabulary = vocabulary.OrderBy(x => x.Id).Select(word =>
        {
            var audio = assets.FirstOrDefault(x => x.IsCurrent && x.StoryVocabularyId == word.Id && x.Type == MediaType.VocabularyAudio);
            return new VocabularyAudioMediaItem(word.Id, word.Term, audio?.Id, audio?.Status.ToString() ?? "Queued", audio?.Url);
        }).ToArray() };
        return await SignPackageAsync(package, cancellationToken,
            assets.Where(x => x.RequestedPackageRevision == null && x.Status == MediaStatus.Ready && x.Url != null)
                .Select(x => x.Url!).ToHashSet(StringComparer.Ordinal));
    }

    private async Task<StoryMediaPackage> SignPackageAsync(StoryMediaPackage package, CancellationToken ct, IReadOnlySet<string> legacyPaths)
    {
        static string? Signable(string status, string? path) => status == "Ready" && !string.IsNullOrWhiteSpace(path) ? path : null;

        var paths = package.Scenes.SelectMany(scene => scene.Illustrations.Select(x => Signable(x.Status, x.Url))
                .Concat(scene.Audio.Select(x => Signable(x.Status, x.Url))))
            .Concat(package.Vocabulary.Select(x => Signable(x.Status, x.Url)))
            .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        // Previously completed seeded packages may contain external HTTPS URLs, not storage keys.
        var external = paths.Where(path => Uri.TryCreate(path, UriKind.Absolute, out _)).ToHashSet(StringComparer.Ordinal);
        if (external.Any(path => !((legacyPaths.Contains(path) || package.PackageRevision == 0 && package.IsConfirmed) &&
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))))
            throw new ConflictException("MEDIA_STORAGE_PATH_REQUIRED");
        // Một file đã mất khỏi kho chỉ làm mục đó không có link (giao diện cho tạo lại), không làm hỏng cả gói.
        var signed = await _mediaStorage.TryGetSignedUrlsAsync(paths.Where(path => !external.Contains(path)),
            TimeSpan.FromMinutes(10), _logger, ct);
        string? UrlOf(string status, string? path) => Signable(status, path) is { } key ? external.Contains(key) ? key : signed[key] : null;

        return package with
        {
            Scenes = package.Scenes.Select(scene => scene with
            {
                Illustrations = scene.Illustrations.Select(x => x with { Url = UrlOf(x.Status, x.Url) }).ToArray(),
                Audio = scene.Audio.Select(x => x with { Url = UrlOf(x.Status, x.Url) }).ToArray()
            }).ToArray(),
            Vocabulary = package.Vocabulary.Select(x => x with { Url = UrlOf(x.Status, x.Url) }).ToArray()
        };
    }

    public async Task<MediaGenerationProgress> RetryAsync(
        int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var story = await FreshAsync<Story>(storyId, cancellationToken)
                        ?? throw new NotFoundException("Story", storyId);
            MediaStoryAccess.EnsureSupported(story);
            await EnsureMutationPermissionAsync(story, userId, cancellationToken);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, null, cancellationToken);
            if (story.Status != StoryStatus.MediaProcessing)
                throw new ConflictException("MEDIA_JOB_RETRY_NOT_ALLOWED");
            await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, cancellationToken);
            var job = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
                    x => x.StoryId == storyId && x.Operation == GenerationJobOperation.GenerateMediaPackage
                        && x.ParentStoryPackageId == null && !x.IsDeleted,
                    cancellationToken: cancellationToken))
                .OrderByDescending(x => x.Id)
                .FirstOrDefault()
                ?? throw new NotFoundException("Media generation job", storyId);

            var failedImageBranch = job.Status == GenerationJobStatus.Processing
                ? await FindFailedImageBranchAsync(job, cancellationToken) : null;
            var failedAudioBranch = job.Status == GenerationJobStatus.Processing
                ? await FindFailedAudioBranchAsync(job, cancellationToken) : null;
            if (job.Status != GenerationJobStatus.Failed && failedImageBranch is null && failedAudioBranch is null)
                throw new ConflictException("MEDIA_JOB_NOT_FAILED");
            if (job.StoryVersionId is not int versionId)
                throw new ConflictException("INVALID_MEDIA_HANDOFF");

            var version = await FreshAsync<StoryVersion>(versionId, cancellationToken);
            if (version is null || version.StoryId != storyId || !version.IsCurrent || string.IsNullOrWhiteSpace(version.Content))
                throw new ConflictException("INVALID_MEDIA_HANDOFF");
            await GrayZoneGate.EnsureCanContinueAsync(_unitOfWork, story, version, cancellationToken);
            // Tranh và giọng đọc chạy song song: phần nào hỏng thì thử lại ngay phần đó, không chờ phần kia xong.
            if (failedImageBranch is not null || failedAudioBranch is not null)
            {
                if (failedImageBranch is not null) await RequeueFailedImageBranchAsync(job, failedImageBranch, cancellationToken);
                if (failedAudioBranch is not null) await RequeueFailedAudioBranchAsync(job, failedAudioBranch, cancellationToken);
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                _logger.LogInformation("Media branch retry queued Story={StoryId} Version={VersionId} Job={JobId} ImageBranch={ImageBranchId} AudioBranch={AudioBranchId}",
                    storyId, versionId, job.Id, failedImageBranch?.Id, failedAudioBranch?.Id);
                return await GetProgressAsync(userId, storyId, cancellationToken);
            }
            await ValidateOrRefreshParentContextAsync(story, versionId, cancellationToken);
            if (await ListeningMediaRecovery.QueueAsync(_unitOfWork, story, version, job, userId,
                _clock.GetUtcNow().UtcDateTime, cancellationToken))
            {
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                return await GetProgressAsync(userId, storyId, cancellationToken);
            }
            // Lần lỗi trước đã trả lượt của truyện viết tay: thử lại phải giữ lại 1 lượt (409 nếu hết); không tốn thêm nếu
            // truyện vẫn đang giữ hoặc đã trừ lượt (Luồng 2).
            if (story.Source == StorySource.Manual && _tokenQuota != null)
                await _tokenQuota.HoldStoryCreditOnceAsync(storyId, cancellationToken);

            var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
                x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId && (x.IsCurrent || x.ReplacementResolvedAt == null && x.ReplacesMediaAssetId != null) && x.Status != MediaStatus.Ready,
                cancellationToken: cancellationToken);
            foreach (var asset in assets) ResetAssetForRetry(asset);

            job.RequestedByUserId = userId;
            // Branches remain terminal until preparation queues them atomically with the parent context.
            job.MediaContextId = null;
            job.Status = GenerationJobStatus.Pending;
            job.Stage = JobStage.MediaPending;
            job.AttemptNo = 0;
            job.ErrorCode = null;
            job.FallbackMessage = null;
            job.LeaseExpiresAt = null;
            job.CompletedAt = null;
            job.StartedAt = _clock.GetUtcNow().UtcDateTime;
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            // Attach the no-tracking entity before rotating the concurrency token so EF
            // keeps the database token as the original value in the UPDATE predicate.
            RotateToken(job);

            story.Status = StoryStatus.MediaProcessing;
            _unitOfWork.Repository<Story>().Update(story);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            _logger.LogInformation("Media retry queued Story={StoryId} Version={VersionId} Job={JobId}",
                storyId, versionId, job.Id);
        }
        catch
        {
            await RollbackMediaAsync(cancellationToken);
            throw;
        }

        return await GetProgressAsync(userId, storyId, cancellationToken);
    }

    private void ResetAssetForRetry(MediaAsset asset)
    {
        asset.Status = MediaStatus.Queued;
        asset.ValidationStatus = ValidationStatus.Pending;
        asset.AttemptCount = 0;
        asset.LastValidationReason = null;
        // Uploaded file identity and rights declarations are needed by the next validation attempt.
        if (asset.Source != MediaAssetSource.UserUpload && NarrationPreviewFingerprint(asset) is null)
            asset.ValidationResultJson = null;
        asset.CompletedAt = null;
        _unitOfWork.Repository<MediaAsset>().Update(asset);
    }

    public Task RegenerateIllustrationBeatAsync(int userId, int storyId, int beatId,
        RegenerateMediaRequest request, CancellationToken ct = default) =>
        RegenerateAsync(userId, storyId, beatId, MediaType.Illustration, request, ct);

    public Task RegenerateSegmentAudioAsync(int userId, int storyId, int segmentId,
        RegenerateMediaRequest request, CancellationToken ct = default) =>
        RegenerateAsync(userId, storyId, segmentId, MediaType.TtsAudio, request, ct);

    public async Task<MediaGenerationProgress> ConfirmAsync(int userId, int storyId,
        ConfirmMediaPackageRequest input, CancellationToken ct = default)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, ct);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
            await EnsureMutationPermissionAsync(story, userId, ct, allowFinalizedReplay: true);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
                x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct)
                ?? throw new ConflictException("CURRENT_STORY_VERSION_REQUIRED");
            if (version.Id != input.StoryVersionId || input.PackageRevision <= 0 || version.MediaState.MediaPackageRevision != input.PackageRevision)
                throw new ConflictException("STALE_MEDIA_PACKAGE");
            await EnsureNoActiveJobAsync(storyId, ct);
            if (story.Status == StoryStatus.Ready && MediaPackageConfirmation.IsConfirmed(version))
            {
                await _unitOfWork.CommitTransactionAsync(ct);
                return await GetProgressAsync(userId, storyId, ct);
            }
            await EnsureMutationPermissionAsync(story, userId, ct);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, version.Id, ct);
            if (story.Status != StoryStatus.MediaReview) throw new ConflictException("MEDIA_PACKAGE_NOT_AWAITING_CONFIRMATION");
            var job = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x =>
                x.StoryId == storyId && x.StoryVersionId == version.Id &&
                x.Operation == GenerationJobOperation.GenerateMediaPackage && x.Status == GenerationJobStatus.Completed, cancellationToken: ct);
            if (job is null || !(await _readinessService.CheckAsync(version.Id, null, ct)).IsReady)
                throw new ConflictException("MEDIA_PACKAGE_INCOMPLETE");
            await EnsureNoPendingReplacementAsync(version.Id, ct);
            await GrayZoneGate.EnsureCanContinueAsync(_unitOfWork, story, version, ct);
            await ValidateParentContextAsync(story, version.Id, ct);
            version.MediaState.ConfirmedMediaPackageRevision = version.MediaState.MediaPackageRevision;
            version.MediaState.MediaConfirmedByUserId = userId;
            version.MediaState.MediaConfirmedAt = _clock.GetUtcNow().UtcDateTime;
            _unitOfWork.Repository<StoryVersion>().Update(version);
            story.Status = StoryStatus.Ready;
            _unitOfWork.Repository<Story>().Update(story);
            await _unitOfWork.SaveChangesAsync(ct);
            await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, storyId, ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
        return await GetProgressAsync(userId, storyId, ct);
    }

    private async Task EnsureNoActiveJobAsync(int storyId, CancellationToken ct)
    {
        if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(x => x.StoryId == storyId &&
            x.Operation != GenerationJobOperation.GrayZoneCheck &&
            (x.Status == GenerationJobStatus.Pending || x.Status == GenerationJobStatus.Processing), ct))
            throw new ConflictException("MEDIA_JOB_ACTIVE");
    }

    private async Task EnsureMutationPermissionAsync(Story story, int userId, CancellationToken ct, bool allowFinalizedReplay = false)
    {
        if (await MediaStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, ct)) return;
        if (_supervision is null || !story.ChildProfileId.HasValue) throw new ForbiddenException();
        var user = await _unitOfWork.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (user is null || user.IsDeleted || user.Role != UserRole.User || user.Status != AccountStatus.Active || user.LockedUntil > _clock.GetUtcNow().UtcDateTime)
            throw new ForbiddenException();
        await _supervision.EnsureOwnerAsync(story.ChildProfileId.Value, userId, ct);
        var child = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(x =>
            x.Id == story.ChildProfileId && !x.IsDeleted, cancellationToken: ct);
        if (child is null || child.Status != ChildProfileStatus.Active) throw new ConflictException("CHILD_NOT_ACTIVE");
        if (ParentStoryContext.IsEditorStory(story))
        {
            var policy = new ParentManualAuthoringPolicy(_unitOfWork, _supervision);
            await policy.AuthorizeAsync(userId, story, ct);
            if (!allowFinalizedReplay && await policy.IsLockedAsync(story.Id, ct)) throw new ConflictException("PARENT_STORY_FINALIZED");
        }
    }

    /// <summary>
    /// Chỉ dùng khi phụ huynh bấm "Tạo lại media". Bối cảnh bé đã đổi so với lúc bắt đầu thì chỉ cho tạo tiếp khi phụ huynh ĐÃ xác nhận lại
    /// nội dung theo thiết lập hiện tại của bé (bản xác nhận mới có dấu vân tay trùng bối cảnh hiện tại); khi đó cập nhật bối cảnh của gói media.
    /// Chưa xác nhận lại thì vẫn chặn (AUDIENCE_CONTEXT_STALE): không bao giờ tạo media theo thiết lập mà chưa có người duyệt.
    /// </summary>
    private async Task ValidateOrRefreshParentContextAsync(Story story, int versionId, CancellationToken ct)
    {
        try { await ValidateParentContextAsync(story, versionId, ct); return; }
        catch (StoryPlatform.Application.Features.CreatorAssistance.AssistanceException ex) when (ex.Code == "AUDIENCE_CONTEXT_STALE") { }
        if (story.Scope != StoryScope.Parent || !ParentStoryContext.IsEditorStory(story) || _supervision is null || story.ChildProfileId is null)
            throw new StoryPlatform.Application.Features.CreatorAssistance.AssistanceException("AUDIENCE_CONTEXT_STALE", 409);
        var fingerprint = await ParentAuthoringService.CurrentContextFingerprintAsync(_unitOfWork, story, ct);
        var reconfirmed = await _unitOfWork.Repository<ParentStoryOperation>().ExistsAsync(x => x.StoryId == story.Id &&
            x.Kind == "ContentConfirmation" && x.StoryVersionId == versionId && !x.IsDeleted && x.RevokedAt == null &&
            x.ContextFingerprint == fingerprint, ct);
        if (!reconfirmed) throw new StoryPlatform.Application.Features.CreatorAssistance.AssistanceException("AUDIENCE_CONTEXT_STALE", 409);
        // CaptureContextAsync kiểm lại đồng ý, trạng thái bé, chính sách hợp lệ trước khi nhận bối cảnh mới.
        var fresh = await new ParentAssistanceAccessPolicy(_unitOfWork, _supervision).CaptureContextAsync(story, ct)
            ?? throw new StoryPlatform.Application.Features.CreatorAssistance.AssistanceException("AUDIENCE_CONTEXT_STALE", 409);
        var context = (await _unitOfWork.Repository<MediaContext>().FindAsync(x => x.StoryVersionId == versionId, cancellationToken: ct))
            .OrderByDescending(x => x.Revision).FirstOrDefault() ?? throw new ConflictException("MEDIA_CONTEXT_REQUIRED");
        var node = System.Text.Json.Nodes.JsonNode.Parse(context.ContextJson)!;
        node["storyFacts"]!["acceptedContext"] = System.Text.Json.Nodes.JsonNode.Parse(fresh);
        context.ContextJson = node.ToJsonString();
        _unitOfWork.Repository<MediaContext>().Update(context);
        _logger.LogInformation("Parent media context refreshed after re-confirmation Story={StoryId} Version={VersionId}", story.Id, versionId);
    }

    private async Task ValidateParentContextAsync(Story story, int versionId, CancellationToken ct)
    {
        if (story.Scope != StoryScope.Parent) return;
        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(x =>
            x.ChildProfileId == story.ChildProfileId && !x.IsDeleted, cancellationToken: ct);
        if (policy is null || !policy.ConsentRecorded || !policy.ConsentRecordedAt.HasValue ||
            ConsentPolicy.IsOutdated(policy.ConsentPolicyVersion)) throw new ForbiddenException("CONSENT_REQUIRED");
        if (!ParentStoryContext.IsEditorStory(story)) return;
        if (_supervision is null) throw new ForbiddenException();
        var context = (await _unitOfWork.Repository<MediaContext>().FindAsync(x => x.StoryVersionId == versionId, cancellationToken: ct))
            .OrderByDescending(x => x.Revision).FirstOrDefault() ?? throw new ConflictException("MEDIA_CONTEXT_REQUIRED");
        using var json = JsonDocument.Parse(context.ContextJson);
        var snapshot = json.RootElement.GetProperty("storyFacts").GetProperty("acceptedContext").GetRawText();
        await new ParentAssistanceAccessPolicy(_unitOfWork, _supervision).ValidateContextAsync(story, snapshot, ct);
    }

    public async Task<MediaJobProcessResult> ProcessNextAsync(CancellationToken cancellationToken = default)
    {
        if (await TryFinalizeCreatorChoiceAsync(cancellationToken)) return MediaJobProcessResult.Completed;
        await ReconcileImageBranchesAsync(cancellationToken);
        if (await TryFinalizeNextAsync(cancellationToken)) return MediaJobProcessResult.Completed;
        var now = _clock.GetUtcNow().UtcDateTime;
        var job = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
            x => x.Operation == GenerationJobOperation.GenerateMediaPackage && x.ParentJobId == null &&
                 (x.NextAttemptAt == null || x.NextAttemptAt <= now) &&
                 (x.Status == GenerationJobStatus.Pending ||
                  (x.Status == GenerationJobStatus.Processing && x.MediaContextId == null && x.LeaseExpiresAt < now)),
            cancellationToken: cancellationToken);
        if (job is null) return MediaJobProcessResult.NoJob;

        using var usage = BeginMediaUsage(job.StoryId, job.Id);
        if (job.ParentStoryPackageId.HasValue) return await ProcessParentPackageMediaAsync(job, cancellationToken);
        var preClaimToken = job.ConcurrencyToken;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(job.StoryId, cancellationToken);
            var revalidatedJob = await FreshAsync<StoryGenerationJob>(job.Id, cancellationToken);
            if (revalidatedJob is null || revalidatedJob.ConcurrencyToken != job.ConcurrencyToken)
                throw new InvalidOperationException("CONCURRENT_CLAIM_DETECTED");
            if (job.AttemptNo >= job.MaxAttempts) throw new PermanentMediaGenerationException("MEDIA_PREPARATION_RETRY_EXHAUSTED");
            var story = await FreshAsync<Story>(job.StoryId, cancellationToken)
                        ?? throw new InvalidOperationException("STORY_NOT_FOUND");
            if (story.Status is not (StoryStatus.Approved or StoryStatus.MediaProcessing))
                throw new InvalidOperationException("STALE_MEDIA_HANDOFF");
            MediaStoryAccess.EnsureSupported(story);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, story.Id, job.StoryVersionId, cancellationToken);
            if (story.Scope == StoryScope.Creator)
                await MediaStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, job.RequestedByUserId ?? story.AuthorUserId, cancellationToken);
            var existingActiveJob = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
                x => x.StoryId == story.Id &&
                     x.Operation == GenerationJobOperation.GenerateMediaPackage &&
                     (x.Status == GenerationJobStatus.Processing || x.Status == GenerationJobStatus.Pending) &&
                     x.Id != job.Id,
                cancellationToken: cancellationToken)).FirstOrDefault();
            if (existingActiveJob is not null)
                throw new InvalidOperationException("DUPLICATE_ACTIVE_JOB");
            if (job.StoryVersionId is int claimVersionId)
            {
                var claimVersion = await FreshAsync<StoryVersion>(claimVersionId, cancellationToken)
                    ?? throw new InvalidOperationException("INVALID_MEDIA_HANDOFF");
                if (claimVersion.MediaState.MediaPackageRevision == 0)
                {
                    MediaPackageConfirmation.Invalidate(claimVersion);
                    _unitOfWork.Repository<StoryVersion>().Update(claimVersion);
                }
                job.MediaPackageRevision = claimVersion.MediaState.MediaPackageRevision;
            }
            story.Status = StoryStatus.MediaProcessing;
            _unitOfWork.Repository<Story>().Update(story);
            job.Status = GenerationJobStatus.Processing;
            job.Stage = JobStage.MediaContextBuilding;
            job.AttemptNo++;
            job.StartedAt = now;
            job.CompletedAt = null;
            job.ErrorCode = null;
            job.FallbackMessage = null;
            job.LeaseExpiresAt = now.Add(_jobLease);
            RotateToken(job);
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            await RollbackMediaAsync(cancellationToken);
            if (exception.Message == "CONCURRENT_CLAIM_DETECTED") return MediaJobProcessResult.NoJob;
            var errorCode = PublicErrorCode(exception);
            var isPermanent = IsPermanentFailure(exception);
            await _failureFinalizer.MarkFailedAsync(job.Id, preClaimToken, errorCode, CancellationToken.None);
            return MediaJobProcessResult.Failed(isPermanent, errorCode);
        }

        var claimedToken = job.ConcurrencyToken;
        try
        {
            await ProcessClaimedAsync(job.Id, claimedToken, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            var errorCode = PublicErrorCode(exception);
            var isPermanent = IsPermanentFailure(exception);
            _logger.LogError(exception, "Phase 5 job {JobId} failed with {ErrorCode}", job.Id, errorCode);
            await _failureFinalizer.MarkFailedAsync(
                job.Id, claimedToken, errorCode, CancellationToken.None);
            return MediaJobProcessResult.Failed(isPermanent, errorCode);
        }
        return MediaJobProcessResult.Completed;
    }

    private async Task ProcessClaimedAsync(int jobId, string claimedToken, CancellationToken cancellationToken)
    {
        var preparation = Stopwatch.StartNew();
        var state = await LoadStateAsync(jobId, claimedToken, cancellationToken);
        var request = state.Job.GenerationRequestId is int requestId
            ? await FreshAsync<StoryGenerationRequest>(requestId, cancellationToken)
            : null;
        var isAiStory = state.Story.Source == StorySource.Ai;
        var quick = isAiStory && UsesQuickGeneration(request?.ContextSnapshotJson);
        // Truyện tự viết của phụ huynh: mỗi đoạn (cảnh) đúng một ảnh; luồng AI không đổi.
        var singleBeat = state.Story.Source == StorySource.Manual && StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(state.Story);
        var carry = await FindCarrySourceAsync(state.Story, state.Version, cancellationToken);
        // Bản sửa giữ ranh giới cảnh cũ nên không gọi AI chia cảnh sớm.
        var earlyScenes = carry is null ? await StartSegmentationAsync(state, request, cancellationToken) : null;
        var mediaContext = await GetOrCreateContextAsync(state, request, cancellationToken, carry);
        var segmentationStart = Stopwatch.GetTimestamp();
        var scenes = await GetOrCreateScenesAsync(state, claimedToken, mediaContext, cancellationToken, earlyScenes, carry);
        var segmentationElapsed = Stopwatch.GetElapsedTime(segmentationStart);
        await BindListeningInteractionsAsync(state, claimedToken, mediaContext, scenes, cancellationToken);
        if (carry is not null)
            await CarryOverRevisionMediaAsync(state, carry, mediaContext, claimedToken, scenes, cancellationToken);
        await UpdateStageAsync(state.Job.Id, claimedToken, JobStage.MediaGenerating, cancellationToken);

        var planningConcurrency = isAiStory && !quick ? Math.Clamp(_options.IllustrationPlanningConcurrency, 1, 4) : 1;
        var layoutStart = Stopwatch.GetTimestamp();
        foreach (var batch in scenes.OrderBy(x => x.SceneIndex).Chunk(planningConcurrency))
        {
            await GetOrCreateBeatsAsync(jobId, claimedToken, state.Version.Id, mediaContext, batch, cancellationToken, quick, singleBeat);
            foreach (var scene in batch)
                await PrepareSegmentsAsync(scene, cancellationToken);
        }
        var layoutElapsed = Stopwatch.GetElapsedTime(layoutStart);
        if (CreatorMediaSelection.Mode(state.Job) == "choose")
            await PrepareCreatorChoiceAsync(state, mediaContext, claimedToken, scenes, cancellationToken);
        else await QueueBranchesAsync(state, mediaContext, claimedToken, cancellationToken);

        _logger.LogInformation(
            "Media preparation Story={StoryId} Version={VersionId} Job={JobId} Attempt={Attempt} Scenes={SceneCount} PlanningConcurrency={PlanningConcurrency} JobAgeAtClaimMs={JobAgeAtClaimMs} SegmentationMs={SegmentationMs} LayoutMs={LayoutMs} TotalMs={TotalMs}",
            state.Story.Id, state.Version.Id, jobId, state.Job.AttemptNo, scenes.Count, planningConcurrency,
            Math.Max(0, (state.Job.StartedAt - state.Job.CreatedAt).TotalMilliseconds),
            segmentationElapsed.TotalMilliseconds, layoutElapsed.TotalMilliseconds, preparation.Elapsed.TotalMilliseconds);
    }

    private static bool UsesQuickGeneration(string? contextJson)
    {
        if (string.IsNullOrWhiteSpace(contextJson)) return false;
        using var document = JsonDocument.Parse(contextJson);
        return document.RootElement.ValueKind == JsonValueKind.Object &&
               document.RootElement.TryGetProperty("quickGeneration", out var value) &&
               value.ValueKind == JsonValueKind.True;
    }

    // Best effort: any failure other than cancellation or a privacy block falls back to the generic style (previous behavior).
    private async Task<ExtractedMediaContext?> ExtractVisualGuideAsync(
        string title, string content, string? lesson, AuthoredElements authored, CancellationToken cancellationToken)
    {
        if (_contextExtractor is null) return null;
        try
        {
            return await _contextExtractor.ExtractAsync(
                new MediaContextBuildRequest(0, title, content, lesson, null, null, null, null, null,
                    AuthorCharacters: authored.Characters, AuthorSetting: authored.Setting), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not MediaProviderPrivacyException)
        {
            _logger.LogWarning("Visual guide extraction failed ErrorType={ErrorType}; using generic style", ex.GetType().Name);
            return null;
        }
    }

    private sealed record AuthoredElements(IReadOnlyList<string>? Characters, string? Setting);

    private static AuthoredElements AuthoredElementsOf(string? acceptedInputJson)
    {
        if (string.IsNullOrWhiteSpace(acceptedInputJson)) return new(null, null);
        try
        {
            var input = JsonSerializer.Deserialize<StoryPlatform.Application.Features.AIStoryInput.Models.AcceptedAIStoryInputSnapshot>(
                acceptedInputJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return new(input?.Characters is { Count: > 0 } list ? list : null, string.IsNullOrWhiteSpace(input?.Setting) ? null : input.Setting);
        }
        catch (JsonException)
        {
            // Truyện không qua ô nhập (ví dụ truyện có sẵn) có snapshot khác dạng: vẽ theo nội dung truyện như cũ.
            return new(null, null);
        }
    }

    private async Task<MediaContext> GetOrCreateContextAsync(MediaState state, StoryGenerationRequest? request, CancellationToken cancellationToken,
        CarrySource? carry = null)
    {
        var existing = (await _unitOfWork.Repository<MediaContext>().FindAsync(
                x => x.StoryVersionId == state.Version.Id, cancellationToken: cancellationToken))
            .OrderByDescending(x => x.Revision).FirstOrDefault();
        if (existing is not null) return existing;

        // One character/style guide per story version, stored in the context so every image reuses the same look.
        // Nhân vật/bối cảnh đã duyệt (kể cả khi sửa ở bước dàn ý) là chuẩn cho tranh: tên và mô tả của tác giả.
        var authored = AuthoredElementsOf(request?.AcceptedInputJson);
        // Bản sửa giữ tranh cũ thì vẽ phần còn lại theo đúng bảng nhân vật cũ.
        var guide = (carry is null ? null : await CarriedVisualGuideAsync(carry.Version.Id, cancellationToken))
            ?? await ExtractVisualGuideAsync(state.Version.Title, state.Version.Content!, state.Version.Lesson, authored, cancellationToken);
        var context = new MediaContext
        {
            StoryVersionId = state.Version.Id,
            Revision = 1,
            ContextJson = BuildContextJson(state, request, authored, guide)
        };
        await AssertHandoffFreshAsync(state.Job.Id, state.Job.ConcurrencyToken, state.Version.Id, cancellationToken);
        await _unitOfWork.Repository<MediaContext>().AddAsync(context, cancellationToken);
        await AssertHandoffFreshAsync(state.Job.Id, state.Job.ConcurrencyToken, state.Version.Id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return context;
    }

    private string BuildContextJson(MediaState state, StoryGenerationRequest? request, AuthoredElements authored, ExtractedMediaContext? guide) =>
        _contextBuilder.Build(new MediaContextBuildRequest(
            state.Version.Id, state.Version.Title, state.Version.Content!, state.Version.Lesson,
            state.Story.Source == StorySource.Ai ? state.Version.OutlineOpening : null,
            state.Story.Source == StorySource.Ai ? state.Version.OutlineDevelopment : null,
            state.Story.Source == StorySource.Ai ? state.Version.OutlineEnding : null,
            request?.AcceptedInputJson, request?.ContextSnapshotJson,
            guide?.CharacterList, guide?.VisualStyleGuidance, authored.Characters, authored.Setting));

    // Chia cảnh chỉ cần nội dung truyện, không cần bản hướng dẫn hình dáng nhân vật, nên chạy cùng lúc với bước viết bản đó.
    private async Task<Task<IReadOnlyList<SceneSelection>>?> StartSegmentationAsync(
        MediaState state, StoryGenerationRequest? request, CancellationToken cancellationToken)
    {
        if (_contextExtractor is null ||
            await _unitOfWork.Repository<MediaContext>().ExistsAsync(x => x.StoryVersionId == state.Version.Id, cancellationToken) ||
            await _unitOfWork.Repository<StoryScene>().ExistsAsync(x => x.StoryVersionId == state.Version.Id, cancellationToken))
            return null;
        await AssertHandoffFreshAsync(state.Job.Id, state.Job.ConcurrencyToken, state.Version.Id, cancellationToken);
        var context = BuildContextJson(state, request, AuthoredElementsOf(request?.AcceptedInputJson), guide: null);
        var started = _segmenter.SegmentAsync(new SceneSegmentationRequest(
            state.Version.Content!, _blockParser.Parse(state.Version.Content!), _contextProjector.Project(context)), cancellationToken);
        // Nếu bước kia hỏng trước, lỗi của lượt này không ai chờ nên cần được ghi nhận ở đây.
        _ = started.ContinueWith(x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return started;
    }

    private async Task<IReadOnlyList<StoryScene>> GetOrCreateScenesAsync(
        MediaState state, string claimedToken, MediaContext mediaContext, CancellationToken cancellationToken,
        Task<IReadOnlyList<SceneSelection>>? started = null, CarrySource? carry = null)
    {
        var existing = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == state.Version.Id, cancellationToken: cancellationToken);
        if (existing.Count > 0)
        {
            ValidatePersistedScenes(state.Version.Content!, existing);
            return existing;
        }

        await AssertFreshAsync(state.Job.Id, claimedToken, state.Version.Id, mediaContext.Id, cancellationToken);
        await UpdateStageAsync(state.Job.Id, claimedToken, JobStage.MediaSegmenting, cancellationToken);
        var blocks = _blockParser.Parse(state.Version.Content!);
        var selections = (carry is null ? null : CarriedSceneSelections(carry, blocks)) ?? await (started ?? _segmenter.SegmentAsync(
            new SceneSegmentationRequest(state.Version.Content!, blocks, _contextProjector.Project(mediaContext.ContextJson)), cancellationToken));
        selections = await EnforceInteractionBoundariesAsync(state.Version.Id, blocks, selections, cancellationToken);
        var validated = _coverageValidator.ValidateAndAssemble(state.Version.Content!, blocks, selections);
        await AssertFreshAsync(state.Job.Id, claimedToken, state.Version.Id, mediaContext.Id, cancellationToken);
        var scenes = validated.Select(x => new StoryScene
        {
            StoryVersionId = state.Version.Id,
            SceneIndex = x.SceneIndex,
            TextRangeStart = x.TextRangeStart,
            TextRangeEnd = x.TextRangeEnd,
            SceneText = x.SceneText,
            VisualDescription = x.VisualDescription
        }).ToArray();
        await _unitOfWork.Repository<StoryScene>().AddRangeAsync(scenes, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return scenes;
    }

    // Cắt scene tại đoạn neo, đoạn sự kiện và đoạn đáp án của Đoán tranh.
    private async Task<IReadOnlyList<SceneSelection>> EnforceInteractionBoundariesAsync(
        int versionId, IReadOnlyList<StoryTextBlock> blocks, IReadOnlyList<SceneSelection> selections,
        CancellationToken cancellationToken)
    {
        var interactions = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: cancellationToken);
        if (interactions.Count == 0) return selections;
        var eventIds = interactions.Where(x => x.Type == ListeningInteractionType.EventOrdering)
            .Select(x => x.Id).ToList();
        IReadOnlyList<ListeningInteractionOption> options = eventIds.Count == 0
            ? []
            : await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
                x => eventIds.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: cancellationToken);
        return InteractionSceneBoundaryEnforcer.Enforce(blocks, selections, interactions, options);
    }

    private async Task<IReadOnlyDictionary<int, IReadOnlyList<IllustrationBeat>>> GetOrCreateBeatsAsync(
        int jobId, string token, int versionId, MediaContext mediaContext, IReadOnlyList<StoryScene> scenes,
        CancellationToken cancellationToken, bool quick = false, bool singleBeat = false)
    {
        var beatsByScene = new Dictionary<int, IReadOnlyList<IllustrationBeat>>();
        var pending = new List<(StoryScene Scene, MediaAsset? LegacyAsset)>();
        foreach (var scene in scenes)
        {
            var existing = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(
                x => x.StorySceneId == scene.Id, cancellationToken: cancellationToken);
            if (existing.Count > 0)
            {
                ValidateBeats(scene, existing.Select(x => new IllustrationBeatSelection(
                    x.BeatOrder, x.StartOffset, x.EndOffset, x.VisualFocus)).ToArray());
                beatsByScene.Add(scene.Id, existing);
                continue;
            }

            var legacyAsset = await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(
                x => x.ParentStoryPackageId == null && x.IsCurrent && x.StorySceneId == scene.Id && x.Type == MediaType.Illustration,
                cancellationToken: cancellationToken);
            pending.Add((scene, legacyAsset));
        }
        if (pending.Count == 0) return beatsByScene;

        var hasInteractions = await _unitOfWork.Repository<ListeningInteraction>().ExistsAsync(
            x => x.StoryVersionId == versionId && !x.IsDeleted && x.ParentStoryPackageId == null,
            cancellationToken);
        // singleBeat (truyện tự viết của phụ huynh): mỗi cảnh một ảnh bao trùm cả cảnh, không nhờ AI chia beat.
        var maxBeats = singleBeat ? 1 : Math.Clamp(hasInteractions
            ? _options.IllustrationsPerSceneWithInteractions : _options.IllustrationsPerSceneWithoutInteractions, 1, 3);
        var plans = new Dictionary<int, IReadOnlyList<IllustrationBeatSelection>>();
        if (!quick && maxBeats > 1 && pending.Any(x => x.LegacyAsset is null))
        {
            await UpdateStageAsync(jobId, token, JobStage.MediaSegmenting, cancellationToken);
            var projectedContext = _contextProjector.Project(mediaContext.ContextJson);
            // Only provider calls run concurrently. This service shares one scoped unit of work.
            var plannedScenes = pending.Where(x => x.LegacyAsset is null).Select(x => x.Scene).ToArray();
            var selections = await Task.WhenAll(plannedScenes.Select(scene =>
                PlanIllustrationBeatsAsync(scene, projectedContext, maxBeats, cancellationToken)));
            for (var index = 0; index < plannedScenes.Length; index++)
                plans.Add(plannedScenes[index].Id, selections[index]);
        }

        foreach (var (scene, legacyAsset) in pending)
        {
            var selections = plans.GetValueOrDefault(scene.Id) ?? [];
            beatsByScene.Add(scene.Id, await PersistIllustrationBeatsAsync(
                jobId, token, versionId, mediaContext.Id, scene, legacyAsset, selections, maxBeats, quick, cancellationToken));
        }
        return beatsByScene;
    }

    private async Task<IReadOnlyList<IllustrationBeatSelection>> PlanIllustrationBeatsAsync(
        StoryScene scene, ProviderMediaContext context, int maxBeats, CancellationToken cancellationToken)
    {
        try
        {
            return await _beatPlanner.PlanAsync(new IllustrationBeatPlanRequest(
                scene.SceneText, scene.VisualDescription, context, maxBeats), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (MediaProviderContextException) { throw; }
        catch (MediaProviderPrivacyException) { throw; }
        catch { return []; }
    }

    private async Task<IReadOnlyList<IllustrationBeat>> PersistIllustrationBeatsAsync(
        int jobId, string token, int versionId, int mediaContextId, StoryScene scene, MediaAsset? legacyAsset,
        IReadOnlyList<IllustrationBeatSelection> selections, int maxBeats, bool quick, CancellationToken cancellationToken)
    {
        if (selections.Count > maxBeats || !AreValidBeats(scene, selections))
        {
            if (!quick && maxBeats > 1)
                _logger.LogWarning("Illustration beat plan fallback StoryVersion={VersionId} Scene={SceneId}",
                    versionId, scene.Id);
            selections = [new IllustrationBeatSelection(1, 0, scene.SceneText.Length,
                scene.VisualDescription ?? "Illustrate the scene's main moment")];
        }
        await AssertFreshAsync(jobId, token, versionId, mediaContextId, cancellationToken);
        var beats = selections.Select(x => new IllustrationBeat
        {
            StorySceneId = scene.Id,
            BeatOrder = x.BeatOrder,
            StartOffset = x.StartOffset,
            EndOffset = x.EndOffset,
            VisualFocus = x.VisualFocus.Trim()
        }).ToArray();
        await _unitOfWork.Repository<IllustrationBeat>().AddRangeAsync(beats, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (legacyAsset is not null)
        {
            legacyAsset.IllustrationBeatId = beats[0].Id;
            _unitOfWork.Repository<MediaAsset>().Update(legacyAsset);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        return beats;
    }

    private static bool AreValidBeats(StoryScene scene, IReadOnlyList<IllustrationBeatSelection> beats) =>
        beats.Count is >= 1 and <= 3 && beats.OrderBy(x => x.BeatOrder)
            .Select((beat, index) => beat.BeatOrder == index + 1 &&
                beat.StartOffset >= 0 && beat.EndOffset <= scene.SceneText.Length &&
                beat.EndOffset > beat.StartOffset && !string.IsNullOrWhiteSpace(beat.VisualFocus) &&
                beat.VisualFocus.Length <= 500 &&
                scene.SceneText[beat.StartOffset..beat.EndOffset].Any(c => !char.IsWhiteSpace(c)))
            .All(x => x) && beats.Select(x => (x.StartOffset, x.EndOffset, x.VisualFocus.Trim()))
            .Distinct().Count() == beats.Count &&
        beats.OrderBy(x => x.BeatOrder).Select(x => x.StartOffset)
            .SequenceEqual(beats.Select(x => x.StartOffset).OrderBy(x => x));

    private static void ValidateBeats(StoryScene scene, IReadOnlyList<IllustrationBeatSelection> beats)
    {
        if (!AreValidBeats(scene, beats)) throw new InvalidOperationException("INVALID_PERSISTED_ILLUSTRATION_BEATS");
    }

    private async Task EnsureIllustrationAsync(
        int jobId, string claimedToken, int storyId, int versionId, MediaContext mediaContext,
        StoryScene scene, IllustrationBeat beat, SceneSpecification baseSpecification, CancellationToken cancellationToken)
    {
        var asset = await GetOrCreateIllustrationAssetAsync(versionId, scene, beat, cancellationToken);
        if (asset.Status == MediaStatus.Ready) return;
        await GenerateImageAssetAsync(jobId, claimedToken, storyId, versionId, mediaContext, asset, baseSpecification,
            $"scene-{scene.SceneIndex}-beat-{beat.BeatOrder}", cancellationToken);
        _logger.LogInformation(
            "Illustration ready Story={StoryId} Version={VersionId} Scene={SceneId} Beat={BeatId} Asset={AssetId} Attempt={Attempt}",
            storyId, versionId, scene.Id, beat.Id, asset.Id, asset.AttemptCount);
    }

    // Ảnh minh hoạ và ảnh Đoán tranh dùng chung kiểm tra căn chỉnh, an toàn và lưu trữ.
    private async Task GenerateImageAssetAsync(
        int jobId, string claimedToken, int storyId, int versionId, MediaContext mediaContext,
        MediaAsset asset, SceneSpecification baseSpecification, string pathStem, CancellationToken cancellationToken)
    {
        _imageGenerationCompleted = false;
        // Failure-feedback history for this asset (reset when retrying).
        var failureHistory = new List<(string Code, string Reason)>();
        if (!string.IsNullOrWhiteSpace(asset.LastValidationReason)) failureHistory.Add(("PREVIOUS_VALIDATION_FAILED", asset.LastValidationReason));

        if (asset.AttemptCount >= _assetMaxAttempts) throw new InvalidOperationException("ILLUSTRATION_RETRY_EXHAUSTED");
        var attempt = asset.AttemptCount;
        try
        {
            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, cancellationToken);
            await StartAssetAttemptAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);

            // Build specification with corrective feedback from previous attempts.
            var specification = BuildSpecificationWithFeedback(ApplyModeratorFeedback(baseSpecification, asset.RegenerationFeedback), failureHistory)
                with { DrawAlone = attempt + 1 >= _assetMaxAttempts };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Images.ProviderTimeoutSeconds, 1, 600)));
            var illustration = await MeasureMediaStageAsync("ImageGeneration", jobId, asset,
                () => _imageProvider.GenerateAsync(specification, timeout.Token));
            _imageGenerationCompleted = true;
            timeout.Token.ThrowIfCancellationRequested();
            // The checks get their own budget so a slow generation cannot starve them, and a hung
            // check is repeated on the same image instead of discarding an image that may pass.
            using var evaluationTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            evaluationTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Images.ProviderTimeoutSeconds, 1, 600)));
            Task<MediaEvaluationResult> Alignment() => EvaluateImageWithRetryAsync("ImageAlignment", jobId, asset,
                token => _alignmentEvaluator.EvaluateAsync(specification, illustration, token), evaluationTimeout.Token, cancellationToken);
            Task<MediaEvaluationResult> Safety() => EvaluateImageWithRetryAsync("ImageSafety", jobId, asset,
                token => _safetyEvaluator.EvaluateAsync(specification, illustration, token), evaluationTimeout.Token, cancellationToken);
            var evaluationTimer = System.Diagnostics.Stopwatch.StartNew();
            MediaEvaluationResult? alignment = null;
            MediaEvaluationResult safety;
            // Tranh truyện và chân dung vốn chỉ kiểm tra an toàn. Khi vẽ chung tấm hoặc bằng model nhanh thì phải khớp cả nội dung,
            // trừ lượt cuối: lúc đó giữ cách cũ, để người duyệt quyết định thay vì làm hỏng cả gói.
            var checkAlignment = asset.Type != MediaType.Illustration && !specification.IsCharacterPortrait ||
                illustration.GetMetadata(GeneratedImageMetadata.MatchCheck) is not null && attempt + 1 < _assetMaxAttempts;
            if (!checkAlignment)
            {
                safety = await Safety();
            }
            else if (_options.ParallelImageEvaluation)
            {
                var alignmentTask = Alignment();
                var safetyTask = Safety();
                await Task.WhenAll(alignmentTask, safetyTask);
                alignment = await alignmentTask;
                safety = await safetyTask;
            }
            else
            {
                alignment = await Alignment();
                safety = await Safety();
            }
            evaluationTimeout.Token.ThrowIfCancellationRequested();
            _logger.LogInformation("Media evaluation completed Story={StoryId} Task={TaskId} Asset={AssetId} Parallel={Parallel} DurationMs={DurationMs} AlignmentPassed={AlignmentPassed} SafetyPassed={SafetyPassed}",
                storyId, _claimedImageTask?.Id, asset.Id, checkAlignment && _options.ParallelImageEvaluation,
                evaluationTimer.Elapsed.TotalMilliseconds, alignment?.Passed, safety.Passed);

            var evalResult = BuildValidationResultJson(alignment, safety);
            asset.ValidationResultJson = evalResult;

            if (alignment is { Passed: false })
            {
                if (alignment.Reason == "MEDIA_EVALUATOR_NOT_CONFIGURED")
                    throw new PermanentMediaGenerationException("MEDIA_EVALUATOR_NOT_CONFIGURED");
                failureHistory.Add(("IMAGE_ALIGNMENT_FAILED", alignment.Reason ?? "Alignment check failed"));
                asset.LastValidationReason = alignment.Reason;
                asset.ValidationStatus = ValidationStatus.Failed;
                throw new InvalidOperationException("IMAGE_ALIGNMENT_FAILED");
            }
            if (!safety.Passed)
            {
                if (safety.Reason == "MEDIA_EVALUATOR_NOT_CONFIGURED")
                    throw new PermanentMediaGenerationException("MEDIA_EVALUATOR_NOT_CONFIGURED");
                failureHistory.Add(("IMAGE_SAFETY_FAILED", safety.Reason ?? "Safety check failed"));
                asset.LastValidationReason = safety.Reason;
                asset.ValidationStatus = ValidationStatus.Failed;
                throw new InvalidOperationException("IMAGE_SAFETY_FAILED");
            }

            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, cancellationToken);
            var storagePath = $"{storyId}/versions/{versionId}/v{mediaContext.Revision}/{pathStem}-asset-{asset.Id}-{Guid.NewGuid():N}-a{attempt + 1}{illustration.SuggestedExtension}";
            asset.Url = await UploadGeneratedMediaAsync("ImageUpload", jobId, claimedToken, mediaContext.Id, asset,
                storagePath, illustration, cancellationToken);
            asset.MimeType = illustration.MimeType;
            asset.Provider = illustration.GetMetadata("provider") ?? "Gemini";
            asset.Model = illustration.GetMetadata("model") ?? "unknown";
            asset.Status = MediaStatus.Ready;
            asset.ValidationStatus = ValidationStatus.Passed;
            asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
            await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);
            return;
        }
        catch (PermanentMediaGenerationException) when (!cancellationToken.IsCancellationRequested)
        {
            // Permanent failure — record but break out of retry loop and rethrow.
            await RecordAssetFailureAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);
            throw;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && !IsStale(exception))
        {
            await RecordAssetFailureAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken,
                providerDeferred: (_parentMediaScope is not null || _creatorLearningImages) && IsProviderDeferral(exception));
            throw;
        }

    }

    // Repeats one check on the image already generated. The check itself is never skipped:
    // when every try fails, the failure propagates and the image is not accepted.
    private async Task<MediaEvaluationResult> EvaluateImageWithRetryAsync(string stage, int jobId, MediaAsset asset,
        Func<CancellationToken, Task<MediaEvaluationResult>> evaluate, CancellationToken budget, CancellationToken caller)
    {
        var attempts = Math.Clamp(_options.ImageEvaluationAttempts, 1, 3);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await MeasureMediaStageAsync(stage, jobId, asset, () => EvaluateWithSecondCallAsync(stage, asset, evaluate, budget));
            }
            catch (Exception ex) when (attempt < attempts && !budget.IsCancellationRequested &&
                EvaluationRetryDelay(ex) is { } delay)
            {
                _logger.LogWarning("Media evaluation retry Stage={Stage} Job={JobId} Asset={AssetId} Attempt={Attempt} Code={Code} RetryDelayMs={RetryDelayMs}",
                    stage, jobId, asset.Id, attempt, PublicErrorCode(ex), delay.TotalMilliseconds);
                try { await Task.Delay(delay, budget); }
                // Out of budget before the next try: report the real check failure, not a timeout.
                catch (OperationCanceledException) when (!caller.IsCancellationRequested)
                { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex); }
            }
        }
    }

    // A check usually answers in a few seconds but now and then hangs for tens of seconds. A slow one gets
    // an identical second call and the first complete answer, pass or fail, counts.
    private async Task<MediaEvaluationResult> EvaluateWithSecondCallAsync(string stage, MediaAsset asset,
        Func<CancellationToken, Task<MediaEvaluationResult>> evaluate, CancellationToken budget)
    {
        var wait = _options.ImageEvaluationSecondCallMilliseconds;
        if (wait <= 0) return await evaluate(budget);
        using var calls = CancellationTokenSource.CreateLinkedTokenSource(budget);
        var first = evaluate(calls.Token);
        if (await Task.WhenAny(first, Task.Delay(wait, calls.Token)) == first || budget.IsCancellationRequested)
        {
            calls.Cancel();
            return await first;
        }
        _logger.LogInformation("Media evaluation second call Stage={Stage} Asset={AssetId} AfterMs={AfterMs}", stage, asset.Id, wait);
        var second = evaluate(calls.Token);
        var winner = await Task.WhenAny(first, second);
        var other = winner == first ? second : first;
        if (!winner.IsCompletedSuccessfully)
        {
            await ((Task)other).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            // Both failed: report the first call, as if there had been no second one.
            return await (other.IsCompletedSuccessfully ? other : first);
        }
        calls.Cancel();
        await ((Task)other).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await winner;
    }

    // Only a hung request or a short transient provider error is repeated here. An open circuit
    // or cooldown would refuse again at once, and a long provider wait belongs to the task retry.
    private static TimeSpan? EvaluationRetryDelay(Exception error) => error switch
    {
        TransientMediaGenerationException { ErrorCode: "MEDIA_CIRCUIT_OPEN" or "MEDIA_PROVIDER_COOLDOWN" } => null,
        TransientMediaGenerationException { RetryAfter: { } after } =>
            after <= TimeSpan.FromSeconds(10) ? (after < TimeSpan.Zero ? TimeSpan.Zero : after) : null,
        TransientMediaGenerationException or TimeoutException or OperationCanceledException => TimeSpan.FromSeconds(1),
        _ => null
    };

    private async Task PrepareSegmentsAsync(StoryScene scene, CancellationToken cancellationToken)
    {
        // Get or create StorySegments for this scene.
        var segments = _segmentService.CreateSegmentsForScene(scene);
        if (segments.Count == 0) return;

        // Persist segments that don't exist yet.
        foreach (var segment in segments)
        {
            var existing = await _unitOfWork.Repository<StorySegment>().FirstOrDefaultAsync(
                x => x.StorySceneId == scene.Id && x.SegmentOrder == segment.SegmentOrder,
                cancellationToken: cancellationToken);
            if (existing is null)
            {
                await _unitOfWork.Repository<StorySegment>().AddAsync(segment, cancellationToken);
            }
        }
        await _unitOfWork.SaveChangesAsync(cancellationToken);

    }

    private async Task EnsureSegmentAudioAsync(
        int jobId, string claimedToken, int storyId, int versionId, MediaContext mediaContext,
        StoryScene scene, StorySegment segment, CancellationToken cancellationToken, int? queuedAssetId = null)
    {
        var asset = queuedAssetId is int id
            ? await FreshAsync<MediaAsset>(id, cancellationToken) ?? throw new InvalidOperationException("STALE_MEDIA_RESULT")
            : await GetOrCreateSegmentAudioAssetAsync(versionId, segment, cancellationToken);
        if (asset.StorySegmentId != segment.Id || asset.StoryVersionId != versionId ||
            (!asset.IsCurrent && (asset.ReplacesMediaAssetId is null || asset.ReplacementResolvedAt.HasValue)))
            throw new InvalidOperationException("STALE_MEDIA_RESULT");
        if (asset.Status == MediaStatus.Ready) return;

        var failureHistory = new List<(string Code, string Reason)>();

        if (asset.AttemptCount >= _assetMaxAttempts) throw new InvalidOperationException("TTS_SEGMENT_RETRY_EXHAUSTED");
        var attempt = asset.AttemptCount;
        try
        {
            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, cancellationToken);
            await StartAssetAttemptAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);

            // Ngân sách TTS chỉ bắt đầu ngay trước lời gọi TTS: bước đạo diễn (nếu có) không được ăn vào thời gian đọc.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var ttsScope = _logger.BeginScope(new Dictionary<string, object>
            {
                ["StoryId"] = storyId, ["MediaJobId"] = jobId, ["SceneId"] = scene.Id,
                ["SegmentId"] = segment.Id, ["AssetId"] = asset.Id, ["Attempt"] = asset.AttemptCount
            });
            _logger.LogInformation("TTS segment started Characters={Characters} ApplicationTimeoutSeconds={ApplicationTimeoutSeconds}",
                segment.TextContent.Length, _options.Audio.ProviderTimeoutSeconds);
            StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia audio;
            (string Direction, string Source)? narration = null;
            try
            {
                var previewFingerprint = NarrationPreviewFingerprint(asset);
                var preview = previewFingerprint is not null;
                if (preview && (!_options.EnableNarrationPreview || !_ttsProvider.SupportsNarrationDirection))
                    throw new PermanentMediaGenerationException("NARRATION_PREVIEW_UNAVAILABLE");
                if (preview && !string.Equals(previewFingerprint, _ttsProvider.ConfigurationFingerprint, StringComparison.Ordinal))
                    throw new PermanentMediaGenerationException("NARRATION_PREVIEW_PROVIDER_CHANGED");
                var offsetsValid = HasValidOffsets(scene, segment);
                if (preview && !offsetsValid)
                    throw new PermanentMediaGenerationException("NARRATION_PREVIEW_SOURCE_MISMATCH");
                var directedJob = !preview && NarrationModeSelection.Read(await FreshAsync<StoryGenerationJob>(jobId, cancellationToken)) == NarrationModeSelection.Directed
                    && _options.EnableNarrationPreview && _ttsProvider.SupportsNarrationDirection;
                if (directedJob && !offsetsValid)
                    _logger.LogWarning("Directed narration skipped due to offset mismatch Job={JobId} Segment={SegmentId}", jobId, segment.Id);
                var plain = !preview && !(directedJob && offsetsValid);
                if (plain && _repeatedSpeech.GetValueOrDefault(segment.TextContent) is { } spoken)
                    audio = spoken;
                else if (!preview && _audioPrefetch?.Take(SegmentClipKey(segment.Id)) is { } prefetched)
                {
                    // Lời gọi trước đã có ngân sách thời gian riêng.
                    var result = await MeasureMediaStageAsync("TtsGeneration", jobId, asset, () => prefetched.WaitAsync(cancellationToken));
                    (audio, narration) = (result.Audio, result.Narration);
                }
                else
                {
                    var useDirection = preview || (directedJob && offsetsValid);
                    narration = useDirection
                        ? await NarrationDirectionForAsync(versionId, scene, segment, cancellationToken)
                        : null;
                    var direction = narration?.Direction;
                    timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Audio.ProviderTimeoutSeconds, 1, 600)));
                    audio = await MeasureMediaStageAsync("TtsGeneration", jobId, asset,
                        () => useDirection
                            ? _ttsProvider.GenerateAsync(segment.TextContent, direction, timeout.Token)
                            : _ttsProvider.GenerateAsync(segment.TextContent, timeout.Token));
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("TTS segment cancelled CancellationSource={CancellationSource}",
                    cancellationToken.IsCancellationRequested ? "WorkerShutdown" : timeout.IsCancellationRequested ? "ApplicationBudget" : "HttpClientTimeout");
                throw;
            }
            timeout.Token.ThrowIfCancellationRequested();

            // Structural quality gate — magic bytes + word timings check.
            var tokens = SsmlTokenizer.Tokenize(segment.TextContent);
            var gateResult = _audioQualityGate.Validate(audio, tokens);
            if (!gateResult.IsPass)
            {
                var reason = gateResult.Reason ?? "AUDIO_QUALITY_GATE_FAILED";
                asset.LastValidationReason = reason;
                asset.ValidationStatus = ValidationStatus.Failed;
                failureHistory.Add(("AUDIO_QUALITY_GATE_FAILED", reason));

                if (IsDeterministicAudioFailure(reason))
                {
                    asset.Status = MediaStatus.ManualReview;
                    throw new InvalidOperationException($"AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE:{reason}");
                }

                asset.Status = MediaStatus.Failed;
                throw new InvalidOperationException("AUDIO_QUALITY_GATE_FAILED");
            }

            if (narration is null) RememberSpeech(segment.TextContent, audio);
            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, cancellationToken);
            var storagePath = $"{storyId}/versions/{versionId}/v{mediaContext.Revision}/audio-s{scene.SceneIndex}-{segment.SegmentOrder}-asset-{asset.Id}-{Guid.NewGuid():N}-a{attempt + 1}{audio.SuggestedExtension}";
            asset.Url = await UploadGeneratedMediaAsync("AudioUpload", jobId, claimedToken, mediaContext.Id, asset,
                storagePath, audio, cancellationToken);
            asset.MimeType = audio.MimeType;
            asset.WordTimings = audio.GetMetadata("wordTimingsJson");
            asset.WordTimingUnavailable = audio.GetMetadata("wordTimingRejected") == "true";
            asset.Provider = audio.GetMetadata("provider") ?? "GoogleCloud";
            asset.Model = audio.GetMetadata("model") ?? "unknown";
            if (_parentMediaScope is not null)
                asset.ValidationResultJson = JsonSerializer.Serialize(new { ttsConfigurationFingerprint = _ttsProvider.ConfigurationFingerprint });
            if (narration is { } used)
                asset.ValidationResultJson = WithNarrationDirectionMetadata(asset.ValidationResultJson, used.Direction, used.Source);
            asset.Status = MediaStatus.Ready;
            asset.ValidationStatus = ValidationStatus.Passed;
            asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
            await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken);
            _logger.LogInformation(
                "Audio ready Story={StoryId} Version={VersionId} Scene={SceneId} Segment={SegmentId} Asset={AssetId} Attempt={Attempt}",
                storyId, versionId, scene.Id, segment.Id, asset.Id, asset.AttemptCount);
            if (asset.WordTimingUnavailable)
                _logger.LogWarning("Narration may skip words, needs listening Story={StoryId} Segment={SegmentId} Asset={AssetId} Coverage={Coverage}",
                    storyId, segment.Id, asset.Id, audio.GetMetadata("wordTimingCoverage"));
            return;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && !IsStale(exception))
        {
            await RecordAssetFailureAsync(jobId, claimedToken, mediaContext.Id, asset, cancellationToken, AudioDeferred(exception));
            throw;
        }

    }

    private static bool IsDeterministicAudioFailure(string reason) =>
        reason.StartsWith("AUDIO_MAGIC_BYTES_INVALID", StringComparison.OrdinalIgnoreCase) ||
        reason.Equals("AUDIO_CONTENT_EMPTY", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("UNRECOGNIZED_AUDIO_HEADER", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("CONTENT_TOO_SHORT", StringComparison.OrdinalIgnoreCase);

    private async Task<MediaAsset> GetOrCreateIllustrationAssetAsync(
        int versionId, StoryScene scene, IllustrationBeat beat, CancellationToken cancellationToken)
    {
        var existing = await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(
            x => x.ParentStoryPackageId == (_parentMediaScope == null ? null : (int?)_parentMediaScope.Id) && x.IllustrationBeatId == beat.Id && x.Type == MediaType.Illustration && x.IsCurrent,
            cancellationToken: cancellationToken);
        if (existing is not null)
        {
            if (existing.StorySceneId != scene.Id || existing.StoryVersionId != versionId)
                throw new InvalidOperationException("INVALID_ILLUSTRATION_BEAT_ASSET");
            return await ReplacementOrCurrentAsync(existing, cancellationToken);
        }
        var asset = new MediaAsset
        {
            StoryVersionId = versionId,
            ParentStoryPackageId = _parentMediaScope?.Id,
            RequestedPackageRevision = _parentMediaScope?.Revision ?? (await FreshAsync<StoryVersion>(versionId, cancellationToken))!.MediaState.MediaPackageRevision,
            StorySceneId = scene.Id,
            IllustrationBeatId = beat.Id,
            SceneIndex = scene.SceneIndex,
            Type = MediaType.Illustration,
            Status = MediaStatus.Queued,
            ValidationStatus = ValidationStatus.Pending
        };
        await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return asset;
    }

    private async Task<MediaAsset> GetOrCreateSegmentAudioAssetAsync(
        int versionId, StorySegment segment, CancellationToken cancellationToken)
    {
        var existing = await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(
            x => x.ParentStoryPackageId == (_parentMediaScope == null ? null : (int?)_parentMediaScope.Id) && x.StorySegmentId == segment.Id && x.Type == MediaType.TtsAudio && x.IsCurrent,
            cancellationToken: cancellationToken);
        if (existing is not null) return await ReplacementOrCurrentAsync(existing, cancellationToken);
        var asset = new MediaAsset
        {
            StoryVersionId = versionId,
            ParentStoryPackageId = _parentMediaScope?.Id,
            RequestedPackageRevision = _parentMediaScope?.Revision ?? (await FreshAsync<StoryVersion>(versionId, cancellationToken))!.MediaState.MediaPackageRevision,
            StorySceneId = segment.StorySceneId,
            StorySegmentId = segment.Id,
            SceneIndex = null,
            Type = MediaType.TtsAudio,
            Status = MediaStatus.Queued,
            ValidationStatus = ValidationStatus.Pending
        };
        await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return asset;
    }

    private async Task FinalizeAsync(
        int jobId, string token, int versionId, int mediaContextId, int sceneCount,
        CancellationToken cancellationToken)
    {
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync((await RequireClaimedJobAsync(jobId, token, cancellationToken)).StoryId, cancellationToken);
            var job = await RequireClaimedJobAsync(jobId, token, cancellationToken);
            await AssertFreshAsync(jobId, token, versionId, mediaContextId, cancellationToken);
            var story = await FreshAsync<Story>(job.StoryId, cancellationToken)
                ?? throw new InvalidOperationException("STORY_NOT_FOUND");
            var readiness = await _readinessService.CheckAsync(versionId, sceneCount, cancellationToken);
            if (!readiness.IsReady)
            {
                _logger.LogWarning("Media package incomplete for version {VersionId}: {Readiness}", versionId, JsonSerializer.Serialize(readiness));
                throw new InvalidOperationException("MEDIA_PACKAGE_INCOMPLETE");
            }
            story.Status = StoryStatus.MediaReview;
            _unitOfWork.Repository<Story>().Update(story);
            // Media của truyện viết tay hoàn tất → lượt đang giữ thành lượt đã trừ (truyện AI đã trừ lúc sinh nội dung).
            if (_tokenQuota != null)
                await StoryPlatform.Application.Features.TokenQuota.Services.TokenQuotaService.ConsumeStoryCreditAsync(_unitOfWork, story.Id, cancellationToken);
            job.Status = GenerationJobStatus.Completed;
            job.Stage = JobStage.MediaCompleted;
            job.CompletedAt = _clock.GetUtcNow().UtcDateTime;
            job.LeaseExpiresAt = null;
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            RotateToken(job);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }

    /// <summary>
    /// Ghép ghi chú của kiểm duyệt viên (ảnh được tạo lại theo mục lỗi) vào PromptFeedback, giữ phần sẵn có.
    /// Ghi chú trống thì trả nguyên đặc tả.
    /// </summary>
    public static SceneSpecification ApplyModeratorFeedback(SceneSpecification spec, string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return spec;
        var text = "MODERATOR REVIEW NOTE (the previous picture was flagged by a human reviewer; change the picture so the issue " +
                   "below no longer appears, and keep everything else about the scene unchanged):\n" + note.Trim();
        return spec.WithFeedback(string.IsNullOrWhiteSpace(spec.PromptFeedback) ? text : spec.PromptFeedback + "\n" + text);
    }
    private static SceneSpecification BuildSpecificationWithFeedback(
        SceneSpecification baseSpec, IReadOnlyList<(string Code, string Reason)> failureHistory)
    {
        if (failureHistory.Count == 0) return baseSpec;
        var sb = new StringBuilder();
        sb.AppendLine("IMPORTANT: Previous generation attempts had the following issues. Please correct them in this attempt:");
        foreach (var (code, reason) in failureHistory)
        {
            sb.AppendLine($"- [{code}] {reason}");
            if (reason == "ILLUSTRATION_CONTAINS_TEXT")
                sb.AppendLine("  The previous picture had writing in it. Leave out every book page, sign, poster, label, banner, screen and speech bubble, " +
                    "or turn it so that its surface is not visible, and show the moment only through faces, poses and scenery.");
        }
        sb.AppendLine();
        sb.AppendLine("STRICT requirements: Apply the corrections above and do not repeat the same mistakes.");
        var corrections = sb.ToString();
        return baseSpec.WithFeedback(string.IsNullOrWhiteSpace(baseSpec.PromptFeedback) ? corrections : baseSpec.PromptFeedback + "\n" + corrections);
    }

    private string BuildValidationResultJson(MediaEvaluationResult? alignment, MediaEvaluationResult safety)
    {
        return JsonSerializer.Serialize(new
        {
            alignmentScore = alignment?.Decision.ToString(),
            alignmentReason = alignment?.Reason,
            safetyScore = safety.Decision.ToString(),
            safetyReason = safety.Reason,
            evaluatedAt = _clock.GetUtcNow().UtcDateTime
        });
    }

    private async Task AssertFreshAsync(
        int jobId, string token, int versionId, int contextId, CancellationToken cancellationToken)
    {
        var job = await RequireClaimedJobAsync(jobId, token, cancellationToken);
        if (job.ParentStoryPackageId.HasValue) { await AssertParentPackageMediaAsync(job, versionId, contextId, cancellationToken); return; }
        await AssertImageTaskClaimAsync(jobId, cancellationToken);
        await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, job.StoryId, versionId, cancellationToken);
        var story = await FreshAsync<Story>(job.StoryId, cancellationToken);
        var version = await FreshAsync<StoryVersion>(versionId, cancellationToken);
        var latestContext = (await _unitOfWork.Repository<MediaContext>().FindAsync(
                x => x.StoryVersionId == versionId, cancellationToken: cancellationToken))
            .OrderByDescending(x => x.Revision).FirstOrDefault();
        if (story?.Status != StoryStatus.MediaProcessing || version is null || !version.IsCurrent ||
            version.StoryId != job.StoryId || job.StoryVersionId != versionId || latestContext is null || latestContext.Id != contextId)
            throw new InvalidOperationException("STALE_MEDIA_RESULT");
        if (job.MediaPackageRevision.HasValue && job.MediaPackageRevision != version.MediaState.MediaPackageRevision ||
            job.MediaContextId.HasValue && job.MediaContextId != contextId)
            throw new InvalidOperationException("STALE_MEDIA_RESULT");
        if (job.ParentJobId is int parentId)
        {
            var parent = await FreshAsync<StoryGenerationJob>(parentId, cancellationToken);
            if (parent?.Status != GenerationJobStatus.Processing || parent.StoryId != job.StoryId || parent.StoryVersionId != versionId ||
                parent.MediaPackageRevision != job.MediaPackageRevision) throw new InvalidOperationException("STALE_MEDIA_RESULT");
        }
        await EnsureMutationPermissionAsync(story!, job.RequestedByUserId ?? story!.AuthorUserId, cancellationToken);
        if (story!.Scope == StoryScope.Parent) await ValidateParentContextAsync(story, versionId, cancellationToken);
        await GrayZoneGate.EnsureCanContinueAsync(_unitOfWork, story!, version!, cancellationToken);
    }

    private async Task AssertHandoffFreshAsync(
        int jobId, string token, int versionId, CancellationToken cancellationToken)
    {
        var job = await RequireClaimedJobAsync(jobId, token, cancellationToken);
        if (job.ParentStoryPackageId.HasValue) { await AssertParentPackageMediaAsync(job, versionId, null, cancellationToken); return; }
        var story = await FreshAsync<Story>(job.StoryId, cancellationToken);
        var version = await FreshAsync<StoryVersion>(versionId, cancellationToken);
        if (story?.Status != StoryStatus.MediaProcessing || version is null || !version.IsCurrent ||
            job.StoryVersionId != versionId)
            throw new InvalidOperationException("STALE_MEDIA_RESULT");
    }

    private async Task<MediaState> LoadStateAsync(int jobId, string token, CancellationToken cancellationToken)
    {
        var job = await RequireClaimedJobAsync(jobId, token, cancellationToken);
        if (!job.StoryVersionId.HasValue) throw new InvalidOperationException("INVALID_MEDIA_HANDOFF");
        var version = await FreshAsync<StoryVersion>(job.StoryVersionId.Value, cancellationToken);
        if (version is null || version.StoryId != job.StoryId || !version.IsCurrent || string.IsNullOrEmpty(version.Content))
            throw new InvalidOperationException("INVALID_MEDIA_HANDOFF");
        var story = await FreshAsync<Story>(job.StoryId, cancellationToken)
                    ?? throw new InvalidOperationException("STORY_NOT_FOUND");
        if (story.Source == StorySource.Manual && job.GenerationRequestId.HasValue)
            throw new InvalidOperationException("INVALID_MEDIA_HANDOFF");

        return new MediaState(job, version, story);
    }

    private async Task<StoryGenerationJob> RequireClaimedJobAsync(
        int jobId, string token, CancellationToken cancellationToken)
    {
        var job = await FreshAsync<StoryGenerationJob>(jobId, cancellationToken);
        if (job is null || job.Status != GenerationJobStatus.Processing || job.ConcurrencyToken != token || job.LeaseExpiresAt.HasValue && job.LeaseExpiresAt <= _clock.GetUtcNow().UtcDateTime)
            throw new InvalidOperationException("STALE_JOB_RESULT");
        return job;
    }

    private async Task UpdateStageAsync(
        int jobId, string claimedToken, JobStage stage, CancellationToken cancellationToken)
    {
        var job = await RequireClaimedJobAsync(jobId, claimedToken, cancellationToken);
        job.Stage = stage;
        job.LeaseExpiresAt = _clock.GetUtcNow().UtcDateTime.Add(_jobLease);
        _unitOfWork.Repository<StoryGenerationJob>().Update(job);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private static void ValidatePersistedScenes(string content, IReadOnlyList<StoryScene> scenes)
    {
        var ordered = scenes.OrderBy(x => x.SceneIndex).ToArray();
        var contentPosition = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            var scene = ordered[i];
            if (scene.SceneIndex != i || scene.TextRangeStart != contentPosition || scene.TextRangeEnd > content.Length ||
                scene.TextRangeEnd <= scene.TextRangeStart ||
                content[scene.TextRangeStart..scene.TextRangeEnd] != scene.SceneText)
                throw new InvalidOperationException("INVALID_PERSISTED_SCENE_COVERAGE");
            contentPosition = scene.TextRangeEnd;
        }
        if (contentPosition != content.Length) throw new InvalidOperationException("INVALID_PERSISTED_SCENE_COVERAGE");
    }

    private async Task<Story> LoadAuthorizedStoryAsync(int userId, int storyId, CancellationToken cancellationToken)
    {
        var story = await FreshAsync<Story>(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        await MediaStoryAccess.AuthorizeAuthorAsync(_unitOfWork, _supervision, story, userId, cancellationToken);
        return story;
    }

    private static string PublicErrorCode(Exception exception)
    {
        if (FindBoundaryException(exception) is { } boundary) return boundary.ErrorCode;
        if (FindPrivacyException(exception) is { } privacy) return privacy.ErrorCode;
        if (exception is TransientMediaGenerationException transient) return transient.ErrorCode;
        var permanent = FindPermanentException(exception);
        if (permanent is not null) return permanent.ErrorCode;
        var unwrapped = UnwrapException(exception);
        return unwrapped.Message switch
        {
            "STORY_ARCHIVED" => "STORY_ARCHIVED",
            "STALE_MEDIA_RESULT" or "STALE_MEDIA_HANDOFF" or "STALE_JOB_RESULT" or
            "CONCURRENT_CLAIM_DETECTED" or "DUPLICATE_ACTIVE_JOB" => "STALE_MEDIA_RESULT",
            "IMAGE_ALIGNMENT_FAILED" or "IMAGE_SAFETY_FAILED" or
            "ILLUSTRATION_RETRY_EXHAUSTED" => "ILLUSTRATION_RETRY_EXHAUSTED",
            "TTS_SEGMENT_RETRY_EXHAUSTED" => "TTS_RETRY_EXHAUSTED",
            _ when unwrapped.Message.StartsWith("TTS_SEGMENT_RETRY_EXHAUSTED") => "TTS_RETRY_EXHAUSTED",
            "AUDIO_QUALITY_GATE_FAILED" => "AUDIO_QUALITY_GATE_FAILED",
            _ when unwrapped.Message.StartsWith("AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE", StringComparison.Ordinal) => "AUDIO_QUALITY_GATE_FAILED",
            "INTERACTION_BOUNDARY_UNRESOLVED" => "INTERACTION_BOUNDARY_UNRESOLVED",
            "INTERACTION_SCENE_UNRESOLVED" => "INTERACTION_SCENE_UNRESOLVED",
            "LISTENING_AUDIO_RETRY_EXHAUSTED" => "LISTENING_AUDIO_RETRY_EXHAUSTED",
            "VOCABULARY_AUDIO_RETRY_EXHAUSTED" => "VOCABULARY_AUDIO_RETRY_EXHAUSTED",
            "MEDIA_PACKAGE_INCOMPLETE" or "PACKAGE_MEDIA_INCOMPLETE" => "MEDIA_PACKAGE_INCOMPLETE",
            "INVALID_MEDIA_HANDOFF" => "INVALID_MEDIA_HANDOFF",
            _ when unwrapped is TimeoutException or OperationCanceledException => "MEDIA_PROVIDER_TIMEOUT",
            _ => "MEDIA_GENERATION_FAILED"
        };
    }

    private static bool IsPermanentFailure(Exception exception)
    {
        if (FindBoundaryException(exception) is not null) return true;
        if (FindPrivacyException(exception) is not null) return true;
        if (FindPermanentException(exception) is not null) return true;
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message is
                "INVALID_MEDIA_HANDOFF" or "INVALID_PERSISTED_SCENE_COVERAGE" or
                "INVALID_PERSISTED_ILLUSTRATION_BEATS" or "INVALID_ILLUSTRATION_BEAT_ASSET" or
                "SCENE_COVERAGE_EMPTY" or "INVALID_SCENE_ORDER" or "UNKNOWN_SCENE_BLOCK" or
                "NON_CONTIGUOUS_SCENE_BLOCKS" or "SCENE_TEXT_NOT_CANONICAL" or
                "INCOMPLETE_OR_OVERLAPPING_SCENE_COVERAGE" or
                "INTERACTION_BOUNDARY_UNRESOLVED" or
                "INTERACTION_SCENE_UNRESOLVED" or
                "LISTENING_AUDIO_RETRY_EXHAUSTED" or
                "IMAGE_ALIGNMENT_FAILED" or "IMAGE_SAFETY_FAILED" or
                "MEDIA_EVALUATOR_NOT_CONFIGURED" or
                "STALE_MEDIA_HANDOFF" or "DUPLICATE_ACTIVE_JOB" or
                "STORY_NOT_FOUND")
            {
                return true;
            }
            if (current.Message.StartsWith("AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE", StringComparison.Ordinal) ||
                current.Message.StartsWith("TTS_SEGMENT_RETRY_EXHAUSTED", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static MediaProviderContextException? FindBoundaryException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is MediaProviderContextException boundary) return boundary;
        return null;
    }

    private static MediaProviderPrivacyException? FindPrivacyException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is MediaProviderPrivacyException privacy) return privacy;
        return null;
    }

    private static PermanentMediaGenerationException? FindPermanentException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is PermanentMediaGenerationException permanent) return permanent;
        return null;
    }

    private static bool IsStale(Exception exception)
    {
        var unwrapped = UnwrapException(exception);
        return unwrapped.Message is
            "STALE_MEDIA_RESULT" or "STALE_MEDIA_HANDOFF" or "STALE_JOB_RESULT" or
            "STORY_ARCHIVED" or "CONCURRENT_CLAIM_DETECTED" or "DUPLICATE_ACTIVE_JOB";
    }

    private static Exception UnwrapException(Exception exception)
    {
        // knownCodes holds exact-string markers. Prefixed-message markers
        // (AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE:..., TTS_SEGMENT_RETRY_EXHAUSTED:...)
        // are also intentionally kept as permanent markers; callers pattern-match
        // on the prefix via StartsWith so we do not unwrap them either.
        var knownCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "STORY_ARCHIVED", "STALE_MEDIA_RESULT", "STALE_MEDIA_HANDOFF", "STALE_JOB_RESULT",
            "CONCURRENT_CLAIM_DETECTED", "DUPLICATE_ACTIVE_JOB",
            "ILLUSTRATION_RETRY_EXHAUSTED", "TTS_SEGMENT_RETRY_EXHAUSTED",
            "MEDIA_PACKAGE_INCOMPLETE", "INVALID_PERSISTED_SCENE_COVERAGE",
            "INTERACTION_BOUNDARY_UNRESOLVED",
            "INTERACTION_SCENE_UNRESOLVED", "LISTENING_AUDIO_RETRY_EXHAUSTED",
            "INVALID_MEDIA_HANDOFF", "STORY_NOT_FOUND"
        };
        var current = exception;
        while (current is TargetInvocationException { InnerException: not null } ||
               current is AggregateException { InnerException: not null })
        {
            current = current.InnerException!;
        }
        // The deterministic/retry-exhausted markers carry their root cause as a suffix
        // (e.g. "AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE:UNRECOGNIZED_AUDIO_HEADER"),
        // so we keep the original exception and do not peek inside.
        if (current is InvalidOperationException &&
            current.InnerException is not null &&
            !knownCodes.Contains(current.Message) &&
            !current.Message.StartsWith("AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE", StringComparison.Ordinal) &&
            !current.Message.StartsWith("TTS_SEGMENT_RETRY_EXHAUSTED", StringComparison.Ordinal))
        {
            current = current.InnerException;
        }
        return current;
    }

    private void RotateToken(StoryGenerationJob job)
    {
        // Attach using the observed token, then copy the new value even if another instance is tracked.
        _unitOfWork.Repository<StoryGenerationJob>().Update(job);
        job.ConcurrencyToken = Guid.NewGuid().ToString("N");
        _unitOfWork.Repository<StoryGenerationJob>().Update(job);
    }
    private sealed record MediaState(StoryGenerationJob Job, StoryVersion Version, Story Story);
}
