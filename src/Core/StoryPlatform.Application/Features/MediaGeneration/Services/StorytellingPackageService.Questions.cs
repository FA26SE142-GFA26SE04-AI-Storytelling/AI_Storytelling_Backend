using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>Làm dày hỏi–đáp: mở lại gói đã xác nhận để bổ sung, tự viết câu, nhờ AI soạn thêm và xem bé hay hỏi gì chưa có lời đáp.</summary>
public sealed partial class StorytellingPackageService
{
    private const int MaxQuestionsPerScene = 12;
    private static readonly TimeSpan UnansweredWindow = TimeSpan.FromDays(90);

    private sealed record DraftContext(
        Story Story, StoryVersion Version, StoryAuthoringOperation Operation, StorytellingPackageState State,
        StoryScene[] Scenes, IReadOnlyList<StorySegment> Segments);

    private async Task<DraftContext> LoadForChangeAsync(int userId, int storyId, CancellationToken ct)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);
        var op = await FindOperationAsync(story.Id, version.Id, ct);
        var state = TryDeserialize(op?.OperationResponseJson);
        if (op is null || state is not { Items.Count: > 0 }) throw new ConflictException("STORYTELLING_PACKAGE_MISSING");
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        return new DraftContext(story, version, op, state, scenes, await LoadSegmentsForScenesAsync(scenes, ct));
    }

    private async Task<StorytellingPackageDto> SaveDraftAsync(
        int userId, DraftContext draft, StorytellingPackageState changed, CancellationToken ct)
    {
        var next = changed with
        {
            PackageRevision = draft.State.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null
        };
        await SaveStateAsync(userId, draft.Story.Id, draft.Version.Id, draft.Operation, next, ct);
        return await ToDtoAsync(next, draft.Scenes, ct, draft.Segments);
    }

    public async Task<StorytellingPackageDto> ReopenAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var draft = await LoadForChangeAsync(userId, storyId, ct);
        // Gói giao cho bé trong gia đình ghim đúng bản đã xác nhận; đổi bản sẽ tắt hội thoại của các gói đã giao.
        if (IsFamilyStory(draft.Story)) throw new ConflictException("STORYTELLING_REOPEN_UNAVAILABLE");
        if (!IsEffectivelyConfirmed(draft.State, draft.Scenes, draft.Segments))
            throw new ConflictException("STORYTELLING_PACKAGE_NOT_CONFIRMED");

        return await SaveDraftAsync(userId, draft, draft.State with { Approved = draft.State with { Approved = null } }, ct);
    }

    public async Task<StorytellingPackageDto> AddQuestionAsync(
        int userId, int storyId, AddStorytellingQuestionRequest request, CancellationToken ct = default)
    {
        var draft = await LoadForChangeAsync(userId, storyId, ct);
        EnsureDraft(draft.State, draft.Scenes, draft.Segments);
        var scene = draft.Scenes.FirstOrDefault(x => x.Id == request.SceneId)
                    ?? throw new NotFoundException("Cảnh", request.SceneId);
        EnsureSceneMatchesPackage(draft.State, scene);

        var phrases = ValidatePhrases(request.Phrases);
        EnsureSafeWords(request.Answer);
        var answer = StorytellingResponseValidator.CleanText(request.Answer)
                     ?? throw new BadRequestException("Câu trả lời cần từ 1 đến 300 ký tự và phù hợp với trẻ.");
        var existing = QuestionsOf(draft.State, scene.Id);
        if (existing.Length >= MaxQuestionsPerScene)
            throw new BadRequestException($"Mỗi cảnh có tối đa {MaxQuestionsPerScene} câu hỏi.");
        if (phrases.Any(phrase => IsAlreadyAsked(existing, phrase)))
            throw new BadRequestException("Cảnh này đã có câu hỏi như vậy. Hãy sửa câu có sẵn.");

        await AdmitParentAiAsync(userId, draft.Story, ct);
        var items = await AppendQuestionsAsync(
            draft, [(scene, new AuthoredQuestion(phrases, answer))], StorytellingAudioCatalog.OriginManual, ct);
        return await SaveDraftAsync(userId, draft, draft.State with { Items = items }, ct);
    }

    public async Task<StorytellingPackageDto> SuggestQuestionsAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var draft = await LoadForChangeAsync(userId, storyId, ct);
        EnsureDraft(draft.State, draft.Scenes, draft.Segments);
        foreach (var scene in draft.Scenes) EnsureSceneMatchesPackage(draft.State, scene);
        await AdmitParentAiAsync(userId, draft.Story, ct);

        var existing = draft.Scenes.ToDictionary(scene => scene.Id, scene => QuestionsOf(draft.State, scene.Id));
        // hasLearning = true để AI không soạn lại lời mời; ở đây chỉ lấy hỏi–đáp.
        var authored = await AuthorScenesAsync(draft.Scenes, draft.Scenes.ToDictionary(scene => scene.Id, _ => true), ct,
            existing.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)x.Value.SelectMany(q => q.MatchPhrases ?? []).ToArray()));
        if (authored.Count == 0) throw new ConflictException("STORYTELLING_QUESTION_SUGGESTION_UNAVAILABLE");

        var added = new List<(StoryScene Scene, AuthoredQuestion Question)>();
        foreach (var scene in draft.Scenes)
        {
            var room = MaxQuestionsPerScene - existing[scene.Id].Length;
            var fresh = (authored.GetValueOrDefault(scene.Id)?.Questions ?? [])
                .Where(question => !question.Phrasings.Any(phrase => IsAlreadyAsked(existing[scene.Id], phrase)))
                .Take(Math.Max(0, room));
            added.AddRange(fresh.Select(question => (scene, question)));
        }

        if (added.Count == 0) return await ToDtoAsync(draft.State, draft.Scenes, ct, draft.Segments);
        var items = await AppendQuestionsAsync(draft, added, StorytellingAudioCatalog.OriginAi, ct);
        return await SaveDraftAsync(userId, draft, draft.State with { Items = items }, ct);
    }

    /// <summary>Đếm câu bé hỏi chưa có lời đáp theo cảnh và loại câu hỏi. Nhật ký không có lời bé nên báo cáo cũng không có.</summary>
    public async Task<IReadOnlyList<StorytellingUnansweredDto>> GetUnansweredAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: false, ct);
        var sceneIndexById = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .ToDictionary(x => x.Id, x => x.SceneIndex);
        var since = _clock.GetUtcNow().UtcDateTime - UnansweredWindow;
        var turns = await _unitOfWork.Repository<TelemetryLog>().FindAsync(
            x => x.EventType == TelemetryEventType.StorytellingTurn && x.OccurredAt >= since && !x.IsDeleted
                 && x.ReadingSession!.StoryId == story.Id, cancellationToken: ct);

        return turns.Select(turn => ReadUnanswered(turn.EventPayload))
            .OfType<(int SceneId, string Kind)>()
            .Where(turn => sceneIndexById.ContainsKey(turn.SceneId))
            .GroupBy(turn => turn)
            .Select(g => new StorytellingUnansweredDto(g.Key.SceneId, sceneIndexById[g.Key.SceneId], g.Key.Kind, g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.SceneIndex).ThenBy(x => x.QuestionKind, StringComparer.Ordinal)
            .ToArray();
    }

    private static (int SceneId, string Kind)? ReadUnanswered(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            using var json = JsonDocument.Parse(payload);
            return json.RootElement.TryGetProperty("unansweredKind", out var kind) && kind.ValueKind == JsonValueKind.String
                   && json.RootElement.TryGetProperty("sceneId", out var scene) && scene.TryGetInt32(out var sceneId)
                ? (sceneId, kind.GetString()!)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static StorytellingPackageItemState[] QuestionsOf(StorytellingPackageState state, int sceneId) =>
        state.Items.Where(item => item.SceneId == sceneId && StorytellingAudioCatalog.IsQuestionPart(item.PartKey)).ToArray();

    private static bool IsAlreadyAsked(IEnumerable<StorytellingPackageItemState> questions, string phrase) =>
        questions.SelectMany(item => item.MatchPhrases ?? [])
            .Any(existing => StorytellingResponseBankMatcher.AsksTheSame(existing, phrase));

    private static void EnsureSceneMatchesPackage(StorytellingPackageState state, StoryScene scene)
    {
        var hash = StorytellingAudioCatalog.ComputeSourceTextHash(scene.SceneText);
        if (state.Items.Any(item => item.SceneId == scene.Id && item.SourceTextHash != hash))
            throw new ConflictException("STALE_STORYTELLING_SOURCE");
    }

    /// <summary>Báo đúng chữ nào không phù hợp để người tạo biết chỗ sửa.</summary>
    private static void EnsureSafeWords(params IEnumerable<string?> texts)
    {
        if (texts.Select(StorytellingUnsafeWords.Find).FirstOrDefault(word => word is not null) is { } unsafeWord)
            throw new BadRequestException($"Chữ “{unsafeWord}” không phù hợp với trẻ. Hãy viết lại câu này nhẹ nhàng hơn.");
    }

    private static string[] ValidatePhrases(IReadOnlyList<string>? raw)
    {
        EnsureSafeWords(raw ?? []);
        var phrases = (raw ?? []).Where(phrase => !string.IsNullOrWhiteSpace(phrase))
            .Select(phrase => StorytellingResponseValidator.CleanText(phrase)
                              ?? throw new BadRequestException("Cách hỏi cần dưới 300 ký tự và phù hợp với trẻ."))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (phrases.Length is 0 or > StorytellingResponseValidator.MaxPhrasings)
            throw new BadRequestException($"Mỗi câu hỏi cần từ 1 đến {StorytellingResponseValidator.MaxPhrasings} cách hỏi.");
        if (phrases.FirstOrDefault(phrase => !StorytellingResponseBankMatcher.CanMatch(phrase)) is { } vague)
            throw new BadRequestException($"“{vague}” quá chung nên người kể không nhận ra được. Hãy nêu rõ hỏi về ai hoặc cái gì.");
        return phrases;
    }

    /// <summary>Tạo giọng đọc rồi chèn các câu mới ngay sau nhóm hỏi–đáp của từng cảnh.</summary>
    private async Task<List<StorytellingPackageItemState>> AppendQuestionsAsync(
        DraftContext draft, IReadOnlyList<(StoryScene Scene, AuthoredQuestion Question)> added, string origin, CancellationToken ct)
    {
        var nextNumber = draft.Scenes.ToDictionary(scene => scene.Id, scene => QuestionsOf(draft.State, scene.Id)
            .Select(item => int.Parse(item.PartKey[StorytellingAudioCatalog.QuestionPrefix.Length..])).DefaultIfEmpty(0).Max() + 1);
        var planned = added.Select(x =>
            (x.Scene, x.Question, PartKey: $"{StorytellingAudioCatalog.QuestionPrefix}{nextNumber[x.Scene.Id]++}")).ToArray();

        using var gate = new SemaphoreSlim(Math.Clamp(_options.StorytellingAudioConcurrency, 1, 8));
        var created = await Task.WhenAll(planned.Select(async x =>
        {
            var itemId = StorytellingAudioCatalog.BuildItemId(x.Scene.SceneIndex, x.PartKey);
            await gate.WaitAsync(ct);
            try
            {
                var audio = await SynthesizeItemAudioAsync(
                    draft.Story.Id, draft.Version.Id, x.Scene.SceneIndex, itemId, x.Question.Answer, ct);
                return new StorytellingPackageItemState(
                    itemId, x.Scene.Id, x.Scene.SceneIndex,
                    draft.Segments.Where(s => s.StorySceneId == x.Scene.Id).MinBy(s => s.SegmentOrder)?.Id,
                    x.PartKey, StorytellingAudioCatalog.KindResponse, StorytellingIntents.Explain, null, x.Question.Answer, null, null,
                    StorytellingAudioCatalog.ComputeSourceTextHash(x.Scene.SceneText),
                    audio.Status, audio.StoragePath, audio.MimeType, audio.ErrorCode, x.Question.Phrasings.ToArray(), origin);
            }
            finally
            {
                gate.Release();
            }
        }));

        var items = new List<StorytellingPackageItemState>(draft.State.Items);
        foreach (var item in created)
        {
            var after = items.FindLastIndex(x => x.SceneId == item.SceneId && StorytellingAudioCatalog.IsQuestionPart(x.PartKey));
            if (after < 0) after = items.FindLastIndex(x => x.SceneId == item.SceneId && x.PartKey == StorytellingAudioCatalog.Explain);
            if (after < 0) after = items.FindLastIndex(x => x.SceneId == item.SceneId);
            items.Insert(after + 1, item);
        }

        return items;
    }
}
