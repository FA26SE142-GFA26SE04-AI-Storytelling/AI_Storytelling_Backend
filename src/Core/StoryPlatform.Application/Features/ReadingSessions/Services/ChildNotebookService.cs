using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.ParentAuthoring;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public class ChildNotebookService : IChildNotebookService
{
    private static readonly TimeSpan OnDemandTtsTimeout = TimeSpan.FromSeconds(15);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> VocabTtsLocks = new(StringComparer.Ordinal);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildRewardService _rewards;
    private readonly IChildMediaUrlSigner? _mediaUrls;
    private readonly ITtsProvider? _ttsProvider;
    private readonly IMediaStorage? _mediaStorage;
    private readonly IAudioQualityGate? _audioQualityGate;

    public ChildNotebookService(
        IUnitOfWork unitOfWork,
        IChildRewardService rewards,
        IChildMediaUrlSigner? mediaUrls = null,
        ITtsProvider? ttsProvider = null,
        IMediaStorage? mediaStorage = null,
        IAudioQualityGate? audioQualityGate = null)
    {
        _unitOfWork = unitOfWork;
        _rewards = rewards;
        _mediaUrls = mediaUrls;
        _ttsProvider = ttsProvider;
        _mediaStorage = mediaStorage;
        _audioQualityGate = audioQualityGate;
    }

    public async Task<VocabularyDefinitionDto> GetDefinitionAsync(
        int childProfileId, int sessionId, int vocabularyId, CancellationToken ct = default)
    {
        var (session, word) = await RequireWordAsync(childProfileId, sessionId, vocabularyId, ct);
        var collected = await _unitOfWork.Repository<VocabularyNotebookEntry>().ExistsAsync(
            entry => entry.ChildProfileId == childProfileId && entry.StoryVocabularyId == vocabularyId
                     && entry.RemovedAt == null, ct);
        var audio = await _mediaUrls.SignValuesAsync(await VocabularyAudioLookup.FindUrlsAsync(_unitOfWork, new[] { word.Id }, ct), ct);

        await _unitOfWork.Repository<TelemetryLog>().AddAsync(NewLog(session.Id, TelemetryEventType.VocabularyOpened, word.Id), ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return new VocabularyDefinitionDto
        {
            VocabularyId = word.Id,
            Term = word.Term,
            Definition = word.Definition,
            IsCollected = collected,
            AudioUrl = word.ParentStoryPackageId is null ? audio.GetValueOrDefault(word.Id)
                : (await PackageWordAccessAsync(word, childProfileId, ct)).AudioUrl
        };
    }

    public async Task<VocabularyAudioDto> EnsureVocabularyAudioAsync(
        int childProfileId, int sessionId, int vocabularyId, CancellationToken ct = default)
    {
        var (session, word) = await RequireWordAsync(childProfileId, sessionId, vocabularyId, ct);

        if (word.ParentStoryPackageId is not null)
        {
            var access = await PackageWordAccessAsync(word, childProfileId, ct);
            if (!string.IsNullOrWhiteSpace(access.AudioUrl))
                return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = access.AudioUrl };
        }
        else
        {
            var existingUrl = await FindSignedVocabularyAudioUrlAsync(word.Id, ct);
            if (existingUrl is not null)
                return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = existingUrl };
        }

        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(session.StoryId, ct);
        var language = string.IsNullOrWhiteSpace(story?.Language) ? "vi" : story!.Language.Trim().ToLowerInvariant();
        var normalizedTerm = (word.Term ?? string.Empty).Trim().Normalize(NormalizationForm.FormC);
        var lowerTerm = normalizedTerm.ToLowerInvariant();
        if (string.IsNullOrEmpty(lowerTerm))
            return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = null };

        if (word.ParentStoryPackageId is null)
        {
            var reused = await TryReuseCachedVocabularyAudioAsync(word, language, normalizedTerm, lowerTerm, ct);
            if (reused is not null)
                return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = reused };
        }

        if (_ttsProvider is null)
            return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = null };

        var gate = VocabTtsLocks.GetOrAdd($"{language}:{lowerTerm}", _ => new SemaphoreSlim(1, 1));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(OnDemandTtsTimeout);

        var entered = false;
        try
        {
            await gate.WaitAsync(timeoutCts.Token);
            entered = true;

            if (word.ParentStoryPackageId is null)
            {
                var afterWaitUrl = await FindSignedVocabularyAudioUrlAsync(word.Id, ct);
                if (afterWaitUrl is not null)
                    return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = afterWaitUrl };

                var afterWaitReused = await TryReuseCachedVocabularyAudioAsync(word, language, normalizedTerm, lowerTerm, ct);
                if (afterWaitReused is not null)
                    return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = afterWaitReused };
            }
            else if (await FindStoredVocabularyAudioUrlAsync(language, lowerTerm, timeoutCts.Token) is { } stored)
            {
                // Gói đã giao không thêm media mới; giọng lấy từ kho chung theo từ để mỗi phiên đọc không gọi lại TTS.
                return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = stored };
            }

            var generated = await _ttsProvider.GenerateAsync(normalizedTerm, timeoutCts.Token);
            if (generated.Content.Length == 0 ||
                _audioQualityGate?.Validate(generated, SsmlTokenizer.Tokenize(normalizedTerm)).IsPass == false)
                return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = null };

            var mimeType = string.IsNullOrWhiteSpace(generated.MimeType) ? "audio/mpeg" : generated.MimeType.Trim();
            var dataUri = $"data:{mimeType};base64,{Convert.ToBase64String(generated.Content)}";

            if (_mediaStorage is not null)
            {
                var storagePath = VocabularyCachePath(language, lowerTerm, AudioExtensionFor(mimeType));
                try
                {
                    await using var stream = new MemoryStream(generated.Content, writable: false);
                    var storedPath = await _mediaStorage.UploadAsync(storagePath, stream, mimeType, timeoutCts.Token);
                    if (!string.IsNullOrWhiteSpace(storedPath) && storedPath.Length <= 500 && !storedPath.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (word.ParentStoryPackageId is null) await UpsertVocabularyAudioAssetAsync(
                            word,
                            storedPath,
                            mimeType,
                            generated.GetMetadata("provider") ?? "OnDemandTts",
                            generated.GetMetadata("model") ?? "unknown",
                            ct);
                        var signed = await _mediaUrls.SignValuesAsync(new Dictionary<int, string> { [word.Id] = storedPath }, ct);
                        return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = signed.GetValueOrDefault(word.Id) ?? storedPath };
                    }
                }
                catch (Exception ex) when (ex is not NotFoundException and not ForbiddenException and not AppException
                                           && !(ex is OperationCanceledException && ct.IsCancellationRequested))
                {
                    return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = dataUri };
                }
            }

            return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = dataUri };
        }
        catch (Exception ex) when (ex is not NotFoundException and not ForbiddenException and not AppException
                                   && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return new VocabularyAudioDto { VocabularyId = word.Id, AudioUrl = null };
        }
        finally
        {
            if (entered) gate.Release();
        }
    }

    private static string VocabularyCachePath(string language, string lowerTerm, string extension)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{language}:{lowerTerm}")))[..24].ToLowerInvariant();
        return $"vocab-cache/{language}/{hash}{extension}";
    }

    /// <summary>Giọng đã lưu trong kho chung cho từ này; chưa có, hoặc không ký được link, thì null.</summary>
    private async Task<string?> FindStoredVocabularyAudioUrlAsync(string language, string lowerTerm, CancellationToken ct)
    {
        if (_mediaStorage is null) return null;
        foreach (var extension in new[] { ".wav", ".mp3" })
        {
            var path = VocabularyCachePath(language, lowerTerm, extension);
            try
            {
                // Đọc thử vì một số kho vẫn ký link cho file không tồn tại.
                if ((await _mediaStorage.ReadAsync(path, ct)).Content.Length == 0) continue;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                continue;
            }
            var signed = await _mediaUrls.SignValuesAsync(new Dictionary<int, string> { [0] = path }, ct);
            if (signed.GetValueOrDefault(0) is { Length: > 0 } url) return url;
        }
        return null;
    }

    private async Task<string?> FindSignedVocabularyAudioUrlAsync(int wordId, CancellationToken ct)
    {
        var raw = await VocabularyAudioLookup.FindUrlsAsync(_unitOfWork, new[] { wordId }, ct);
        if (!raw.TryGetValue(wordId, out var url) || string.IsNullOrWhiteSpace(url))
            return null;
        var signed = await _mediaUrls.SignValuesAsync(raw, ct);
        return signed.GetValueOrDefault(wordId) ?? url;
    }

    private async Task<string?> TryReuseCachedVocabularyAudioAsync(
        StoryVocabulary word, string language, string normalizedTerm, string lowerTerm, CancellationToken ct)
    {
        var candidates = (await _unitOfWork.Repository<StoryVocabulary>().FindAsync(
            v => !v.IsDeleted && v.ParentStoryPackageId == null && v.Id != word.Id && v.Term != null && v.Term.ToLower() == lowerTerm,
            cancellationToken: ct))
            .Where(v => v.Term.Trim().Normalize(NormalizationForm.FormC).Equals(normalizedTerm, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0) return null;

        var candidateIds = candidates.Select(v => v.Id).ToList();
        var cachedUrls = await VocabularyAudioLookup.FindUrlsAsync(_unitOfWork, candidateIds, ct);
        if (cachedUrls.Count == 0) return null;

        var matchedWords = candidates.Where(v => cachedUrls.ContainsKey(v.Id)).ToList();
        var versionIds = matchedWords.Select(v => v.StoryVersionId).Distinct().ToList();
        var versions = (await _unitOfWork.Repository<StoryVersion>().FindAsync(
            v => versionIds.Contains(v.Id), cancellationToken: ct)).ToDictionary(v => v.Id);
        var storyIds = versions.Values.Select(v => v.StoryId).Distinct().ToList();
        var stories = (await _unitOfWork.Repository<Story>().FindAsync(
            s => storyIds.Contains(s.Id), cancellationToken: ct)).ToDictionary(s => s.Id);

        foreach (var candidate in matchedWords)
        {
            if (!versions.TryGetValue(candidate.StoryVersionId, out var version)) continue;
            if (!stories.TryGetValue(version.StoryId, out var candidateStory)) continue;
            var candidateLang = string.IsNullOrWhiteSpace(candidateStory.Language) ? "vi" : candidateStory.Language.Trim().ToLowerInvariant();
            if (!string.Equals(candidateLang, language, StringComparison.OrdinalIgnoreCase)) continue;

            var cachedUrl = cachedUrls[candidate.Id];
            if (string.IsNullOrWhiteSpace(cachedUrl) || cachedUrl.Length > 500 || cachedUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;

            var existingAsset = await _unitOfWork.Repository<MediaAsset>().FirstOrDefaultAsync(
                x => x.ParentStoryPackageId == null && x.StoryVocabularyId == candidate.Id && x.Type == MediaType.VocabularyAudio && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready,
                cancellationToken: ct);
            await UpsertVocabularyAudioAssetAsync(
                word,
                cachedUrl,
                existingAsset?.MimeType ?? "audio/mpeg",
                existingAsset?.Provider ?? "CacheReuse",
                existingAsset?.Model ?? "reused",
                ct);
            var signed = await _mediaUrls.SignValuesAsync(new Dictionary<int, string> { [word.Id] = cachedUrl }, ct);
            return signed.GetValueOrDefault(word.Id) ?? cachedUrl;
        }

        return null;
    }

    private async Task UpsertVocabularyAudioAssetAsync(
        StoryVocabulary word, string storedPath, string mimeType, string provider, string model, CancellationToken ct)
    {
        var repository = _unitOfWork.Repository<MediaAsset>();
        var existing = await repository.FirstOrDefaultAsync(
            x => x.ParentStoryPackageId == null && x.StoryVocabularyId == word.Id && x.Type == MediaType.VocabularyAudio && x.IsCurrent && !x.IsDeleted,
            cancellationToken: ct);
        var now = DateTime.UtcNow;
        if (existing is not null)
        {
            existing.Url = storedPath;
            existing.MimeType = mimeType;
            existing.Provider = provider;
            existing.Model = model;
            existing.Status = MediaStatus.Ready;
            existing.ValidationStatus = ValidationStatus.Passed;
            existing.CompletedAt = now;
            existing.LastValidationReason = null;
            existing.UpdatedAt = now;
            repository.Update(existing);
        }
        else
        {
            await repository.AddAsync(new MediaAsset
            {
                StoryVersionId = word.StoryVersionId,
                ParentStoryPackageId = null,
                StoryVocabularyId = word.Id,
                Type = MediaType.VocabularyAudio,
                IsCurrent = true,
                Status = MediaStatus.Ready,
                ValidationStatus = ValidationStatus.Passed,
                Url = storedPath,
                MimeType = mimeType,
                Provider = provider,
                Model = model,
                CompletedAt = now
            }, ct);
        }

        await _unitOfWork.SaveChangesAsync(ct);
    }

    private static string AudioExtensionFor(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "audio/wav" or "audio/x-wav" or "audio/wave" => ".wav",
        "audio/ogg" => ".ogg",
        "audio/webm" => ".webm",
        _ => ".mp3"
    };

    public async Task<NotebookEntryDto> CollectAsync(
        int childProfileId, int sessionId, int vocabularyId, CancellationToken ct = default)
    {
        var (session, word) = await RequireWordAsync(childProfileId, sessionId, vocabularyId, ct);
        var repository = _unitOfWork.Repository<VocabularyNotebookEntry>();
        // Dòng đã bỏ khỏi sổ (RemovedAt) vẫn được tìm thấy, để lưu lại chỉ hiện lại, không cộng EXP lần nữa.
        var entry = await repository.FirstOrDefaultAsync(
            existing => existing.ChildProfileId == childProfileId && existing.StoryVocabularyId == vocabularyId,
            cancellationToken: ct);
        var reward = RewardOutcome.None;
        if (entry == null)
        {
            var visibleBefore = await repository.CountAsync(
                existing => existing.ChildProfileId == childProfileId && existing.RemovedAt == null, ct);
            entry = await repository.AddAsync(new VocabularyNotebookEntry
            {
                ChildProfileId = childProfileId,
                StoryVocabularyId = vocabularyId,
                CollectedAt = DateTime.UtcNow
            }, ct);
            await _unitOfWork.Repository<TelemetryLog>().AddAsync(
                NewLog(session.Id, TelemetryEventType.VocabularyCollected, word.Id), ct);
            reward = await _rewards.OnWordCollectedAsync(session, visibleBefore + 1, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            await _rewards.PublishBadgeNoticesAsync(ct);
        }
        else if (entry.RemovedAt != null)
        {
            entry.RemovedAt = null;
            entry.UpdatedAt = DateTime.UtcNow;
            repository.Update(entry);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        var result = (await BuildAsync(new[] { entry }, ct)).Single();
        result.ExpGained = reward.ExpGained;
        result.NewBadges = reward.NewBadgeCodes.ToList();
        return result;
    }

    public async Task<IReadOnlyList<NotebookEntryDto>> ListAsync(int childProfileId, CancellationToken ct = default)
    {
        var entries = (await _unitOfWork.Repository<VocabularyNotebookEntry>().FindAsync(
                entry => entry.ChildProfileId == childProfileId && !entry.IsDeleted && entry.RemovedAt == null,
                cancellationToken: ct))
            .OrderByDescending(entry => entry.CollectedAt).ThenByDescending(entry => entry.Id).ToList();
        return await BuildAsync(entries, ct);
    }

    public async Task RemoveAsync(int childProfileId, int entryId, CancellationToken ct = default)
    {
        var repository = _unitOfWork.Repository<VocabularyNotebookEntry>();
        var entry = await repository.GetByIdAsync(entryId, ct);
        if (entry == null || entry.IsDeleted || entry.RemovedAt != null || entry.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Từ trong Sổ tay", entryId);
        }

        // Chỉ ẩn khỏi sổ: không trừ EXP, không thu hồi huy hiệu, lưu lại thì hiện lại.
        entry.RemovedAt = DateTime.UtcNow;
        entry.UpdatedAt = entry.RemovedAt;
        repository.Update(entry);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task<(ReadingSession Session, StoryVocabulary Word)> RequireWordAsync(
        int childProfileId, int sessionId, int vocabularyId, CancellationToken ct)
    {
        var session = await _unitOfWork.Repository<ReadingSession>().GetByIdAsync(sessionId, ct);
        if (session is not null) await StoryPlatform.Application.Features.ParentAuthoring.ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct);
        if (session == null || session.IsDeleted || session.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Phiên đọc", sessionId);
        }

        var word = await _unitOfWork.Repository<StoryVocabulary>().GetByIdAsync(vocabularyId, ct);
        if (word == null || word.IsDeleted || (word.StoryVersionId != session.StoryVersionId || word.ParentStoryPackageId != session.ParentStoryPackageId))
        {
            throw new NotFoundException("Từ vựng", vocabularyId);
        }

        if (session.ParentStoryPackageId is int packageId)
        {
            var package = await _unitOfWork.Repository<ParentStoryPackage>().GetByIdAsync(packageId, ct);
            var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(package!.ManifestJson, ParentPackageContext.Json)!;
            if (!manifest.VocabularyIds.Contains(word.Id)) throw new NotFoundException("Vocabulary", vocabularyId);
        }

        return (session, word);
    }

    private async Task<IReadOnlyList<NotebookEntryDto>> BuildAsync(
        IReadOnlyList<VocabularyNotebookEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0)
        {
            return new List<NotebookEntryDto>();
        }

        var wordIds = entries.Select(entry => entry.StoryVocabularyId).Distinct().ToList();
        var words = (await _unitOfWork.Repository<StoryVocabulary>().FindAsync(
            word => wordIds.Contains(word.Id), cancellationToken: ct)).ToDictionary(word => word.Id);
        var audio = await _mediaUrls.SignValuesAsync(await VocabularyAudioLookup.FindUrlsAsync(_unitOfWork, wordIds, ct), ct);
        var versionIds = words.Values.Select(word => word.StoryVersionId).Distinct().ToList();
        var versions = (await _unitOfWork.Repository<StoryVersion>().FindAsync(
            version => versionIds.Contains(version.Id), cancellationToken: ct)).ToDictionary(version => version.Id);
        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            scene => versionIds.Contains(scene.StoryVersionId) && !scene.IsDeleted, cancellationToken: ct);

        // Mọi nơi gọi chỉ truyền mục của một bé; quyền luôn xét theo đúng bé đó.
        var childId = entries[0].ChildProfileId;
        var packageWords = await PackageWordsAccessAsync(words.Values, childId, ct);

        var result = new List<NotebookEntryDto>();
        foreach (var entry in entries.Where(entry => entry.ChildProfileId == childId))
        {
            if (!words.TryGetValue(entry.StoryVocabularyId, out var word)
                || !versions.TryGetValue(word.StoryVersionId, out var version))
            {
                continue;
            }

            string? packageAudio = null;
            if (word.ParentStoryPackageId is not null)
            {
                if (!packageWords.TryGetValue(word.Id, out var access) || !access.Allowed) continue;
                packageAudio = access.AudioUrl;
            }

            var firstScene = scenes
                .Where(scene => scene.StoryVersionId == word.StoryVersionId
                                && scene.SceneText.Contains(word.Term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(scene => scene.SceneIndex).FirstOrDefault();

            result.Add(new NotebookEntryDto
            {
                EntryId = entry.Id,
                VocabularyId = word.Id,
                Term = word.Term,
                Definition = word.Definition,
                AudioUrl = word.ParentStoryPackageId is null ? audio.GetValueOrDefault(word.Id) : packageAudio,
                StoryId = version.StoryId,
                StoryTitle = version.Title,
                SceneIndex = firstScene?.SceneIndex,
                CollectedAt = entry.CollectedAt
            });
        }

        return result;
    }

    private async Task<(bool Allowed, string? AudioUrl)> PackageWordAccessAsync(StoryVocabulary word, int childId, CancellationToken ct) =>
        (await PackageWordsAccessAsync([word], childId, ct)).GetValueOrDefault(word.Id);

    /// <summary>
    /// Quyền xem và audio của các từ thuộc gói gia đình, khóa là id của từ. Mỗi gói chỉ kiểm tra một lần cho mọi từ;
    /// từ không có trong kết quả là không được xem.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, (bool Allowed, string? AudioUrl)>> PackageWordsAccessAsync(
        IReadOnlyCollection<StoryVocabulary> words, int childId, CancellationToken ct)
    {
        var result = new Dictionary<int, (bool Allowed, string? AudioUrl)>();
        var packageIds = words.Where(word => word.ParentStoryPackageId.HasValue)
            .Select(word => word.ParentStoryPackageId!.Value).Distinct().ToList();
        if (packageIds.Count == 0) return result;

        var grants = (await _unitOfWork.Repository<ParentStoryOperation>().FindAsync(x =>
                x.ParentStoryPackageId != null && packageIds.Contains(x.ParentStoryPackageId.Value) && x.ChildProfileId == childId &&
                x.Kind == "FamilyConfirmation" && x.RevokedAt == null && !x.IsDeleted, cancellationToken: ct))
            .GroupBy(x => x.ParentStoryPackageId!.Value).ToDictionary(group => group.Key, group => group.Max(x => x.Id));
        var reader = new ParentStoryPackageReader(_unitOfWork,
            new StoryPlatform.Application.Features.ChildProfiles.Profiles.Services.ChildProfileAccessGuard(_unitOfWork));
        var access = await reader.AuthorizeManyAsync(childId, grants.Values, ct);
        foreach (var group in words.Where(word => word.ParentStoryPackageId.HasValue).GroupBy(word => word.ParentStoryPackageId!.Value))
        {
            if (!grants.TryGetValue(group.Key, out var grantId) || !access.TryGetValue(grantId, out var package) || !package.Allowed) continue;
            var pinned = JsonSerializer.Deserialize<ParentPackageManifest>(package.Package!.ManifestJson, ParentPackageContext.Json)!.VocabularyIds.ToHashSet();
            foreach (var word in group.Where(word => pinned.Contains(word.Id)))
            {
                var asset = package.Media.Where(x => x.StoryVocabularyId == word.Id && x.Type == MediaType.VocabularyAudio).MinBy(x => x.Id);
                result[word.Id] = (true, asset is null ? null : ParentStoryPackageReader.ProxyAsset(asset, grantId).Url);
            }
        }

        return result;
    }

    private static TelemetryLog NewLog(int sessionId, TelemetryEventType type, int vocabularyId) => new()
    {
        ReadingSessionId = sessionId,
        EventType = type,
        EventPayload = JsonSerializer.Serialize(new { vocabularyId }),
        OccurredAt = DateTime.UtcNow
    };
}
