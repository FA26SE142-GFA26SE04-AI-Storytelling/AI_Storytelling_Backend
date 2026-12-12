using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>
/// Quản lý gói lời mời và phản hồi kể chuyện có giọng đọc đã duyệt cho Parent và Creator (EP-08),
/// lưu theo từng phiên bản truyện trong StoryAuthoringOperation (không cần đổi schema DB).
/// </summary>
public sealed partial class StorytellingPackageService : IStorytellingPackageService
{
    public const string OperationKind = "StorytellingPkg";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IUnitOfWork _unitOfWork;
    private readonly ITtsProvider _ttsProvider;
    private readonly IAudioQualityGate _audioQualityGate;
    private readonly MediaGenerationOptions _options;
    private readonly IMediaStorage _mediaStorage;
    private readonly ILogger<StorytellingPackageService> _logger;
    private readonly IChildProfileAccessGuard? _supervision;
    private readonly TimeProvider _clock;
    private readonly IStorytellingResponseAuthor? _responseAuthor;
    private readonly IStorytellingFactAuthor? _factAuthor;
    private const int MaxConcurrentAuthorCalls = 4;
    private const int MaxConcurrentSignatures = 12;
    private static readonly TimeSpan AuthorBudgetPerScene = TimeSpan.FromSeconds(45);

    public StorytellingPackageService(
        IUnitOfWork unitOfWork,
        ITtsProvider ttsProvider,
        IAudioQualityGate audioQualityGate,
        MediaGenerationOptions options,
        IMediaStorage mediaStorage,
        ILogger<StorytellingPackageService> logger,
        IChildProfileAccessGuard? supervision = null,
        TimeProvider? clock = null,
        IStorytellingResponseAuthor? responseAuthor = null,
        IStorySegmentService? segments = null,
        StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService? aiActivity = null,
        IStorytellingFactAuthor? factAuthor = null)
    {
        _segments = segments;
        _aiActivity = aiActivity ?? new StoryPlatform.Application.Features.AiActivity.Services.AccountAiActivityService(unitOfWork);
        _unitOfWork = unitOfWork;
        _ttsProvider = ttsProvider;
        _audioQualityGate = audioQualityGate;
        _options = options;
        _mediaStorage = mediaStorage;
        _logger = logger;
        _supervision = supervision;
        _clock = clock ?? TimeProvider.System;
        _responseAuthor = responseAuthor;
        _factAuthor = factAuthor;
    }

    private readonly IStorySegmentService? _segments;
    private readonly StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService _aiActivity;

    /// <summary>
    /// Truyện gia đình: phụ huynh viết tay, không gắn bé nào, giao cho từng bé qua gói riêng. Truyện viết tay cho một bé
    /// (có ChildProfileId) đi luồng media một bé tới Ready và giữ nguyên quy tắc cũ như truyện Creator.
    /// </summary>
    private static bool IsFamilyStory(Story story) =>
        ParentStoryContext.IsEditorStory(story) && story.ChildProfileId is null;

    /// <summary>Truyện phụ huynh tự viết (gia đình hoặc cho một bé): tạo câu hội thoại dùng hạn mức AI như tạo gói gia đình.</summary>
    private Task AdmitParentAiAsync(int userId, Story story, CancellationToken ct) =>
        ParentStoryContext.IsEditorStory(story)
            ? _aiActivity.AdmitStoryAsync(userId, story, AiActivityMode.FullCreation, ct)
            : Task.CompletedTask;

    private static string OperationIdForVersion(int versionId) => $"storytelling-pkg:v{versionId}";

    private static string ComputeHash(string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    public async Task<StorytellingPackageDto> GetAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: false, ct);
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var op = await FindOperationAsync(story.Id, version.Id, ct);
        var state = TryDeserialize(op?.OperationResponseJson) ?? new StorytellingPackageState(
            StorytellingAudioCatalog.SchemaVersion, story.Id, version.Id, 0, false, null, null, []);

        return await ToDtoAsync(state, scenes, ct);
    }

    public async Task<StorytellingPackageDto> GenerateAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);
        await AdmitParentAiAsync(userId, story, ct);

        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        // Truyện gia đình chỉ chia cảnh khi tạo gói cho bé; tạo gói hội thoại trước thì chia cảnh luôn.
        if (scenes.Length == 0 && IsFamilyStory(story) && _segments is not null)
            scenes = (await ParentStoryPackageLayout.EnsureAsync(_unitOfWork, version, _segments, ct))
                .OrderBy(x => x.SceneIndex).ToArray();
        if (scenes.Length == 0)
            throw new ConflictException("STORYTELLING_SCENES_NOT_READY");

        var sceneIds = scenes.Select(s => s.Id).ToList();
        var segments = await _unitOfWork.Repository<StorySegment>().FindAsync(
            x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var interactions = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.StoryVersionId == version.Id && x.ParentStoryPackageId == null && !x.IsDeleted,
            cancellationToken: ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct);
        var existing = TryDeserialize(op?.OperationResponseJson);
        EnsureDraft(existing, scenes, segments);
        var nextRevision = (existing?.PackageRevision ?? 0) + 1;
        if (existing is not null && existing.Items.Any(item => item.AudioStatus == "Failed")
            && existing.Items.All(item => scenes.Any(scene => scene.Id == item.SceneId
                && StorytellingAudioCatalog.ComputeSourceTextHash(scene.SceneText) == item.SourceTextHash)))
        {
            var retriedItems = new List<StorytellingPackageItemState>(existing.Items.Count);
            var retries = new Dictionary<string, (string Status, string? StoragePath, string? MimeType, string? ErrorCode)>(StringComparer.Ordinal);
            foreach (var item in existing.Items)
            {
                if (item.AudioStatus != "Failed")
                {
                    retriedItems.Add(item);
                    continue;
                }

                if (!retries.TryGetValue(item.Text, out var audio))
                {
                    audio = await SynthesizeItemAudioAsync(story.Id, version.Id, item.SceneIndex, item.ItemId, item.Text, ct);
                    retries.Add(item.Text, audio);
                }
                retriedItems.Add(item with
                {
                    AudioStatus = audio.Status,
                    AudioStoragePath = audio.StoragePath,
                    MimeType = audio.MimeType,
                    ErrorCode = audio.ErrorCode
                });
            }
            var retried = existing with
            {
                PackageRevision = nextRevision,
                Items = retriedItems,
                IsConfirmed = false,
                ConfirmedAt = null,
                ConfirmedByUserId = null
            };
            await SaveStateAsync(userId, story.Id, version.Id, op, retried, ct);
            return await ToDtoAsync(retried, scenes, ct, segments);
        }

        // Câu mời/đồng ý/từ chối/sợ/dự phòng giống nhau ở mọi cảnh: mỗi câu chỉ đọc TTS một lần rồi dùng chung file
        // (file không bị xoá khi sửa một mục). Các câu khác nhau được đọc + upload song song có giới hạn, vì mỗi câu mất
        // vài giây TTS và vài giây upload; chạy lần lượt thì gói 3–5 cảnh mất vài phút.
        var hasLearningByScene = scenes.ToDictionary(
            scene => scene.Id,
            scene => interactions.Any(i => i.StorySceneId == scene.Id && i.Type != ListeningInteractionType.ReadAloud));
        var authoredByScene = await AuthorScenesAsync(scenes, hasLearningByScene, ct);
        var planned = new List<(StoryScene Scene, int? FirstSegmentId, string SourceHash, StorytellingAudioSpec Spec, string ItemId)>();
        foreach (var scene in scenes)
        {
            var sceneSegments = segments.Where(s => s.StorySceneId == scene.Id).OrderBy(s => s.SegmentOrder).ToList();
            var hasLearning = hasLearningByScene[scene.Id];
            var sourceHash = StorytellingAudioCatalog.ComputeSourceTextHash(scene.SceneText);
            foreach (var spec in StorytellingAudioCatalog.BuildPartsForScene(
                         scene, sceneSegments, hasLearning, authoredByScene.GetValueOrDefault(scene.Id)))
                planned.Add((scene, sceneSegments.FirstOrDefault()?.Id, sourceHash, spec,
                    StorytellingAudioCatalog.BuildItemId(scene.SceneIndex, spec.PartKey)));
        }

        var firstByText = planned.GroupBy(x => x.Spec.Text, StringComparer.Ordinal).Select(g => g.First()).ToList();
        using var gate = new SemaphoreSlim(Math.Clamp(_options.StorytellingAudioConcurrency, 1, 8));
        var synthesized = await Task.WhenAll(firstByText.Select(async first =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return (first.Spec.Text, Result: await SynthesizeItemAudioAsync(
                    story.Id, version.Id, first.Scene.SceneIndex, first.ItemId, first.Spec.Text, ct));
            }
            finally
            {
                gate.Release();
            }
        }));
        var synthesizedByText = synthesized.ToDictionary(x => x.Text, x => x.Result, StringComparer.Ordinal);

        var items = planned.Select(x =>
        {
            var synth = synthesizedByText[x.Spec.Text];
            return new StorytellingPackageItemState(
                x.ItemId,
                x.Scene.Id,
                x.Scene.SceneIndex,
                x.FirstSegmentId,
                x.Spec.PartKey,
                x.Spec.Kind,
                x.Spec.Intent,
                x.Spec.CueId,
                x.Spec.Text,
                x.Spec.TriggerRatio,
                x.Spec.TimeoutMs,
                x.SourceHash,
                synth.Status,
                synth.StoragePath,
                synth.MimeType,
                synth.ErrorCode,
                x.Spec.MatchPhrases,
                x.Spec.Origin);
        }).ToList();

        var nextState = new StorytellingPackageState(
            StorytellingAudioCatalog.SchemaVersion,
            story.Id,
            version.Id,
            nextRevision,
            IsConfirmed: false,
            ConfirmedByUserId: null,
            ConfirmedAt: null,
            items,
            existing?.Facts,
            existing?.Approved);

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct);
    }

    public async Task<StorytellingPackageDto> UpdateItemAsync(
        int userId, int storyId, string itemId, UpdateStorytellingItemRequest request, CancellationToken ct = default)
    {
        EnsureSafeWords(request.Text);
        var trimmed = StorytellingResponseValidator.CleanText(request.Text)
                      ?? throw new BadRequestException("Nội dung phản hồi cần từ 1 đến 300 ký tự và phù hợp với trẻ.");

        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new NotFoundException("Gói hội thoại", storyId);
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new NotFoundException("Gói hội thoại", storyId);
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);

        var idx = state.Items.FindIndex(x => string.Equals(x.ItemId, itemId, StringComparison.Ordinal));
        if (idx < 0) throw new NotFoundException("Mục hội thoại", itemId);

        var current = state.Items[idx];
        if (request.MatchPhrases is not null && !StorytellingAudioCatalog.IsQuestionPart(current.PartKey))
            throw new BadRequestException("Chỉ câu hỏi–đáp mới có cách hỏi để sửa.");
        var phrased = request.MatchPhrases is null ? current : current with { MatchPhrases = ValidatePhrases(request.MatchPhrases) };
        var updated = string.Equals(current.Text, trimmed, StringComparison.Ordinal)
            ? phrased
            : phrased with
            {
                Text = trimmed,
                AudioStatus = "Stale",
                AudioStoragePath = null,
                MimeType = null,
                ErrorCode = null
            };

        var items = new List<StorytellingPackageItemState>(state.Items) { [idx] = updated };
        var nextState = state with
        {
            PackageRevision = state.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null,
            Items = items
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    public async Task<StorytellingPackageDto> DeleteItemAsync(
        int userId, int storyId, string itemId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new NotFoundException("Gói hội thoại", storyId);
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new NotFoundException("Gói hội thoại", storyId);
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);

        var idx = state.Items.FindIndex(x => string.Equals(x.ItemId, itemId, StringComparison.Ordinal));
        if (idx < 0) throw new NotFoundException("Mục hội thoại", itemId);
        if (!StorytellingAudioCatalog.IsDeletablePart(state.Items[idx].PartKey))
            throw new BadRequestException("STORYTELLING_ITEM_NOT_DELETABLE");

        var items = new List<StorytellingPackageItemState>(state.Items);
        items.RemoveAt(idx);
        var nextState = state with
        {
            PackageRevision = state.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null,
            Items = items
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    /// <summary>
    /// Nhờ tác giả AI soạn câu cho từng cảnh, song song có giới hạn. Mỗi cảnh chỉ nhận văn bản các cảnh trước nó và
    /// chính nó (không bao giờ có cảnh sau). Lỗi / hết giờ / tắt cờ → cảnh đó không có nội dung AI (dùng câu mẫu).
    /// Nhân vật trùng tên với cảnh trước bị bỏ để mỗi nhân vật chỉ giới thiệu một lần.
    /// </summary>
    private async Task<Dictionary<int, AuthoredSceneResponses>> AuthorScenesAsync(
        IReadOnlyList<StoryScene> scenes, IReadOnlyDictionary<int, bool> hasLearningByScene, CancellationToken ct,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? existingQuestions = null)
    {
        var result = new Dictionary<int, AuthoredSceneResponses>();
        if (!_options.EnableAiStorytellingResponses || _responseAuthor is null) return result;

        using var gate = new SemaphoreSlim(MaxConcurrentAuthorCalls);
        var authored = await Task.WhenAll(scenes.Select(async (scene, index) =>
        {
            var prior = scenes.Take(index).Select(s => s.SceneText).ToArray();
            var sceneText = scene.SceneText.Trim();
            var hasProactiveCue = !hasLearningByScene[scene.Id]
                                  && sceneText.Length >= StorytellingAudioCatalog.MinSceneLengthForProactiveCue;
            await gate.WaitAsync(ct);
            try
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(AuthorBudgetPerScene);
                var textBeforeInvite = StorytellingAudioCatalog.TextBeforeInvite(scene.SceneText);
                var raw = await _responseAuthor.AuthorAsync(
                    new StorytellingSceneBrief(scene.SceneIndex, scene.SceneText, prior, hasProactiveCue, textBeforeInvite,
                        existingQuestions?.GetValueOrDefault(scene.Id)),
                    budget.Token);
                return (Scene: scene, Authored: raw is null
                    ? null
                    : StorytellingResponseValidator.Sanitize(
                        raw,
                        scene.SceneText,
                        string.Join('\n', prior.Append(scene.SceneText)),
                        string.Join('\n', prior.Append(textBeforeInvite))));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("Storytelling response author failed SceneIndex={SceneIndex} Error={Error}",
                    scene.SceneIndex, ex.GetType().Name);
                return (Scene: scene, Authored: (AuthoredSceneResponses?)null);
            }
            finally
            {
                gate.Release();
            }
        }));

        var introduced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (scene, sceneAuthored) in authored.OrderBy(x => x.Scene.SceneIndex))
        {
            if (sceneAuthored is null) continue;
            var characters = sceneAuthored.NewCharacters
                .Where(c => !new[] { c.Name }.Concat(c.Aliases)
                    .Any(label => introduced.Contains(StorytellingIntentResolver.NormalizeText(label))))
                .ToList();
            foreach (var character in characters)
                foreach (var label in new[] { character.Name }.Concat(character.Aliases))
                    introduced.Add(StorytellingIntentResolver.NormalizeText(label));
            result[scene.Id] = sceneAuthored with { NewCharacters = characters };
        }

        return result;
    }

    public async Task<StorytellingPackageDto> RegenerateItemAsync(
        int userId, int storyId, string itemId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);
        await AdmitParentAiAsync(userId, story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new NotFoundException("Gói hội thoại", storyId);
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new NotFoundException("Gói hội thoại", storyId);
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);

        var idx = state.Items.FindIndex(x => string.Equals(x.ItemId, itemId, StringComparison.Ordinal));
        if (idx < 0) throw new NotFoundException("Mục hội thoại", itemId);

        var current = state.Items[idx];
        var scene = scenes.FirstOrDefault(x => x.Id == current.SceneId)
                    ?? throw new ConflictException("STORYTELLING_SCENE_MISSING");
        if (!string.Equals(current.SourceTextHash, StorytellingAudioCatalog.ComputeSourceTextHash(scene.SceneText), StringComparison.Ordinal))
            throw new ConflictException("STALE_STORYTELLING_SOURCE");

        var synth = await SynthesizeItemAudioAsync(story.Id, version.Id, current.SceneIndex, current.ItemId, current.Text, ct);
        var updated = current with
        {
            AudioStatus = synth.Status,
            AudioStoragePath = synth.StoragePath,
            MimeType = synth.MimeType,
            ErrorCode = synth.ErrorCode
        };

        var items = new List<StorytellingPackageItemState>(state.Items) { [idx] = updated };
        var nextState = state with
        {
            PackageRevision = state.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null,
            Items = items
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    public async Task<StorytellingPackageDto> ConfirmAsync(
        int userId, int storyId, ConfirmStorytellingPackageRequest request, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new ConflictException("STORYTELLING_PACKAGE_MISSING");
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new ConflictException("STORYTELLING_PACKAGE_MISSING");

        if (request.StoryVersionId != version.Id || request.PackageRevision != state.PackageRevision)
            throw new ConflictException("STALE_STORYTELLING_PACKAGE");

        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);
        if (!CanConfirmPackage(state, scenes, segments))
            throw new ConflictException("STORYTELLING_PACKAGE_INCOMPLETE");

        var confirmed = state with
        {
            IsConfirmed = true,
            ConfirmedByUserId = userId,
            Approved = null,
            ConfirmedAt = _clock.GetUtcNow().UtcDateTime
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, confirmed, ct);
        return await ToDtoAsync(confirmed, scenes, ct, segments);
    }

    public async Task<StorytellingPackageState?> LoadApprovedForVersionAsync(
        int storyId, int storyVersionId, CancellationToken ct = default)
    {
        var op = await FindOperationAsync(storyId, storyVersionId, ct);
        var state = TryDeserialize(op?.OperationResponseJson);
        if (state is { IsConfirmed: false, Approved: { } live }) state = live;
        if (state is not { IsConfirmed: true } || state.StoryId != storyId || state.StoryVersionId != storyVersionId)
            return null;

        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == storyVersionId && !x.IsDeleted, cancellationToken: ct);
        IReadOnlyList<StorySegment> segments = state.Facts is { Count: > 0 }
            ? await LoadSegmentsForScenesAsync(scenes, ct)
            : [];
        return CanConfirmPackage(state, scenes, segments) ? state : null;
    }

    private async Task<(Story Story, StoryVersion Version)> LoadAuthorizedStoryAndVersionAsync(
        int userId, int storyId, bool forMutation, CancellationToken ct)
    {
        var story = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(
                        x => x.Id == storyId && !x.IsDeleted, cancellationToken: ct)
                    ?? throw new NotFoundException("Story", storyId);
        // Truyện gia đình không gắn một bé nên quy tắc media chung từ chối; quyền là của tác giả (giống soạn và tạo gói gia đình).
        if (IsFamilyStory(story))
        {
            if (_supervision is null) throw new ForbiddenException();
            await new ParentManualAuthoringPolicy(_unitOfWork, _supervision).AuthorizeAsync(userId, story, ct);
        }
        else
            await MediaStoryAccess.AuthorizeAuthorAsync(_unitOfWork, _supervision, story, userId, ct);
        if (forMutation)
        {
            if (!_options.EnableStorytellingAudio)
                throw new ConflictException("STORYTELLING_AUDIO_UNAVAILABLE");
            // Gói hội thoại nằm ngoài nội dung đã nộp duyệt: truyện đã công khai vẫn cần tác giả nghe và xác nhận thì bé mới dùng được.
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, null, ct,
                allowSubmittedVersion: true, allowPublished: true);
        }

        var version = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
                          x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct)
                      ?? throw new ConflictException("INVALID_MEDIA_HANDOFF");
        return (story, version);
    }

    /// <summary>
    /// Truyện đang duyệt media hoặc đã sẵn sàng (Creator, AI, truyện viết tay cho một bé). Truyện gia đình không qua các
    /// trạng thái này; với loại đó cần nội dung đã chốt.
    /// </summary>
    private async Task EnsureEditableStatusAsync(Story story, CancellationToken ct)
    {
        var editable = story.Status is StoryStatus.MediaReview or StoryStatus.Ready
            || IsFamilyStory(story) && await ParentStoryPackageService.IsContentFinalizedAsync(_unitOfWork, story.Id, ct);
        if (!editable) throw new ConflictException("STORYTELLING_REVIEW_UNAVAILABLE");
    }

    private static bool IsEffectivelyConfirmed(
        StorytellingPackageState? state,
        IReadOnlyList<StoryScene> scenes,
        IReadOnlyList<StorySegment> segments) =>
        state is { IsConfirmed: true } && CanConfirmPackage(state, scenes, segments);

    private static void EnsureDraft(
        StorytellingPackageState? state,
        IReadOnlyList<StoryScene> scenes,
        IReadOnlyList<StorySegment> segments)
    {
        if (IsEffectivelyConfirmed(state, scenes, segments))
            throw new ConflictException("STORYTELLING_PACKAGE_ALREADY_CONFIRMED");
    }

    private Task<StoryAuthoringOperation?> FindOperationAsync(int storyId, int versionId, CancellationToken ct)
    {
        var opId = OperationIdForVersion(versionId);
        return _unitOfWork.Repository<StoryAuthoringOperation>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.StoryVersionId == versionId && x.OperationId == opId && !x.IsDeleted,
            cancellationToken: ct);
    }

    private async Task SaveStateAsync(
        int userId,
        int storyId,
        int versionId,
        StoryAuthoringOperation? existingOp,
        StorytellingPackageState state,
        CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(state, JsonOptions);
        var hash = ComputeHash(json);
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
            await EnsureEditableStatusAsync(story, ct);
            var current = await FindOperationAsync(storyId, versionId, ct);
            if (version.Id != versionId || current?.RequestHash != existingOp?.RequestHash)
                throw new ConflictException("STALE_STORYTELLING_PACKAGE");

            if (current is null)
            {
                await _unitOfWork.Repository<StoryAuthoringOperation>().AddAsync(new StoryAuthoringOperation
                {
                    StoryId = storyId,
                    StoryVersionId = versionId,
                    ActorUserId = userId,
                    Kind = OperationKind,
                    OperationId = OperationIdForVersion(versionId),
                    RequestHash = hash,
                    OperationResponseJson = json
                }, ct);
            }
            else
            {
                current.ActorUserId = userId;
                current.RequestHash = hash;
                current.OperationResponseJson = json;
                current.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
                _unitOfWork.Repository<StoryAuthoringOperation>().Update(current);
            }

            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<(string Status, string? StoragePath, string? MimeType, string? ErrorCode)> SynthesizeItemAudioAsync(
        int storyId, int versionId, int sceneIndex, string itemId, string text, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.Audio.ProviderTimeoutSeconds, 1, 600)));
            var audio = await _ttsProvider.GenerateAsync(text, timeout.Token);
            var validation = _audioQualityGate.Validate(audio, SsmlTokenizer.Tokenize(text));
            if (!validation.IsPass)
            {
                return ("Failed", null, null, "AUDIO_QUALITY_GATE_FAILED");
            }

            var path = $"stories/{storyId}/versions/{versionId}/storytelling/s{sceneIndex}-{itemId}-{Guid.NewGuid():N}{audio.SuggestedExtension}";
            await using var stream = new MemoryStream(audio.Content, writable: false);
            try
            {
                var storedPath = await _mediaStorage.UploadAsync(path, stream, audio.MimeType, timeout.Token);
                return ("Ready", storedPath, audio.MimeType, null);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OperationCanceledException)
            {
                _logger.LogWarning("Storytelling audio upload failed ItemId={ItemId} ErrorType={ErrorType}", itemId, ex.GetType().Name);
                return ("Failed", null, null, "STORYTELLING_AUDIO_UPLOAD_FAILED");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ("Failed", null, null, "STORYTELLING_AUDIO_TIMEOUT");
        }
        catch (PermanentMediaGenerationException ex)
        {
            _logger.LogWarning("Storytelling audio generation permanent failure ItemId={ItemId} Code={Code}", itemId, ex.ErrorCode);
            return ("Failed", null, null, ex.ErrorCode);
        }
        catch (TransientMediaGenerationException ex)
        {
            _logger.LogWarning("Storytelling audio generation transient failure ItemId={ItemId} Code={Code}", itemId, ex.ErrorCode);
            return ("Failed", null, null, ex.ErrorCode);
        }
    }

    private async Task<StorytellingPackageDto> ToDtoAsync(
        StorytellingPackageState state, IReadOnlyList<StoryScene> scenes, CancellationToken ct,
        IReadOnlyList<StorySegment>? preloadedSegments = null)
    {
        var segments = preloadedSegments ?? await LoadSegmentsForScenesAsync(scenes, ct);
        var sceneIndexById = scenes.ToDictionary(s => s.Id, s => s.SceneIndex);
        var hashBySceneId = scenes.ToDictionary(s => s.Id, s => StorytellingAudioCatalog.ComputeSourceTextHash(s.SceneText));
        var hashBySegmentId = segments.ToDictionary(s => s.Id, s => StorytellingAudioCatalog.ComputeSourceTextHash(s.TextContent));
        var signedUrls = await SignAudioAsync(state.Items, ct);
        var dtoItems = new List<StorytellingPackageItemDto>(state.Items.Count);
        foreach (var item in state.Items)
        {
            var sourceMatches = hashBySceneId.TryGetValue(item.SceneId, out var expectedHash)
                                && string.Equals(item.SourceTextHash, expectedHash, StringComparison.Ordinal);
            dtoItems.Add(new StorytellingPackageItemDto(
                item.ItemId,
                item.SceneId,
                item.SceneIndex,
                item.PartKey,
                item.Kind,
                item.Intent,
                item.CueId,
                item.Text,
                item.TriggerRatio,
                item.TimeoutMs,
                item.AudioStatus,
                item is { AudioStatus: "Ready", AudioStoragePath: { } path } ? signedUrls.GetValueOrDefault(path) : null,
                item.ErrorCode,
                sourceMatches,
                item.MatchPhrases,
                item.Origin));
        }

        var dtoFacts = (state.Facts ?? []).Select(fact => new StorytellingFactDto(
            fact.FactId,
            fact.Category,
            fact.Title,
            fact.Statement,
            fact.Keywords,
            fact.EvidenceSegmentIds,
            FactSourceMatches(fact, hashBySegmentId),
            fact.IsApproved && FactSourceMatches(fact, hashBySegmentId),
            fact.ApprovedByUserId,
            fact.ApprovedAt,
            fact.Origin)).ToList();

        var dtoSegments = segments
            .Where(s => sceneIndexById.ContainsKey(s.StorySceneId))
            .OrderBy(s => sceneIndexById[s.StorySceneId])
            .ThenBy(s => s.SegmentOrder)
            .Select(s => new StorytellingEvidenceSegmentDto(
                s.Id, s.StorySceneId, sceneIndexById[s.StorySceneId], s.SegmentOrder, s.TextContent))
            .ToList();

        var canConfirm = CanConfirmPackage(state, scenes, segments);
        var effectiveConfirmed = state.IsConfirmed && canConfirm;
        return new StorytellingPackageDto(
            state.StoryId,
            state.StoryVersionId,
            state.PackageRevision,
            effectiveConfirmed,
            effectiveConfirmed ? state.ConfirmedByUserId : null,
            effectiveConfirmed ? state.ConfirmedAt : null,
            canConfirm,
            dtoItems,
            dtoFacts,
            dtoSegments,
            !effectiveConfirmed && IsEffectivelyConfirmed(state.Approved, scenes, segments));
    }

    /// <summary>Gói dày có hơn trăm câu: ký song song có giới hạn và mỗi file dùng chung chỉ ký một lần.</summary>
    private async Task<Dictionary<string, string?>> SignAudioAsync(IReadOnlyList<StorytellingPackageItemState> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(MaxConcurrentSignatures);
        var signed = await Task.WhenAll(items
            .Where(item => item.AudioStatus == "Ready" && !string.IsNullOrWhiteSpace(item.AudioStoragePath))
            .Select(item => item.AudioStoragePath!).Distinct(StringComparer.Ordinal)
            .Select(async path =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    return (Path: path, Url: await _mediaStorage.TryGetSignedUrlAsync(path, TimeSpan.FromMinutes(10), _logger, ct));
                }
                finally
                {
                    gate.Release();
                }
            }));
        return signed.ToDictionary(x => x.Path, x => x.Url, StringComparer.Ordinal);
    }

    private static bool CanConfirmPackage(
        StorytellingPackageState state, IReadOnlyList<StoryScene> scenes, IReadOnlyList<StorySegment> segments)
    {
        if (state.Items.Count == 0 || scenes.Count == 0)
            return false;

        var hashBySceneId = scenes.ToDictionary(s => s.Id, s => StorytellingAudioCatalog.ComputeSourceTextHash(s.SceneText));
        var itemsReady = state.Items.All(item =>
            item.AudioStatus == "Ready"
            && !string.IsNullOrWhiteSpace(item.AudioStoragePath)
            && hashBySceneId.TryGetValue(item.SceneId, out var expectedHash)
            && string.Equals(item.SourceTextHash, expectedHash, StringComparison.Ordinal));
        if (!itemsReady)
            return false;

        if (state.Facts is not { Count: > 0 })
            return true;

        var hashBySegmentId = segments.ToDictionary(s => s.Id, s => StorytellingAudioCatalog.ComputeSourceTextHash(s.TextContent));
        return state.Facts.All(fact => fact.IsApproved && FactSourceMatches(fact, hashBySegmentId));
    }

    private static StorytellingPackageState? TryDeserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<StorytellingPackageState>(json, JsonOptions);
            return state is { SchemaVersion: StorytellingAudioCatalog.SchemaVersion } ? state : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
