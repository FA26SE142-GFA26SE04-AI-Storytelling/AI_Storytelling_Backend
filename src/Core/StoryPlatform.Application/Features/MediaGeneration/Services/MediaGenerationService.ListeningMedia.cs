using System.Text;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

// Media của tương tác lúc nghe.
public sealed partial class MediaGenerationService
{
    private Task<IReadOnlyList<ListeningInteraction>> LoadListeningInteractionsAsync(int versionId, CancellationToken ct) =>
        _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.StoryVersionId == versionId && x.ParentStoryPackageId == (_parentMediaScope == null ? null : (int?)_parentMediaScope.Id) && !x.IsDeleted, cancellationToken: ct);

    private async Task<IReadOnlyList<ListeningInteractionOption>> LoadListeningOptionsAsync(
        IReadOnlyList<ListeningInteraction> interactions, CancellationToken ct)
    {
        var ids = interactions.Select(x => x.Id).ToList();
        if (ids.Count == 0) return [];
        return await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
            x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
    }

    // Gắn lại sau mỗi lần claim để phục hồi được job bị ngắt.
    private async Task BindListeningInteractionsAsync(
        MediaState state, string claimedToken, MediaContext mediaContext, IReadOnlyList<StoryScene> scenes,
        CancellationToken ct)
    {
        var interactions = await LoadListeningInteractionsAsync(state.Version.Id, ct);
        if (interactions.Count == 0) return;
        var sceneIds = ListeningInteractionSceneBinder.Bind(scenes, interactions);
        var changed = interactions.Where(x => x.StorySceneId != sceneIds[x.Id]).ToArray();
        if (changed.Length == 0) return;
        await AssertFreshAsync(state.Job.Id, claimedToken, state.Version.Id, mediaContext.Id, ct);
        foreach (var interaction in changed)
        {
            interaction.StorySceneId = sceneIds[interaction.Id];
            _unitOfWork.Repository<ListeningInteraction>().Update(interaction);
        }
        await _unitOfWork.SaveChangesAsync(ct);
    }

    // Nhánh TTS đọc mọi câu tương tác sau audio truyện và từ vựng.
    private async Task EnsureListeningAudioAsync(
        int jobId, string claimedToken, int storyId, int versionId, MediaContext mediaContext, CancellationToken ct,
        Dictionary<string, Func<Task>>? work = null)
    {
        var interactions = await LoadListeningInteractionsAsync(versionId, ct);
        if (interactions.Count == 0) return;
        var options = await LoadListeningOptionsAsync(interactions, ct);
        foreach (var interaction in interactions.OrderBy(x => x.AnchorOffset))
            foreach (var part in ListeningAudioParts.For(interaction, options))
            {
                Task Consume() => EnsureListeningAudioPartAsync(jobId, claimedToken, storyId, versionId, mediaContext, interaction, part, ct);
                if (work is null) await Consume();
                else work.Add(ListeningClipKey(interaction.Id, part), Consume);
            }
    }

    private async Task EnsureListeningAudioPartAsync(
        int jobId, string claimedToken, int storyId, int versionId, MediaContext mediaContext,
        ListeningInteraction interaction, ListeningAudioPart part, CancellationToken ct)
    {
        var asset = await GetOrCreateClaimedListeningAssetAsync(jobId, claimedToken, versionId, mediaContext.Id,
            () => GetOrCreateListeningAudioAssetAsync(versionId, interaction.Id, part, ct), ct);
        if (ListeningMediaRequirements.IsUsable(asset)) return;
        if (asset.Status == MediaStatus.ManualReview || asset.AttemptCount >= _assetMaxAttempts)
            throw new InvalidOperationException("LISTENING_AUDIO_RETRY_EXHAUSTED");
        var attempt = asset.AttemptCount;
        var needsWordTimings = ListeningAudioParts.NeedsWordTimings(interaction.Type, part.OptionId, part.PartKey);
        try
        {
            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, ct);
            if (TryGetCrossStoryAudio(part.Text, needsWordTimings, out var cached))
            {
                asset.Url = cached.Url;
                asset.MimeType = cached.MimeType;
                asset.WordTimings = needsWordTimings ? cached.WordTimings : null;
                asset.WordTimingUnavailable = false;
                asset.Provider = cached.Provider;
                asset.Model = cached.Model;
                asset.ValidationResultJson = BuildSpeechValidationMetadata(part.Text, _ttsProvider.ConfigurationFingerprint);
                asset.Status = MediaStatus.Ready;
                asset.ValidationStatus = ValidationStatus.Passed;
                asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
                await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, ct);
                return;
            }
            await StartAssetAttemptAsync(jobId, claimedToken, mediaContext.Id, asset, ct);

            var audio = await MeasureMediaStageAsync("ListeningTtsGeneration", jobId, asset,
                () => TakeSpeechAsync(ListeningClipKey(interaction.Id, part), part.Text, ct));

            var gateResult = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(part.Text));
            if (!gateResult.IsPass)
            {
                var reason = gateResult.Reason ?? "AUDIO_QUALITY_GATE_FAILED";
                asset.LastValidationReason = reason;
                asset.ValidationStatus = ValidationStatus.Failed;
                if (IsDeterministicAudioFailure(reason))
                {
                    asset.Status = MediaStatus.ManualReview;
                    throw new InvalidOperationException($"AUDIO_QUALITY_GATE_DETERMINISTIC_FAILURE:{reason}");
                }
                asset.Status = MediaStatus.Failed;
                throw new InvalidOperationException("AUDIO_QUALITY_GATE_FAILED");
            }
            RememberSpeech(part.Text, audio);

            await AssertFreshAsync(jobId, claimedToken, versionId, mediaContext.Id, ct);
            var owner = part.OptionId is int optionId ? $"o{optionId}" : "i";
            var storagePartKey = part.PartKey.Replace(':', '-');
            var storagePath = $"{storyId}/versions/{versionId}/v{mediaContext.Revision}/listening-{interaction.Id}-{owner}-{storagePartKey}-asset-{asset.Id}-{Guid.NewGuid():N}-a{attempt + 1}{audio.SuggestedExtension}";
            asset.Url = await UploadGeneratedMediaAsync("ListeningAudioUpload", jobId, claimedToken, mediaContext.Id, asset,
                storagePath, audio, ct);
            asset.MimeType = audio.MimeType;
            // Chỉ phần cấp tương tác mà bé nhìn chữ theo giọng đọc mới cần mốc từng chữ (không phải audio đáp án);
            // nhà cung cấp không có mốc thì để trống.
            asset.WordTimings = needsWordTimings ? audio.GetMetadata("wordTimingsJson") : null;
            asset.WordTimingUnavailable = needsWordTimings && audio.GetMetadata("wordTimingRejected") == "true";
            asset.Provider = audio.GetMetadata("provider") ?? "GoogleCloud";
            asset.Model = audio.GetMetadata("model") ?? "unknown";
            asset.ValidationResultJson = BuildSpeechValidationMetadata(part.Text, _ttsProvider.ConfigurationFingerprint);
            asset.Status = MediaStatus.Ready;
            asset.ValidationStatus = ValidationStatus.Passed;
            asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
            await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, ct);
            RememberUploadedSpeechAsset(part.Text, asset);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested && !IsStale(exception))
        {
            asset.LastValidationReason = PublicErrorCode(exception);
            asset.ValidationStatus = ValidationStatus.Failed;
            await RecordAssetFailureAsync(jobId, claimedToken, mediaContext.Id, asset, ct, AudioDeferred(exception));
            _logger.LogWarning(exception,
                "Listening audio failed Story={StoryId} Version={VersionId} Interaction={InteractionId} Part={PartKey} Asset={AssetId} Attempt={Attempt}",
                storyId, versionId, interaction.Id, part.PartKey, asset.Id, asset.AttemptCount);
            throw;
        }
    }

    /// <summary>Audio đang tạo dở quá lâu (worker bị ngắt) thì coi như hỏng để tạo lại.</summary>
    private static readonly TimeSpan InstructionBackfillStale = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Tạo bù audio câu hướng dẫn cho tương tác đã có media từ trước khi có phần này (truyện cũ).
    /// Worker gọi lúc rảnh, mỗi lần một câu. Trả true nếu đã làm một câu (còn việc thì gọi tiếp ngay).
    /// Câu hướng dẫn do hệ thống viết sẵn nên không cần duyệt lại. Bỏ qua gói của phụ huynh vì manifest đã chốt
    /// danh sách media, và bỏ qua câu đã hết lượt thử.
    /// </summary>
    public async Task<bool> BackfillListeningInstructionAudioAsync(CancellationToken ct = default)
    {
        var target = FindInstructionBackfillTarget();
        if (target is null) return false;
        var (interaction, storyId) = target.Value;
        var text = ListeningAudioParts.InstructionFor(interaction)!;

        var asset = await ClaimInstructionAssetAsync(interaction, storyId, ct);
        if (asset is null) return true;
        using var usage = BeginMediaUsage(storyId, null);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Audio.ProviderTimeoutSeconds, 1, 600)));
            var audio = await _ttsProvider.GenerateAsync(text, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            var gate = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(text));
            if (!gate.IsPass) throw new InvalidOperationException(gate.Reason ?? "AUDIO_QUALITY_GATE_FAILED");

            var path = $"{storyId}/versions/{interaction.StoryVersionId}/listening-{interaction.Id}-i-{ListeningAudioParts.Instruction}-asset-{asset.Id}-{Guid.NewGuid():N}-backfill-a{asset.AttemptCount}{audio.SuggestedExtension}";
            await using (var content = audio.OpenReadStream())
                asset.Url = await _mediaStorage.UploadAsync(path, content, audio.MimeType, ct);
            asset.MimeType = audio.MimeType;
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
            _logger.LogWarning(exception, "Listening instruction backfill failed Story={StoryId} Interaction={InteractionId} Asset={AssetId} Attempt={Attempt}",
                storyId, interaction.Id, asset.Id, asset.AttemptCount);
        }
        await SaveInstructionAssetAsync(asset, ct);
        return true;
    }

    private (ListeningInteraction Interaction, int StoryId)? FindInstructionBackfillTarget()
    {
        var interaction = InstructionBackfillCandidates(_unitOfWork.Repository<ListeningInteraction>().Query(),
            _unitOfWork.Repository<MediaAsset>().Query(), _assetMaxAttempts,
            _clock.GetUtcNow().UtcDateTime - InstructionBackfillStale).FirstOrDefault();
        if (interaction is null) return null;
        var storyId = _unitOfWork.Repository<StoryVersion>().Query()
            .Where(x => x.Id == interaction.StoryVersionId).Select(x => x.StoryId).First();
        return (interaction, storyId);
    }

    /// <summary>Tương tác cần tạo bù audio câu hướng dẫn, theo Id tăng dần. Public để test dịch được sang SQL.</summary>
    public static IQueryable<ListeningInteraction> InstructionBackfillCandidates(IQueryable<ListeningInteraction> interactions,
        IQueryable<MediaAsset> assets, int maxAttempts, DateTime staleBefore) =>
        interactions
            .Where(interaction => !interaction.IsDeleted && interaction.ParentStoryPackageId == null && interaction.StorySceneId != null
                // So từng loại thay vì array.Contains: C# 14 đổi Contains sang ReadOnlySpan, EF không dịch được.
                && (interaction.Type == ListeningInteractionType.RolePlay || interaction.Type == ListeningInteractionType.FillBlank
                    || interaction.Type == ListeningInteractionType.EventOrdering
                    // Câu hướng dẫn chữ cái nhân vật đã đổi để không nói tên đầy đủ: audio cũ được đặt lại (xóa mềm hoặc Failed) thì tạo bù bản mới.
                    || interaction.Type == ListeningInteractionType.CharacterLetter)
                // Media của tương tác đã tạo xong; chưa xong thì bước tạo media thường sẽ tạo luôn câu hướng dẫn.
                && assets.Any(a => a.ListeningInteractionId == interaction.Id && a.Type == MediaType.ListeningAudio
                    && a.ParentStoryPackageId == null && a.Status == MediaStatus.Ready && a.IsCurrent && !a.IsDeleted)
                && !assets.Any(a => a.ListeningInteractionId == interaction.Id && a.Type == MediaType.ListeningAudio
                    && a.ParentStoryPackageId == null && a.ListeningInteractionOptionId == null
                    && a.AudioPartKey == ListeningAudioParts.Instruction && a.IsCurrent && !a.IsDeleted
                    && (a.Status == MediaStatus.Ready || a.Status == MediaStatus.ManualReview || a.AttemptCount >= maxAttempts
                        || (a.Status == MediaStatus.Processing && (a.UpdatedAt ?? a.CreatedAt) > staleBefore))))
            .OrderBy(interaction => interaction.Id);

    // Giữ khoá truyện khi nhận việc để hai worker không cùng tạo một câu.
    private async Task<MediaAsset?> ClaimInstructionAssetAsync(ListeningInteraction interaction, int storyId, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var now = _clock.GetUtcNow().UtcDateTime;
            var existing = (await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
                    x.StoryVersionId == interaction.StoryVersionId && x.ParentStoryPackageId == null &&
                    x.ListeningInteractionId == interaction.Id && x.ListeningInteractionOptionId == null &&
                    x.AudioPartKey == ListeningAudioParts.Instruction && x.Type == MediaType.ListeningAudio &&
                    x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
                .OrderByDescending(x => x.Id).FirstOrDefault();
            var busy = existing is not null && (existing.Status is MediaStatus.Ready or MediaStatus.ManualReview ||
                existing.AttemptCount >= _assetMaxAttempts ||
                (existing.Status == MediaStatus.Processing && (existing.UpdatedAt ?? existing.CreatedAt) > now - InstructionBackfillStale));
            if (busy)
            {
                await _unitOfWork.CommitTransactionAsync(ct);
                return null;
            }

            var asset = existing ?? new MediaAsset
            {
                StoryVersionId = interaction.StoryVersionId,
                RequestedPackageRevision = (await FreshAsync<StoryVersion>(interaction.StoryVersionId, ct))!.MediaState.MediaPackageRevision,
                ListeningInteractionId = interaction.Id,
                AudioPartKey = ListeningAudioParts.Instruction,
                Type = MediaType.ListeningAudio
            };
            asset.Status = MediaStatus.Processing;
            asset.ValidationStatus = ValidationStatus.Pending;
            asset.AttemptCount++;
            asset.UpdatedAt = now;
            if (existing is null) await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, ct);
            else _unitOfWork.Repository<MediaAsset>().Update(asset);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            return asset;
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }

    private async Task SaveInstructionAssetAsync(MediaAsset asset, CancellationToken ct)
    {
        asset.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        _unitOfWork.Repository<MediaAsset>().Update(asset);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task<MediaAsset> GetOrCreateListeningAudioAssetAsync(
        int versionId, int interactionId, ListeningAudioPart part, CancellationToken ct)
    {
        var optionId = part.OptionId;
        var key = part.PartKey;
        var packageId = _parentMediaScope?.Id;
        var candidates = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.StoryVersionId == versionId && x.ParentStoryPackageId == packageId &&
            x.ListeningInteractionId == interactionId && x.ListeningInteractionOptionId == optionId &&
            x.AudioPartKey == key && x.Type == MediaType.ListeningAudio && x.IsCurrent && !x.IsDeleted,
            cancellationToken: ct);
        var existing = ListeningMediaRequirements.FindAudio(candidates, interactionId, optionId, key) ??
            candidates.OrderByDescending(x => x.Id).FirstOrDefault();
        if (existing is not null) return existing;
        var asset = new MediaAsset
        {
            StoryVersionId = versionId,
            ParentStoryPackageId = _parentMediaScope?.Id,
            RequestedPackageRevision = _parentMediaScope?.Revision ?? (await FreshAsync<StoryVersion>(versionId, ct))!.MediaState.MediaPackageRevision,
            ListeningInteractionId = interactionId,
            ListeningInteractionOptionId = optionId,
            AudioPartKey = key,
            Type = MediaType.ListeningAudio,
            Status = MediaStatus.Queued,
            ValidationStatus = ValidationStatus.Pending
        };
        await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return asset;
    }

    // Mỗi lựa chọn Đoán tranh dùng beat đầu của scene để lấy bối cảnh.
    private async Task QueueListeningImageTasksAsync(StoryGenerationJob branch, int versionId, CancellationToken ct)
    {
        var interactions = (await LoadListeningInteractionsAsync(versionId, ct))
            .Where(ListeningMediaRequirements.HasOptionImages).ToArray();
        if (interactions.Length == 0) return;
        var options = await LoadListeningOptionsAsync(interactions, ct);
        foreach (var interaction in interactions)
        {
            var sceneId = interaction.StorySceneId ?? throw new InvalidOperationException("INTERACTION_SCENE_UNRESOLVED");
            var beat = (await _unitOfWork.Repository<IllustrationBeat>().FindAsync(x => x.StorySceneId == sceneId, cancellationToken: ct))
                .OrderBy(x => x.BeatOrder).FirstOrDefault() ?? throw new InvalidOperationException("INVALID_MEDIA_HANDOFF");
            foreach (var option in ListeningMediaRequirements.ImageOptions(interaction, options))
            {
                var asset = await GetOrCreateListeningImageAssetAsync(versionId, interaction.Id, option.Id, ct);
                if (ListeningMediaRequirements.IsUsable(asset)) continue;
                await UpsertImageTaskAsync(branch, versionId, asset.Id, beat.Id, ct);
            }
        }
    }

    private async Task<MediaAsset> GetOrCreateListeningImageAssetAsync(
        int versionId, int interactionId, int optionId, CancellationToken ct)
    {
        var packageId = _parentMediaScope?.Id;
        var candidates = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.StoryVersionId == versionId && x.ParentStoryPackageId == packageId && x.ListeningInteractionId == interactionId &&
            x.ListeningInteractionOptionId == optionId && x.Type == MediaType.ListeningImage && x.IsCurrent && !x.IsDeleted,
            cancellationToken: ct);
        var existing = ListeningMediaRequirements.FindImage(candidates, optionId) ?? candidates.OrderByDescending(x => x.Id).FirstOrDefault();
        if (existing is not null) return existing;
        var asset = new MediaAsset
        {
            StoryVersionId = versionId,
            ParentStoryPackageId = _parentMediaScope?.Id,
            RequestedPackageRevision = _parentMediaScope?.Revision ?? (await FreshAsync<StoryVersion>(versionId, ct))!.MediaState.MediaPackageRevision,
            ListeningInteractionId = interactionId,
            ListeningInteractionOptionId = optionId,
            Type = MediaType.ListeningImage,
            Status = MediaStatus.Queued,
            ValidationStatus = ValidationStatus.Pending
        };
        await _unitOfWork.Repository<MediaAsset>().AddAsync(asset, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return asset;
    }

    // QueueListeningImageTasksAsync already owns this transaction and story lock. Direct generation uses this wrapper.
    private async Task<MediaAsset> GetOrCreateClaimedListeningAssetAsync(int jobId, string token, int versionId,
        int contextId, Func<Task<MediaAsset>> findOrCreate, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            var job = await RequireClaimedJobAsync(jobId, token, ct);
            await _unitOfWork.AcquireTransactionLockAsync(job.StoryId, ct);
            await AssertFreshAsync(jobId, token, versionId, contextId, ct);
            var asset = await findOrCreate();
            await _unitOfWork.CommitTransactionAsync(ct);
            return asset;
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }

    private sealed class RefCountedLock
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Refs;
    }

    private static readonly object PortraitLocksSync = new();
    private static readonly Dictionary<(int VersionId, int? PackageId, string Key), RefCountedLock> PortraitLocks = new();

    private static async Task<IDisposable> AcquirePortraitLockAsync((int VersionId, int? PackageId, string Key) key, CancellationToken ct)
    {
        RefCountedLock entry;
        lock (PortraitLocksSync)
        {
            if (!PortraitLocks.TryGetValue(key, out entry!))
            {
                entry = new RefCountedLock();
                PortraitLocks[key] = entry;
            }
            entry.Refs++;
        }
        try
        {
            await entry.Semaphore.WaitAsync(ct);
            return new PortraitLockLease(key, entry);
        }
        catch
        {
            lock (PortraitLocksSync)
            {
                if (--entry.Refs == 0)
                    PortraitLocks.Remove(key);
            }
            throw;
        }
    }

    private sealed class PortraitLockLease((int VersionId, int? PackageId, string Key) key, RefCountedLock entry) : IDisposable
    {
        private RefCountedLock? _entry = entry;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _entry, null);
            if (current is null) return;
            current.Semaphore.Release();
            lock (PortraitLocksSync)
            {
                if (--current.Refs == 0)
                    PortraitLocks.Remove(key);
            }
        }
    }

    private static string NormalizePortraitKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var normalized = raw.Trim().Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(normalized.Length);
        var prevSpace = false;
        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace) sb.Append(' ');
                prevSpace = true;
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string ResolvePortraitKey(ListeningInteraction interaction, ListeningInteractionOption option)
    {
        var raw = interaction.Type == ListeningInteractionType.CharacterLetter
            ? (!string.IsNullOrWhiteSpace(interaction.CharacterName) ? interaction.CharacterName : option.ImageDescription)
            : (!string.IsNullOrWhiteSpace(option.Text) ? option.Text : option.ImageDescription);
        return NormalizePortraitKey(raw);
    }

    private async Task<MediaAsset?> FindReusableCharacterPortraitAsync(MediaAsset asset, string portraitKey, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(portraitKey)) return null;
        var packageId = asset.ParentStoryPackageId;
        var candidates = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.StoryVersionId == asset.StoryVersionId &&
            x.ParentStoryPackageId == packageId &&
            x.Type == MediaType.ListeningImage &&
            x.Id != asset.Id &&
            x.IsCurrent && !x.IsDeleted &&
            x.Status == MediaStatus.Ready &&
            x.ValidationStatus == ValidationStatus.Passed,
            cancellationToken: ct);
        var usable = candidates
            .Where(x => !string.IsNullOrWhiteSpace(x.Url) && x.ListeningInteractionId.HasValue && x.ListeningInteractionOptionId.HasValue)
            .OrderByDescending(x => x.CompletedAt ?? x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .ToArray();
        if (usable.Length == 0) return null;

        var interactionIds = usable.Select(x => x.ListeningInteractionId!.Value).Distinct().ToList();
        var optionIds = usable.Select(x => x.ListeningInteractionOptionId!.Value).Distinct().ToList();
        var interactions = (await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => interactionIds.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct)).ToDictionary(x => x.Id);
        var options = (await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
            x => optionIds.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct)).ToDictionary(x => x.Id);

        foreach (var candidate in usable)
        {
            if (!interactions.TryGetValue(candidate.ListeningInteractionId!.Value, out var candInteraction)) continue;
            if (!ListeningMediaRequirements.UsesCharacterPortrait(candInteraction)) continue;
            if (!options.TryGetValue(candidate.ListeningInteractionOptionId!.Value, out var candOption)) continue;
            if (string.Equals(ResolvePortraitKey(candInteraction, candOption), portraitKey, StringComparison.Ordinal))
                return candidate;
        }
        return null;
    }

    private async Task EnsureListeningImageAsync(
        int jobId, string claimedToken, int storyId, MediaContext mediaContext,
        MediaAsset asset, SceneSpecification sceneSpecification, CancellationToken ct)
    {
        if (ListeningMediaRequirements.IsUsable(asset)) return;
        var option = asset.ListeningInteractionOptionId is int optionId
            ? await FreshAsync<ListeningInteractionOption>(optionId, ct) : null;
        if (option is null || option.IsDeleted || option.ListeningInteractionId != asset.ListeningInteractionId ||
            string.IsNullOrWhiteSpace(option.ImageDescription))
            throw new InvalidOperationException("STALE_MEDIA_RESULT");
        var interaction = asset.ListeningInteractionId is int interactionId
            ? await FreshAsync<ListeningInteraction>(interactionId, ct) : null;
        if (interaction is not null && ListeningMediaRequirements.UsesCharacterPortrait(interaction))
        {
            var portraitKey = ResolvePortraitKey(interaction, option);
            var spec = sceneSpecification.ForCharacterPortrait(option.ImageDescription);
            var allowReuse = !asset.ReplacesMediaAssetId.HasValue && string.IsNullOrWhiteSpace(asset.RegenerationFeedback);
            if (!string.IsNullOrEmpty(portraitKey))
            {
                using var _ = await AcquirePortraitLockAsync((asset.StoryVersionId, asset.ParentStoryPackageId, portraitKey), ct);
                if (allowReuse)
                {
                    var reusable = await FindReusableCharacterPortraitAsync(asset, portraitKey, ct);
                    if (reusable is not null)
                    {
                        await AssertFreshAsync(jobId, claimedToken, asset.StoryVersionId, mediaContext.Id, ct);
                        asset.Url = reusable.Url;
                        asset.MimeType = reusable.MimeType;
                        asset.Provider = reusable.Provider;
                        asset.Model = reusable.Model;
                        asset.ValidationResultJson = reusable.ValidationResultJson;
                        asset.Status = MediaStatus.Ready;
                        asset.ValidationStatus = ValidationStatus.Passed;
                        asset.CompletedAt = _clock.GetUtcNow().UtcDateTime;
                        await PersistReadyAssetAsync(jobId, claimedToken, mediaContext.Id, asset, ct);
                        _logger.LogInformation(
                            "Character portrait reused Story={StoryId} Version={VersionId} Asset={AssetId} ReusedFrom={ReusedAssetId} Interaction={InteractionId}",
                            storyId, asset.StoryVersionId, asset.Id, reusable.Id, interaction.Id);
                        return;
                    }
                }
                await GenerateImageAssetAsync(jobId, claimedToken, storyId, asset.StoryVersionId, mediaContext, asset,
                    spec, $"listening-{asset.ListeningInteractionId}-o{option.Id}", ct);
                return;
            }
            await GenerateImageAssetAsync(jobId, claimedToken, storyId, asset.StoryVersionId, mediaContext, asset,
                spec, $"listening-{asset.ListeningInteractionId}-o{option.Id}", ct);
            return;
        }
        await GenerateImageAssetAsync(jobId, claimedToken, storyId, asset.StoryVersionId, mediaContext, asset,
            sceneSpecification.ForListeningOption(option.ImageDescription),
            $"listening-{asset.ListeningInteractionId}-o{option.Id}", ct);
    }
}
