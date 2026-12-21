using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private const int NarrationPreviewVersion = 1;
    private static readonly TimeSpan NarrationDirectorBudget = TimeSpan.FromSeconds(30);

    /// <summary>Hướng dẫn cách kể theo cảnh cho bản nghe thử: vị trí cảnh trong truyện, cảm xúc và lời thoại của đoạn.</summary>
    /// <remarks>Khi bật đạo diễn AI (thử nghiệm) thì hỏi Gemini trước; lỗi hoặc chỉ đạo không dùng được thì về luật tất định.
    /// Source là "ai" hoặc "rule", lưu trên audio nghe thử để so sánh.</remarks>
    private async Task<(string Direction, string Source)> NarrationDirectionForAsync(
        int versionId, StoryScene scene, StorySegment segment, CancellationToken ct)
    {
        var indexes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct))
            .Select(x => x.SceneIndex).ToList();
        var isFirst = indexes.Count == 0 || scene.SceneIndex <= indexes.Min();
        var isLast = indexes.Count > 0 && scene.SceneIndex >= indexes.Max();
        return await NarrationDirectionForAsync(scene, segment, isFirst, isLast, ct);
    }

    // Không đọc DB nên gọi được từ nhiều câu cùng lúc.
    private async Task<(string Direction, string Source)> NarrationDirectionForAsync(
        StoryScene scene, StorySegment segment, bool isFirst, bool isLast, CancellationToken ct)
    {
        if (_options.EnableAiNarrationDirector && _narrationDirector is not null)
        {
            try
            {
                // Ngân sách riêng để bản nghe thử không chờ đạo diễn quá lâu; hết giờ thì dùng luật.
                using var directorBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                directorBudget.CancelAfter(NarrationDirectorBudget);
                var plan = await _narrationDirector.DirectAsync(
                    new NarrationDirectorRequest(segment.TextContent, scene.SceneText, isFirst, isLast), directorBudget.Token);
                var aiDirection = plan is null ? null : NarrationDirection.FromPlan(plan, segment.TextContent, isFirst, isLast);
                if (aiDirection is not null) return (aiDirection, "ai");
                _logger.LogInformation("AI narration director gave no usable plan; using rule direction");
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("AI narration director unavailable ({ErrorType}); using rule direction", error.GetType().Name);
            }
        }

        return (NarrationDirection.ForScene(segment.TextContent, scene.SceneText, isFirst, isLast), "rule");
    }

    /// <summary>Giữ các khóa nhận diện bản nghe thử (nếu có) và thêm chỉ dẫn đã dùng cùng nguồn của nó.</summary>
    private static string WithNarrationDirectionMetadata(string? existingJson, string direction, string source)
    {
        System.Text.Json.Nodes.JsonObject node;
        try
        {
            node = string.IsNullOrWhiteSpace(existingJson)
                ? new()
                : System.Text.Json.Nodes.JsonNode.Parse(existingJson) as System.Text.Json.Nodes.JsonObject ?? new();
        }
        catch (JsonException)
        {
            node = new();
        }
        node["narrationDirectionSource"] = source;
        node["narrationDirection"] = direction;
        return node.ToJsonString();
    }

    private static string? NarrationDirectionSourceOf(MediaAsset? asset)
    {
        if (asset is not { Type: MediaType.TtsAudio, ValidationResultJson: { } json } || string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var metadata = JsonDocument.Parse(json);
            var root = metadata.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("narrationDirectionSource", out var source) &&
                source.ValueKind == JsonValueKind.String)
            {
                var value = source.GetString();
                if (value is "ai" or "rule") return value;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private bool CanPreviewNarration(Story story, StoryVersion version, MediaAsset? audio) =>
        _options.EnableNarrationPreview && _ttsProvider.SupportsNarrationDirection &&
        !string.IsNullOrWhiteSpace(_ttsProvider.ConfigurationFingerprint) &&
        story.Status == StoryStatus.MediaReview && !MediaPackageConfirmation.IsConfirmed(version) &&
        audio is { Type: MediaType.TtsAudio, Status: MediaStatus.Ready, Source: MediaAssetSource.AiGenerated, ParentStoryPackageId: null };

    private static string? NarrationPreviewFingerprint(MediaAsset? asset)
    {
        if (asset is not { Type: MediaType.TtsAudio, ReplacesMediaAssetId: not null, ParentStoryPackageId: null, ValidationResultJson: { } json })
            return null;

        try
        {
            using var metadata = JsonDocument.Parse(json);
            var root = metadata.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                   root.TryGetProperty("narrationPreviewVersion", out var version) &&
                   version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var schemaVersion) &&
                   schemaVersion == NarrationPreviewVersion &&
                   root.TryGetProperty("previewProviderFingerprint", out var fingerprint) && fingerprint.ValueKind == JsonValueKind.String
                ? fingerprint.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task<T?> FreshAsync<T>(int id, CancellationToken ct) where T : BaseEntity =>
        _unitOfWork.Repository<T>().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken: ct);

    private async Task RollbackMediaAsync(CancellationToken ct)
    {
        try { await _unitOfWork.RollbackTransactionAsync(ct); }
        finally { _unitOfWork.DiscardTrackedChanges(); }
    }

    private async Task RecordAssetFailureAsync(int jobId, string token, int contextId, MediaAsset asset, CancellationToken ct,
        bool providerDeferred = false)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            var job = await RequireClaimedJobAsync(jobId, token, ct);
            await _unitOfWork.AcquireTransactionLockAsync(job.StoryId, ct);
            await AssertFreshAsync(jobId, token, asset.StoryVersionId, contextId, ct);
            var fresh = await FreshAsync<MediaAsset>(asset.Id, ct) ?? throw new InvalidOperationException("STALE_MEDIA_RESULT");
            // A provider cooldown or quota rejection produced no image. Keep the attempt budget for a real generation.
            if (providerDeferred && fresh.AttemptCount > 0) fresh.AttemptCount--;
            fresh.Status = providerDeferred ? MediaStatus.Queued :
                fresh.AttemptCount >= _assetMaxAttempts || asset.Status == MediaStatus.ManualReview ? MediaStatus.ManualReview : MediaStatus.Failed;
            fresh.ValidationStatus = asset.ValidationStatus;
            fresh.LastValidationReason = asset.LastValidationReason is { Length: > 500 } reason ? reason[..500] : asset.LastValidationReason;
            fresh.ValidationResultJson = asset.ValidationResultJson;
            _unitOfWork.Repository<MediaAsset>().Update(fresh);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }
    private async Task StartAssetAttemptAsync(int jobId, string token, int contextId, MediaAsset asset, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            var job = await RequireClaimedJobAsync(jobId, token, ct);
            await _unitOfWork.AcquireTransactionLockAsync(job.StoryId, ct);
            await AssertFreshAsync(jobId, token, asset.StoryVersionId, contextId, ct);
            asset.Status = MediaStatus.Processing;
            asset.AttemptCount++;
            if (_claimedImageTask is { } claim)
            {
                var task = await FreshAsync<MediaAssetGenerationTask>(claim.Id, ct) ?? throw new InvalidOperationException("STALE_JOB_RESULT");
                task.LeaseExpiresAt = _clock.GetUtcNow().UtcDateTime.Add(_jobLease);
                _unitOfWork.Repository<MediaAssetGenerationTask>().Update(task);
            }
            else
            {
                job.LeaseExpiresAt = _clock.GetUtcNow().UtcDateTime.Add(_jobLease);
                _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            }
            _unitOfWork.Repository<MediaAsset>().Update(asset);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }
    private async Task<MediaAsset> ReplacementOrCurrentAsync(MediaAsset current, CancellationToken ct) =>
        await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(x => x.ParentStoryPackageId == null && x.ReplacesMediaAssetId == current.Id &&
            !x.IsCurrent && x.ReplacementResolvedAt == null, cancellationToken: ct) ?? current;

    private async Task EnsureNoPendingReplacementAsync(int versionId, CancellationToken ct)
    {
        if (await _unitOfWork.Repository<MediaAsset>().ExistsAsync(x => x.ParentStoryPackageId == null && x.StoryVersionId == versionId &&
            x.ReplacesMediaAssetId != null && !x.IsCurrent && x.ReplacementResolvedAt == null, ct))
            throw new ConflictException("MEDIA_REPLACEMENT_UNRESOLVED");
    }

    private Task PersistReadyAssetAsync(int jobId, string token, int contextId, MediaAsset asset, CancellationToken ct) =>
        MeasureMediaStageAsync("PersistReadyAsset", jobId, asset, async () =>
        {
            await PersistReadyAssetCoreAsync(jobId, token, contextId, asset, ct);
            return true;
        });

    private async Task PersistReadyAssetCoreAsync(int jobId, string token, int contextId, MediaAsset asset, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            var job = await RequireClaimedJobAsync(jobId, token, ct);
            await _unitOfWork.AcquireTransactionLockAsync(job.StoryId, ct);
            await AssertFreshAsync(jobId, token, asset.StoryVersionId, contextId, ct);
            if (asset.ReplacesMediaAssetId is int oldId)
            {
                var candidate = await FreshAsync<MediaAsset>(asset.Id, ct);
                var previous = await FreshAsync<MediaAsset>(oldId, ct);
                if (candidate is null || candidate.ReplacementResolvedAt.HasValue ||
                    candidate.RequestedPackageRevision != job.MediaPackageRevision || previous?.IsCurrent != true ||
                    previous.StoryVersionId != asset.StoryVersionId || previous.Type != asset.Type ||
                    previous.IllustrationBeatId != asset.IllustrationBeatId || previous.StorySegmentId != asset.StorySegmentId)
                    throw new InvalidOperationException("STALE_MEDIA_RESULT");
                previous.IsCurrent = false;
                _unitOfWork.Repository<MediaAsset>().Update(previous);
                if (previous.Type == MediaType.Illustration)
                    await InvalidateListeningHotspotsAsync(previous.StoryVersionId, previous.Id, ct);
                // Release the filtered unique key before selecting its replacement, in one transaction.
                await _unitOfWork.SaveChangesAsync(ct);
                asset.IsCurrent = true;
                asset.ReplacementResolvedAt = _clock.GetUtcNow().UtcDateTime;
            }
            _unitOfWork.Repository<MediaAsset>().Update(asset);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }

    private static string CommandHash(object command) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command))));

    private async Task<bool> ReplayMediaCommandAsync(int userId, int storyId, int versionId, string operationId, string hash, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(operationId) || operationId.Length > 100) throw new BadRequestException("MEDIA_OPERATION_ID_REQUIRED");
        var receipt = await _unitOfWork.Repository<StoryAuthoringOperation>().FirstOrDefaultAsync(x =>
            x.StoryId == storyId && x.OperationId == operationId, cancellationToken: ct);
        if (receipt is null) return false;
        if (receipt.ActorUserId != userId || receipt.StoryVersionId != versionId || receipt.RequestHash != hash)
            throw new ConflictException("MEDIA_OPERATION_ID_CONFLICT");
        return true;
    }

    private Task<StoryAuthoringOperation> SaveMediaReceiptAsync(int userId, int storyId, int versionId, string operationId,
        string kind, string hash, int revision, CancellationToken ct) => _unitOfWork.Repository<StoryAuthoringOperation>().AddAsync(new()
        {
            StoryId = storyId, StoryVersionId = versionId, ActorUserId = userId, Kind = kind,
            OperationId = operationId, RequestHash = hash, OperationResponseJson = JsonSerializer.Serialize(new { packageRevision = revision })
        }, ct);

    private async Task RegenerateAsync(int userId, int storyId, int targetId, MediaType type, RegenerateMediaRequest input,
        CancellationToken ct, int? findingId = null)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, ct);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
            await EnsureMutationPermissionAsync(story, userId, ct);
            if (findingId.HasValue) EnsureFindingAuthor(story);
            else await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, null, ct);
            var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent, cancellationToken: ct)
                ?? throw (findingId.HasValue ? AiFixErrors.Conflict(AiFixErrors.RevisionRequired) : new ConflictException("INVALID_MEDIA_HANDOFF"));
            var kind = type == MediaType.Illustration ? "media-regenerate-image" : "media-regenerate-audio";
            var hash = findingId.HasValue ? CommandHash(new { kind, targetId, input, findingId }) : CommandHash(new { kind, targetId, input });
            if (await ReplayMediaCommandAsync(userId, storyId, version.Id, input.OperationId, hash, ct))
            {
                await _unitOfWork.CommitTransactionAsync(ct);
                return;
            }
            ModerationReviewFinding? finding = null;
            if (findingId.HasValue)
            {
                finding = await ValidateImageFindingAsync(story, version, findingId.Value, targetId, ct);
                await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, version.Id, ct);
            }
            if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) throw new ConflictException("MEDIA_REGENERATION_NOT_ALLOWED");
            if (input.StoryVersionId != version.Id || input.PackageRevision != version.MediaState.MediaPackageRevision ||
                input.ExpectedConfirmed is null || input.ExpectedConfirmed != MediaPackageConfirmation.IsConfirmed(version))
                throw new ConflictException("STALE_MEDIA_PACKAGE");
            await EnsureNoActiveJobAsync(storyId, ct);
            await EnsureNoPendingReplacementAsync(version.Id, ct);
            await ValidateParentContextAsync(story, version.Id, ct);
            if (finding is null)
            {
                var regeneration = await StoryRegenerationLimits.GetUsageAsync(_unitOfWork, _planSettings, storyId, ct);
                StoryRegenerationLimits.EnsureAvailable(
                    type == MediaType.Illustration ? regeneration.Images : regeneration.Audio,
                    type == MediaType.Illustration ? "ảnh" : "audio");
            }
            await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, ct);
            var parent = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.StoryId == storyId &&
                x.StoryVersionId == version.Id && x.Operation == GenerationJobOperation.GenerateMediaPackage, cancellationToken: ct)
                ?? throw new NotFoundException("Media job", storyId);
            var current = await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(x => x.ParentStoryPackageId == null && x.StoryVersionId == version.Id &&
                x.IsCurrent && x.Type == type && (type == MediaType.Illustration ? x.IllustrationBeatId == targetId : x.StorySegmentId == targetId), cancellationToken: ct)
                ?? throw new NotFoundException("Media asset", targetId);
            var scene = current.StorySceneId.HasValue ? await FreshAsync<StoryScene>(current.StorySceneId.Value, ct) : null;
            if (scene?.StoryVersionId != version.Id || current.Status != MediaStatus.Ready) throw new ConflictException("MEDIA_NOT_IN_CURRENT_VERSION");
            if (input.NarrationPreview && !CanPreviewNarration(story, version, current))
                throw new ConflictException("NARRATION_PREVIEW_UNAVAILABLE");
            MediaPackageConfirmation.Invalidate(version);
            _unitOfWork.Repository<StoryVersion>().Update(version);
            await _unitOfWork.Repository<MediaAsset>().AddAsync(new()
            {
                StoryVersionId = version.Id, StorySceneId = current.StorySceneId, IllustrationBeatId = current.IllustrationBeatId,
                StorySegmentId = current.StorySegmentId, SceneIndex = current.SceneIndex, Type = type, IsCurrent = false,
                ModerationFindingId = finding?.Id, RegenerationFeedback = finding?.Note,
                ReplacesMediaAssetId = current.Id, RequestedPackageRevision = version.MediaState.MediaPackageRevision,
                ValidationResultJson = input.NarrationPreview ? JsonSerializer.Serialize(new
                {
                    narrationPreviewVersion = NarrationPreviewVersion,
                    previewProviderFingerprint = _ttsProvider.ConfigurationFingerprint
                }) : null
            }, ct);
            parent.RequestedByUserId = userId;
            parent.Status = GenerationJobStatus.Pending;
            parent.Stage = JobStage.MediaPending;
            parent.MediaContextId = null;
            parent.MediaPackageRevision = version.MediaState.MediaPackageRevision;
            parent.AttemptNo = 0;
            parent.NextAttemptAt = null;
            parent.LeaseExpiresAt = null;
            parent.CompletedAt = null;
            parent.ErrorCode = null;
            _unitOfWork.Repository<StoryGenerationJob>().Update(parent);
            RotateToken(parent);
            story.Status = StoryStatus.MediaProcessing;
            _unitOfWork.Repository<Story>().Update(story);
            await SaveMediaReceiptAsync(userId, storyId, version.Id, input.OperationId, kind, hash, version.MediaState.MediaPackageRevision, ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }

    public async Task<MediaGenerationProgress> KeepCurrentAsync(int userId, int storyId, int candidateAssetId, KeepCurrentMediaRequest input, CancellationToken ct = default)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, ct);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
            await EnsureMutationPermissionAsync(story, userId, ct);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, null, ct);
            var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent, cancellationToken: ct)
                ?? throw new ConflictException("INVALID_MEDIA_HANDOFF");
            var hash = CommandHash(new { kind = "media-keep-current", candidateAssetId, input });
            if (!await ReplayMediaCommandAsync(userId, storyId, version.Id, input.OperationId, hash, ct))
            {
                if (input.StoryVersionId != version.Id || input.PackageRevision != version.MediaState.MediaPackageRevision)
                    throw new ConflictException("STALE_MEDIA_PACKAGE");
                await EnsureNoActiveJobAsync(storyId, ct);
                await ValidateParentContextAsync(story, version.Id, ct);
                var candidate = await FreshAsync<MediaAsset>(candidateAssetId, ct);
                if (candidate is null || candidate.StoryVersionId != version.Id || candidate.ParentStoryPackageId.HasValue ||
                    candidate.ReplacesMediaAssetId is null || candidate.RequestedPackageRevision != input.PackageRevision)
                    throw new ConflictException("MEDIA_REPLACEMENT_NOT_FAILED");
                var discardPreview = candidate.IsCurrent && candidate.Status == MediaStatus.Ready &&
                    NarrationPreviewFingerprint(candidate) is not null && story.Status == StoryStatus.MediaReview &&
                    !MediaPackageConfirmation.IsConfirmed(version);
                var discardFailure = !candidate.IsCurrent && !candidate.ReplacementResolvedAt.HasValue &&
                    candidate.Status is MediaStatus.Failed or MediaStatus.ManualReview;
                if (!discardPreview && !discardFailure) throw new ConflictException("MEDIA_REPLACEMENT_NOT_FAILED");
                var previous = await FreshAsync<MediaAsset>(candidate.ReplacesMediaAssetId.Value, ct);
                if (previous is null || previous.IsCurrent == discardPreview || previous.Status != MediaStatus.Ready ||
                    previous.StoryVersionId != version.Id || previous.ParentStoryPackageId.HasValue ||
                    previous.Type != candidate.Type || previous.StorySegmentId != candidate.StorySegmentId ||
                    previous.IllustrationBeatId != candidate.IllustrationBeatId)
                    throw new ConflictException("MEDIA_PREVIOUS_ASSET_UNAVAILABLE");
                candidate.IsCurrent = false;
                candidate.ReplacementResolvedAt = _clock.GetUtcNow().UtcDateTime;
                _unitOfWork.Repository<MediaAsset>().Update(candidate);
                await _unitOfWork.SaveChangesAsync(ct);
                if (discardPreview)
                {
                    previous.IsCurrent = true;
                    _unitOfWork.Repository<MediaAsset>().Update(previous);
                    // Invalidate any confirmation in flight for the preview that was just discarded.
                    MediaPackageConfirmation.Invalidate(version);
                    _unitOfWork.Repository<StoryVersion>().Update(version);
                    await _unitOfWork.SaveChangesAsync(ct);
                }
                if (!(await _readinessService.CheckAsync(version.Id, null, ct)).IsReady) throw new ConflictException("MEDIA_PACKAGE_INCOMPLETE");
                var parent = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(x => x.StoryVersionId == version.Id &&
                    x.Operation == GenerationJobOperation.GenerateMediaPackage, cancellationToken: ct) ?? throw new ConflictException("INVALID_MEDIA_HANDOFF");
                parent.Status = GenerationJobStatus.Completed;
                parent.Stage = JobStage.MediaCompleted;
                parent.CompletedAt = _clock.GetUtcNow().UtcDateTime;
                parent.ErrorCode = null;
                parent.FallbackMessage = null;
                if (discardPreview) parent.MediaPackageRevision = version.MediaState.MediaPackageRevision;
                _unitOfWork.Repository<StoryGenerationJob>().Update(parent);
                RotateToken(parent);
                story.Status = StoryStatus.MediaReview;
                _unitOfWork.Repository<Story>().Update(story);
                await SaveMediaReceiptAsync(userId, storyId, version.Id, input.OperationId, "media-keep-current", hash, version.MediaState.MediaPackageRevision, ct);
            }
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
        return await GetProgressAsync(userId, storyId, ct);
    }
}
