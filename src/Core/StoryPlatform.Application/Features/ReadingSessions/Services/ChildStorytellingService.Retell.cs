using System.Diagnostics;
using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private static readonly TimeSpan RetellAssessLimit = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Bé kể lại truyện vừa nghe xong: nhận ra bé đã kể những đoạn nào, khen theo mức và gợi ý đoạn còn thiếu. Không lưu âm thanh
    /// hay lời bé kể; muốn gửi bố mẹ nghe thì bé dùng chức năng gửi bản ghi riêng.
    /// </summary>
    public async Task<StorytellingRetellDto> HearRetellAsync(
        int childProfileId, int sessionId, StorytellingRetellRequest request, CancellationToken ct = default)
    {
        EnsureEnabled();
        if (request.Audio.Length == 0) throw new BadRequestException(StorySummaryPolicy.EmptyAudioMessage);
        if (request.Audio.Length > StorytellingRetellPolicy.MaxAudioBytes)
            throw new BadRequestException(StorySummaryPolicy.AudioTooLargeMessage);
        if (!ReadAloudPolicy.IsSupportedContentType(request.ContentType))
            throw new BadRequestException(ReadAloudPolicy.UnsupportedAudioMessage);

        var startedAt = Stopwatch.GetTimestamp();
        var session = await RequireRetellAllowedAsync(childProfileId, sessionId, ct);
        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var parentPackage = await ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct);
        var package = await LoadConversationPackageAsync(session, versionId, ct, parentPackage)
                      ?? throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        var manifest = ChildListeningCatalog.ManifestOf(parentPackage);

        var catalog = await ChildListeningCatalog.LoadAsync(_unitOfWork, session, versionId, manifest, ct);
        var scenes = catalog.Scenes.OrderBy(scene => scene.SceneIndex)
            .Select(scene => (scene.Id, Told: new RetellScene(scene.SceneIndex, string.Join(' ', catalog.Segments
                .Where(segment => segment.StorySceneId == scene.Id).OrderBy(segment => segment.SegmentOrder)
                .Select(segment => segment.TextContent)))))
            .Where(scene => !string.IsNullOrWhiteSpace(scene.Told.Text)).ToList();
        var before = scenes.Where(scene => request.ToldSceneIds.Contains(scene.Id)).Select(scene => scene.Id).ToHashSet();
        List<int> Ordered(HashSet<int> ids) => scenes.Select(scene => scene.Id).Where(ids.Contains).ToList();

        var transcript = await HearRetellingAsync(request.Audio, ct);
        await RequireRetellAllowedAsync(childProfileId, sessionId, ct);
        var normalized = StorytellingIntentResolver.NormalizeText(transcript);
        if (normalized.Length == 0)
        {
            await LogRetellAsync(sessionId, null, before.Count, scenes.Count, "unheard", startedAt, ct);
            return new StorytellingRetellDto(null, StorytellingRetellPolicy.NotHeardText,
                await SpeakInfoAsync(StorytellingRetellPolicy.NotHeardText, ct), null, Ordered(before), scenes.Count);
        }

        // Bé kể mình bị đánh, đang gặp nguy hiểm…: chỉ dùng câu người lớn đã duyệt, không chấm, nhật ký không ghi là câu nào.
        if (StorytellingTopicMatcher.MatchSafety(normalized) is { } safety)
            return new StorytellingRetellDto(null, safety.Text, null, safety.Key, Ordered(before), scenes.Count);

        var assessment = new RetellAssessmentRequest(transcript, scenes.Select(scene => scene.Told).ToList());
        var byAi = await AssessRetellingAsync(session, assessment, ct);
        // Phụ huynh có thể vừa tắt giọng nói trong lúc chờ AI.
        await RequireRetellAllowedAsync(childProfileId, sessionId, ct);
        var toldIndexes = (byAi ?? StorytellingRetellPolicy.MatchScenes(assessment.Scenes, normalized)).ToHashSet();
        var told = Ordered([.. before, .. scenes.Where(scene => toldIndexes.Contains(scene.Told.SceneIndex)).Select(scene => scene.Id)]);

        var level = StorytellingRetellPolicy.LevelOf(told.Count, scenes.Count);
        var names = package.Items
            .Where(item => StorytellingAudioCatalog.IsCharacterPart(item.PartKey) && item.MatchPhrases is { Count: > 0 })
            .OrderBy(item => item.SceneIndex).Select(item => item.MatchPhrases![0].Trim())
            .Where(name => name.Length > 0 && ContainsNormalizedTerm(normalized, name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(StorytellingRetellPolicy.MaxNamedCharacters).ToList();
        var hint = scenes.Where(scene => !told.Contains(scene.Id))
            .Select(scene => package.Items.FirstOrDefault(item =>
                item.SceneId == scene.Id && item.PartKey == StorytellingAudioCatalog.Recap)?.Text)
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        var text = StorytellingRetellPolicy.Compose(level, names.Count > 0 ? JoinNames(names) : null,
            hint is null ? null : FirstSentence(hint), told.Count == scenes.Count);
        var audio = await SpeakInfoAsync(text, ct);
        await LogRetellAsync(sessionId, level, told.Count, scenes.Count, byAi is null ? "keyword" : "ai", startedAt, ct);
        return new StorytellingRetellDto(level, text, audio, null, told, scenes.Count);
    }

    private async Task<ReadingSession> RequireRetellAllowedAsync(int childProfileId, int sessionId, CancellationToken ct)
    {
        var session = await RequireActiveSessionAsync(childProfileId, sessionId, ct, allowFinished: true);
        if (session.Status != SessionStatus.Completed)
            throw new ConflictException(StorytellingRetellPolicy.StoryNotFinishedMessage);
        await RequireVoicePermissionAsync(childProfileId, StorytellingInitiators.Child, ct);
        if (!(await LoadStorytellingSettingsAsync(childProfileId, ct)).ConversationEnabled)
            throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        return session;
    }

    /// <summary>Lời kể dài nên bỏ riêng chữ nghe không chắc, không bỏ cả bài như câu hỏi ngắn.</summary>
    private async Task<string> HearRetellingAsync(byte[] audio, CancellationToken ct)
    {
        try
        {
            var words = await _recognizer.RecognizeAsync(audio, ct);
            return string.Join(' ', words
                .Where(word => word.Confidence is null or >= StorytellingRetellPolicy.MinWordConfidence).Select(word => word.Text));
        }
        catch (SpeechRecognitionUnavailableException)
        {
            return string.Empty;
        }
    }

    /// <summary>Null khi không được phép hoặc không gọi được AI. Lời có chữ bạo lực hay thông tin riêng không rời máy chủ.</summary>
    private async Task<IReadOnlyList<int>?> AssessRetellingAsync(
        ReadingSession session, RetellAssessmentRequest request, CancellationToken ct)
    {
        if (!_aiIntentEnabled || _retellAssessor is null || _aiDispatchLimiter is null || _aiConsent is null
            || StorytellingUnsafeWords.Find(request.Retelling) is not null)
            return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(RetellAssessLimit);
        try
        {
            var child = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(
                value => value.Id == session.ChildProfileId && !value.IsDeleted, cancellationToken: deadline.Token);
            if (child is null || StorytellingUtterancePrivacy.Sanitize(
                    request.Retelling, child.Nickname, StorytellingRetellPolicy.MaxTranscriptLength) is not { } retelling)
                return null;
            request = request with { Retelling = retelling };
            if (!_retellAssessor.CanDispatch(request)
                || !await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, deadline.Token)
                || await _aiDispatchLimiter.TryReserveAsync(session.Id, $"retell:{Guid.NewGuid():N}", deadline.Token)
                    != StorytellingAiReservation.Reserved)
                return null;
            return await _retellAssessor.AssessAsync(request, deadline.Token).WaitAsync(deadline.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task LogRetellAsync(
        int sessionId, string? level, int toldCount, int sceneCount, string source, long startedAt, CancellationToken ct)
    {
        await _unitOfWork.Repository<TelemetryLog>().AddAsync(new TelemetryLog
        {
            ReadingSessionId = sessionId,
            EventType = TelemetryEventType.StorytellingRetell,
            EventPayload = JsonSerializer.Serialize(new
            {
                level, toldCount, sceneCount, source,
                latencyMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds
            }),
            OccurredAt = DateTime.UtcNow
        }, ct);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>Bé kể hoặc nhận xét về truyện chứ không hỏi: cảm ơn bé thay vì báo "chưa có lời đáp".</summary>
    private async Task<StorytellingInteractResponseDto> AcknowledgeRetellingAsync(
        StorytellingInteractResponseDto response, IntentTrace trace, string? transcript, CancellationToken ct)
    {
        if (response is not { IsFallback: true, ReplyKey: null } || transcript is null
            || response.ResolvedIntent is not (StorytellingIntents.Unknown or StorytellingIntents.Explain or StorytellingIntents.CharacterInfo)
            || !StorytellingRetellPolicy.IsAboutHeardStory(transcript, trace.NormalizedHeard)
            || StorytellingUnsafeWords.Find(transcript) is not null
            || StorytellingUtterancePrivacy.Sanitize(transcript, null) is null)
            return response;
        trace.Source = "story_data";
        return new StorytellingInteractResponseDto(response.TurnId, response.ResolvedIntent, StorytellingActions.PlayApprovedResponse,
            StorytellingRetellPolicy.AcknowledgeText, await SpeakInfoAsync(StorytellingRetellPolicy.AcknowledgeText, ct),
            null, false, false, response.Resume, AnswerSource: "story_data");
    }

    /// <summary>Truyện đã hết thì không hứa "kể tiếp" và không nhận lệnh phát.</summary>
    private async Task<StorytellingInteractResponseDto> RephraseAfterStoryAsync(
        StorytellingInteractResponseDto response, CancellationToken ct)
    {
        if (StorytellingAfterStory.Rephrase(response) is not { } text) return response;
        return new StorytellingInteractResponseDto(response.TurnId, response.ResolvedIntent,
            response.IsFallback ? StorytellingActions.Fallback : StorytellingActions.PlayApprovedResponse,
            text, await SpeakInfoAsync(text, ct), null, response.IsFallback, false, response.Resume,
            AnswerSource: response.IsFallback ? "fallback" : "story_data");
    }
}
