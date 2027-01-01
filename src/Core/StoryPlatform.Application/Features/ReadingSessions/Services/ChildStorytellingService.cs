using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>
/// Điều phối hội thoại ngữ nghĩa trong phiên kể chuyện cho trẻ:
/// chỉ dùng ngữ cảnh đã nghe (không tiết lộ tình tiết tương lai), không dùng LLM tự do và không ghi điểm Learning.
/// </summary>
public sealed partial class ChildStorytellingService : IChildStorytellingService
{
    private const double MinPlaybackRate = 0.80;
    private const double MaxPlaybackRate = 1.20;
    private const double RateStep = 0.15;
    private const int MaxPagesPerScene = 20;
    private const string ButtonInputMode = "Button";
    internal const string VoiceInputMode = "Voice";

    private static readonly string[] GenericExplainInputs =
    [
        "con chưa hiểu", "em chưa hiểu", "con không hiểu", "em không hiểu", "không hiểu", "giải thích", "giải thích đoạn này", "chưa hiểu"
    ];

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISpeechRecognizer _recognizer;
    private readonly StorytellingTurnGuard _turnGuard;
    private readonly IChildMediaUrlSigner? _mediaUrls;
    private readonly ITaleAvailability? _availability;
    private readonly ISystemSettingsProvider? _settings;
    private readonly IStorytellingPackageService? _storytellingPackages;
    private readonly IStorytellingIntentClassifier? _intentClassifier;
    private readonly IStorytellingAiDispatchLimiter? _aiDispatchLimiter;
    private readonly IStorytellingAiConsent? _aiConsent;
    private readonly IStorytellingGroundedAnswerComposer? _groundedAnswerComposer;
    private readonly IStorytellingClaimVerifier? _claimVerifier;
    private readonly IWakePhraseRecognizer? _wakePhraseRecognizer;
    private readonly IStorytellingRetellAssessor? _retellAssessor;
    private readonly ITtsProvider? _ttsProvider;
    private readonly IStorytellingSpeechSynthesizer? _groundedSpeechSynthesizer;
    private readonly IAudioQualityGate? _audioQualityGate;
    private readonly StorytellingSessionMemory _sessionMemory;
    private readonly StorytellingConversationOptions _conversationOptions;
    private readonly bool _aiIntentEnabled;

    public ChildStorytellingService(
        IUnitOfWork unitOfWork,
        ISpeechRecognizer recognizer,
        StorytellingTurnGuard turnGuard,
        IChildMediaUrlSigner? mediaUrls = null,
        StorytellingConversationOptions? options = null,
        IStorytellingPackageService? storytellingPackages = null,
        IStorytellingIntentClassifier? intentClassifier = null,
        IStorytellingAiDispatchLimiter? aiDispatchLimiter = null,
        IStorytellingAiConsent? aiConsent = null,
        MediaGenerationOptions? mediaOptions = null,
        IStorytellingGroundedAnswerComposer? groundedAnswerComposer = null,
        IStorytellingClaimVerifier? claimVerifier = null,
        ITtsProvider? ttsProvider = null,
        IAudioQualityGate? audioQualityGate = null,
        IStorytellingSpeechSynthesizer? groundedSpeechSynthesizer = null,
        StorytellingSessionMemory? sessionMemory = null,
        IWakePhraseRecognizer? wakePhraseRecognizer = null,
        IStorytellingRetellAssessor? retellAssessor = null,
        ITaleAvailability? availability = null,
        ISystemSettingsProvider? settings = null)
    {
        // Không có cấu hình thì coi như tắt: hội thoại chỉ chạy khi môi trường bật rõ ràng.
        _conversationOptions = options ?? new StorytellingConversationOptions();
        _availability = availability;
        _settings = settings;
        _unitOfWork = unitOfWork;
        _recognizer = recognizer;
        _turnGuard = turnGuard;
        _sessionMemory = sessionMemory ?? new StorytellingSessionMemory();
        _mediaUrls = mediaUrls;
        _storytellingPackages = storytellingPackages;
        _intentClassifier = intentClassifier;
        _aiDispatchLimiter = aiDispatchLimiter;
        _aiConsent = aiConsent;
        _groundedAnswerComposer = groundedAnswerComposer;
        _claimVerifier = claimVerifier;
        _wakePhraseRecognizer = wakePhraseRecognizer;
        _retellAssessor = retellAssessor;
        _ttsProvider = ttsProvider;
        _groundedSpeechSynthesizer = groundedSpeechSynthesizer;
        _audioQualityGate = audioQualityGate;
        _aiIntentEnabled = mediaOptions?.EnableAiIntentFallback == true;
    }

    public async Task<StorytellingInteractResponseDto> InteractAsync(
        int childProfileId, int sessionId, StorytellingInteractRequestDto request, CancellationToken ct = default)
    {
        await EnsureEnabledAsync(ct);
        return await ProcessAsync(
            childProfileId,
            sessionId,
            ButtonInputMode,
            request.ClientEventId,
            request.TurnId,
            request.Initiator,
            request.CueId,
            request.PackageRevision,
            request.SceneId,
            request.SegmentId,
            request.PlaybackTimeMs,
            request.CurrentPlaybackRate,
            request.HeardTextRatio,
            (_, heardVocab, _) =>
            {
                if (StorytellingIntentResolver.ContainsFutureSpoilerCue(request.TargetText))
                    return Task.FromResult((StorytellingIntents.FutureSpoiler, (string?)request.TargetText));

                var intent = StorytellingIntents.TryNormalizeClientIntent(request.Intent, out var parsed)
                    ? parsed
                    : StorytellingIntents.Unknown;
                var target = string.IsNullOrWhiteSpace(request.TargetText) ? null : request.TargetText.Trim();
                if (intent == StorytellingIntents.WordMeaning && target == null && heardVocab.Count > 0)
                {
                    target = heardVocab[0].Term;
                }
                return Task.FromResult((intent, target));
            },
            ct);
    }

    public async Task<StorytellingInteractResponseDto> InteractVoiceAsync(
        int childProfileId, int sessionId, StorytellingVoiceInteractRequest request, CancellationToken ct = default)
    {
        var startedAt = request.StartedAtTimestamp ?? Stopwatch.GetTimestamp();
        string? transcript = null;
        var spoken = new HeardTurn();
        using var hearings = new Hearings(ct);
        await EnsureEnabledAsync(ct);
        if (request.Audio.Length > ReadAloudPolicy.MaxAudioBytes)
        {
            throw new BadRequestException(ReadAloudPolicy.AudioTooLargeMessage);
        }

        await RequireVoicePermissionAsync(childProfileId, request.Initiator, ct);
        return await ProcessAsync(
            childProfileId,
            sessionId,
            VoiceInputMode,
            request.ClientEventId,
            request.TurnId,
            request.Initiator,
            request.CueId,
            request.PackageRevision,
            request.SceneId,
            request.SegmentId,
            request.PlaybackTimeMs,
            request.CurrentPlaybackRate,
            request.HeardTextRatio,
            async (cancellationToken, heardVocab, at) =>
            {
                // Hết giờ sau lời mời mà bé không nói gì: kể tiếp, không báo "chưa nghe rõ" (ST-TC-29).
                var silence = StorytellingInitiators.Normalize(request.Initiator ?? string.Empty) == StorytellingInitiators.Storyteller
                    ? StorytellingIntents.Skip : StorytellingIntents.Unknown;
                if (request.Audio.Length == 0) return (silence, null);

                if (_conversationOptions.AiFirst)
                    return await UnderstandSpeechAsync(childProfileId, request, hearings, spoken, heardVocab, at, silence, cancellationToken);

                await RequireVoicePermissionAsync(childProfileId, request.Initiator, cancellationToken);
                (string Intent, string? TargetText) resolved = (StorytellingIntents.Unknown, null);
                try
                {
                    var words = await _recognizer.RecognizeAsync(request.Audio, cancellationToken);
                    await RequireVoicePermissionAsync(childProfileId, request.Initiator, cancellationToken);
                    if (words.Count == 0 && silence == StorytellingIntents.Skip) return (silence, null);
                    // Bé chưa biết người kể đang chờ nên gọi tên lần nữa.
                    var said = string.Join(' ', words.Select(word => word.Text));
                    if (StorytellingWakeWord.Match(said) is { Addressed: true, HasQuestion: false }
                        || request.CalledByName && (StorytellingWakeWord.ConfirmsCall(said) || StorytellingWakeWord.IsOnlyACall(words)))
                        return (StorytellingIntents.FixedReply, StorytellingFixedReplies.Listening.Key);
                    if (request.CalledByName) words = StorytellingWakeWord.StripCall(words);
                    words = StorytellingPageRequest.NamePages(words, at);
                    var vocabTerms = heardVocab.Select(v => v.Term).ToArray();
                    resolved = StorytellingIntentResolver.ResolveFromSpeech(words, vocabTerms, out transcript);
                }
                catch (SpeechRecognitionUnavailableException)
                {
                    // Không nghe được thì thử bộ nghe tên gọi bên dưới.
                }

                var childAsks = StorytellingInitiators.Normalize(request.Initiator ?? string.Empty) == StorytellingInitiators.Child;
                // Không có lời mời nào để "đồng ý": bé mới nói nửa câu, mời bé nói tiếp.
                if (childAsks && StorytellingIntentResolver.IsUnfinishedRequest(transcript))
                    return (StorytellingIntents.FixedReply, StorytellingFixedReplies.Listening.Key);
                if (resolved.Intent != StorytellingIntents.Unknown || StorytellingIntentResolver.IsStoryQuestionText(transcript) || !childAsks)
                    return resolved;
                if (await HearPlaybackCommandAsync(childProfileId, request, at, unclear: transcript is null, cancellationToken) is not { } command)
                    return resolved;
                transcript = null;
                return command;
            },
            ct, startedAt, () => _conversationOptions.AiFirst ? spoken.Transcript : transcript, request.PagesPerScene, request.CurrentPage,
            _conversationOptions.AiFirst ? spoken : null,
            async sessionOfTurn =>
            {
                if (!_conversationOptions.AiFirst || request.Audio.Length == 0) return;
                await RequireVoicePermissionAsync(childProfileId, request.Initiator, ct);
                StartHearing(hearings, sessionOfTurn, request.Audio);
            });
    }

    /// <summary>
    /// Bé nói mà bộ nghe câu hỏi không chắc, hoặc ra một câu không phải lệnh cũng không phải câu hỏi (thường là nghe nhầm):
    /// nghe lại bằng bộ nghe tên gọi, vốn nghe câu ngắn tốt hơn. Chỉ nhận lệnh phát; chữ nghe được không đưa cho AI và không lưu.
    /// </summary>
    private async Task<(string Intent, string? TargetText)?> HearPlaybackCommandAsync(
        int childProfileId, StorytellingVoiceInteractRequest request, StorytellingPagePosition at, bool unclear, CancellationToken ct)
    {
        if (_wakePhraseRecognizer is null or { SharesQuestionModel: true }) return null;
        try
        {
            var heard = await _wakePhraseRecognizer.TranscribeAsync(request.Audio, StorytellingWakeWord.PhraseHints, ct);
            await RequireVoicePermissionAsync(childProfileId, request.Initiator, ct);
            if (StorytellingWakeWord.Match(heard) is { Addressed: true, HasQuestion: false })
                return (StorytellingIntents.FixedReply, StorytellingFixedReplies.Listening.Key);
            var command = StorytellingIntentResolver.ResolvePlaybackCommand(
                StorytellingPageRequest.NamePages(StorytellingWakeWord.StripCall(heard.FirstOrDefault()), at));
            return command is null && unclear && request.CalledByName && StorytellingWakeWord.IsCallWithoutRequest(heard)
                ? (StorytellingIntents.FixedReply, StorytellingFixedReplies.Listening.Key) : command;
        }
        catch (SpeechRecognitionUnavailableException)
        {
            return null;
        }
    }

    /// <summary>Gói hội thoại của phiên (<see cref="StorytellingConversationOptions.PackageFor"/>); null = truyện không có hội thoại.</summary>
    private async Task<StorytellingPackageState?> LoadConversationPackageAsync(
        ReadingSession session, int versionId, CancellationToken ct, ParentStoryPackage? parentPackage = null)
    {
        parentPackage ??= await ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct);
        var approved = _storytellingPackages is null ? null
            : await _storytellingPackages.LoadApprovedForVersionAsync(session.StoryId, versionId, ct);
        return _conversationOptions.PackageFor(approved, parentPackage, session.StoryId, versionId);
    }

    /// <summary>Chế độ "Chỉ nghe" (như giờ ngủ): người kể không được mời bé trò chuyện; bé tự hỏi thì vẫn được (ST-TC-30).</summary>
    private async Task<bool> IsListenOnlyAsync(ReadingSession session, CancellationToken ct) =>
        await _unitOfWork.Repository<ReadingProgress>().FirstOrDefaultAsync(
            row => row.ChildProfileId == session.ChildProfileId && row.StoryId == session.StoryId,
            cancellationToken: ct) is { ListenOnly: true };

    private async Task<StorytellingInteractResponseDto> ProcessAsync(
        int childProfileId,
        int sessionId,
        string inputMode,
        string clientEventId,
        string turnId,
        string initiator,
        string? cueId,
        int? packageRevision,
        int sceneId,
        int segmentId,
        int playbackTimeMs,
        double? currentPlaybackRate,
        double? heardTextRatio,
        Func<CancellationToken, IReadOnlyList<StoryVocabulary>, StorytellingPagePosition, Task<(string Intent, string? TargetText)>> resolveIntent,
        CancellationToken ct,
        long? voiceStartedAt = null,
        Func<string?>? readTranscript = null,
        IReadOnlyList<int>? pagesPerScene = null,
        int? currentPage = null,
        HeardTurn? heard = null,
        Func<int, Task>? beginHearing = null)
    {
        var startedAt = voiceStartedAt ?? Stopwatch.GetTimestamp();
        if (string.IsNullOrWhiteSpace(clientEventId) || clientEventId.Length > 100
            || string.IsNullOrWhiteSpace(turnId) || turnId.Length > 100
            || !StorytellingInitiators.IsValid(initiator)
            || cueId is { Length: > 100 })
        {
            throw new BadRequestException("Yêu cầu hội thoại không hợp lệ.");
        }

        var safeClientEventId = clientEventId.Trim();
        var safeTurnId = turnId.Trim();
        var safeTimeMs = Math.Max(0, playbackTimeMs);
        var currentRate = Math.Clamp(currentPlaybackRate ?? 1.0, MinPlaybackRate, MaxPlaybackRate);

        var session = await RequireActiveSessionAsync(childProfileId, sessionId, ct, allowFinished: true);
        var settings = await LoadStorytellingSettingsAsync(childProfileId, ct);
        if (!settings.ConversationEnabled)
        {
            _sessionMemory.ClearSession(session.Id);
            throw StorytellingConversationOptions.Disabled();
        }
        // Gửi lại một sự kiện đã xử lý xong (mất phản hồi trên đường về) thì trả lại kết quả cũ, trước khi kiểm gói/lời mời:
        // gói đổi bản hoặc bật giờ ngủ sau lượt đó không được biến lần gửi lại thành 409.
        if (_turnGuard.TryGetDuplicateEvent(session.Id, safeClientEventId, out var duplicateResponse))
        {
            return duplicateResponse with { Duplicate = true };
        }
        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var version = await _unitOfWork.Repository<StoryVersion>().GetByIdAsync(versionId, ct);
        if (version == null || version.IsDeleted || version.StoryId != session.StoryId)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }

        var parentPackage = await ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct);
        var manifest = ChildListeningCatalog.ManifestOf(parentPackage);
        var catalog = await ChildListeningCatalog.LoadAsync(_unitOfWork, session, versionId, manifest, ct);

        var currentScene = catalog.Scenes.FirstOrDefault(s => s.Id == sceneId)
                           ?? throw new NotFoundException("Cảnh truyện", sceneId);
        var currentSegment = catalog.Segments.FirstOrDefault(seg => seg.Id == segmentId && seg.StorySceneId == currentScene.Id)
                             ?? throw new NotFoundException("Đoạn truyện", segmentId);

        // Không có gói đã duyệt và AI trực tiếp không bật thì không có hội thoại: không phát câu mẫu chưa ai duyệt cho bé.
        var approvedPackage = await LoadConversationPackageAsync(session, versionId, ct, parentPackage)
                              ?? throw StorytellingConversationOptions.Disabled();
        if (packageRevision != approvedPackage?.PackageRevision)
        {
            _sessionMemory.ClearSession(session.Id);
            throw new ConflictException("STALE_STORYTELLING_PACKAGE");
        }
        if (StorytellingInitiators.Normalize(initiator) == StorytellingInitiators.Storyteller
            && (settings.BedtimeMode || await IsListenOnlyAsync(session, ct) || string.IsNullOrWhiteSpace(cueId) || approvedPackage?.Items.Any(item =>
                item.SceneId == sceneId && item.SegmentId == segmentId
                && item.PartKey == StorytellingAudioCatalog.Invite && item.CueId == cueId) != true))
            throw new ConflictException("STORYTELLING_CUE_UNAVAILABLE");

        var defaultResume = new StorytellingResumePointDto(currentScene.Id, currentSegment.Id, safeTimeMs);
        if (!_turnGuard.TryClaimTurn(session.Id, safeTurnId))
        {
            var lateTurnResponse = new StorytellingInteractResponseDto(
                safeTurnId,
                StorytellingIntents.Skip,
                StorytellingActions.Continue,
                null,
                null,
                null,
                false,
                true,
                defaultResume);
            _turnGuard.RecordResolution(session.Id, safeClientEventId, safeTurnId, lateTurnResponse);
            return lateTurnResponse;
        }

        var trace = new IntentTrace { Heard = heard };
        try
        {
            // Nghe ngay trong lúc còn đọc phần truyện đã nghe, không đợi đọc xong mới nghe.
            if (beginHearing is not null) await beginHearing(session.Id);
            var response = await ResolveClaimedTurnAsync(
                session, versionId, parentPackage, manifest, catalog, currentScene, currentSegment,
                approvedPackage, safeTurnId, StorytellingInitiators.Normalize(initiator), currentRate, heardTextRatio, defaultResume, resolveIntent, trace, startedAt, readTranscript, pagesPerScene, currentPage, ct);
            if (readTranscript is not null)
            {
                response = await AcknowledgeRetellingAsync(response, trace, readTranscript(), ct);
                response = _conversationOptions.AiFirst && response is { IsFallback: true, ResolvedIntent: StorytellingIntents.Unknown } && readTranscript() is null
                    ? await SayMissedAsync(response, ct)
                    : ClarifyFallback(response, trace, session.Id, readTranscript());
            }
            if (session.Status == SessionStatus.Completed) response = await RephraseAfterStoryAsync(response, ct);
            else if (trace.HeardItAll && StorytellingAfterStory.RephraseWhenAllHeard(response, trace.FinishedNow) is { } nothingLeft)
                response = response with
                {
                    ResponseText = nothingLeft, ResponseAudioUrl = await SpeakInfoAsync(nothingLeft, ct), ReplyKey = null,
                    ApprovedItemId = null, IsApprovedResponse = false
                };
            response = await SpeakSharedFallbackAsync(response, ct);
            trace.UnansweredKind = UnansweredKind(response, readTranscript?.Invoke());
            await RequireActiveSessionAsync(childProfileId, sessionId, ct, allowFinished: true);
            ct.ThrowIfCancellationRequested();
            await LogTurnAsync(session.Id, safeClientEventId, StorytellingInitiators.Normalize(initiator), cueId,
                inputMode, currentScene.Id, currentSegment.Id, safeTimeMs, response, trace, startedAt, ct);
            if (approvedPackage is not null)
            {
                await UpdateSessionMemoryAfterTurnAsync(
                    session, versionId, approvedPackage.PackageRevision, response, trace, readTranscript, ct);
                if (response.Action != StorytellingActions.Stop) RememberFocus(session, approvedPackage, catalog.Segments, readTranscript?.Invoke(), response);
            }
            if (trace.AlsoDo is { } command) response = await WithCommandAsync(response, command, ct);
            // A duplicate must not replay a response picked under consent that may since have been withdrawn.
            var replay = trace.Source is "ai" or "grounded_ai"
                ? new StorytellingInteractResponseDto(safeTurnId, StorytellingIntents.Skip,
                    StorytellingActions.Continue, null, null, null, false, true, response.Resume)
                : response;
            _turnGuard.RecordResolution(session.Id, safeClientEventId, safeTurnId, replay);
            return heard?.Transcript is { } shown && StorytellingUnsafeWords.Find(shown) is null
                   && StorytellingUtterancePrivacy.Sanitize(shown, null) is not null
                ? response with { HeardText = shown } : response;
        }
        catch
        {
            _turnGuard.ReleaseTurn(session.Id, safeTurnId);
            if (trace.AiReserved && _aiDispatchLimiter is not null)
            {
                try { await _aiDispatchLimiter.ReleaseAsync(session.Id, safeTurnId, CancellationToken.None); }
                catch (Exception) { /* Không trả được chỗ thì lần gửi lại dùng từ khóa; không che lỗi gốc. */ }
            }
            throw;
        }
    }

    /// <summary>
    /// Ghi một dòng TelemetryLog cho lượt đã phân giải (ST-BR-18: lượt trùng hoặc đến muộn không vào đây).
    /// Chỉ lưu siêu dữ liệu điều phối; không lưu transcript, audio hay nội dung phản hồi.
    /// </summary>
    private async Task LogTurnAsync(
        int sessionId,
        string clientEventId,
        string initiator,
        string? cueId,
        string inputMode,
        int sceneId,
        int segmentId,
        int playbackTimeMs,
        StorytellingInteractResponseDto response,
        IntentTrace trace,
        long startedAt,
        CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            turnId = response.TurnId,
            clientEventId,
            initiator,
            cueId,
            inputMode,
            intent = response.ResolvedIntent,
            action = response.Action,
            fallback = response.IsFallback,
            approvedItemId = response.ApprovedItemId,
            sceneId,
            segmentId,
            playbackTimeMs,
            intentSource = trace.Source,
            unansweredKind = trace.UnansweredKind,
            answerSource = response.AnswerSource,
            selectedFactIds = trace.SelectedFactIds,
            citedFactIds = trace.CitedFactIds,
            verificationOutcome = trace.VerificationOutcome,
            aiLatencyMs = trace.AiLatencyMs,
            verifyLatencyMs = trace.VerifyLatencyMs,
            ttsLatencyMs = trace.TtsLatencyMs,
            askedParts = trace.AskedParts,
            answeredParts = trace.AnsweredParts,
            alsoDid = trace.AlsoDo?.ResolvedIntent,
            twoHearings = trace.Heard is null ? (bool?)null : trace.Heard.Other is not null,
            latencyMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds
        });
        await _unitOfWork.Repository<TelemetryLog>().AddAsync(new TelemetryLog
        {
            ReadingSessionId = sessionId,
            EventType = TelemetryEventType.StorytellingTurn,
            EventPayload = payload,
            OccurredAt = DateTime.UtcNow
        }, ct);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task UpdateSessionMemoryAfterTurnAsync(
        ReadingSession session,
        int versionId,
        int packageRevision,
        StorytellingInteractResponseDto response,
        IntentTrace trace,
        Func<string?>? readTranscript,
        CancellationToken ct)
    {
        if (response.Action == StorytellingActions.Stop)
        {
            _sessionMemory.ClearSession(session.Id);
            return;
        }

        // Điều bé nói về mình (buồn, đau, bị đánh…) không được giữ lại để gửi kèm câu hỏi sau cho AI.
        if (response.ReplyKey is not null || response.AnswerSource == "story_data") return;

        if (response.IsFallback
            || response.Action != StorytellingActions.PlayApprovedResponse
            || string.IsNullOrWhiteSpace(response.ResponseText))
        {
            return;
        }

        var sanitizedUtterance = trace.SanitizedUtteranceForMemory;
        if (string.IsNullOrEmpty(sanitizedUtterance))
        {
            if (_aiConsent is null || readTranscript?.Invoke() is not { } rawTranscript || string.IsNullOrWhiteSpace(rawTranscript))
                return;

            var child = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(
                value => value.Id == session.ChildProfileId && !value.IsDeleted, cancellationToken: ct);
            if (child is null) return;

            if (!await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, ct))
            {
                _sessionMemory.ClearSession(session.Id);
                return;
            }

            sanitizedUtterance = StorytellingUtterancePrivacy.Sanitize(rawTranscript, child.Nickname);
            if (string.IsNullOrEmpty(sanitizedUtterance)) return;
        }

        _sessionMemory.RecordTurn(
            session.Id, session.ChildProfileId, versionId, packageRevision, sanitizedUtterance, response.ResponseText,
            await MemoryTurnsAsync(ct));
    }

    /// <summary>Số lượt gần nhất Admin cho Tale nhớ. Đọc lỗi thì dùng mặc định, không làm hỏng câu trả lời của bé.</summary>
    private async Task<int> MemoryTurnsAsync(CancellationToken ct)
    {
        var fallback = SystemSettingCatalog.Get(SystemSettingKeys.TaleMemoryTurns).Default;
        if (_settings is null) return fallback;
        try
        {
            return await _settings.GetIntAsync(SystemSettingKeys.TaleMemoryTurns, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return fallback;
        }
    }

    private async Task<StorytellingInteractResponseDto> ResolveClaimedTurnAsync(
        ReadingSession session,
        int versionId,
        ParentStoryPackage? parentPackage,
        ParentPackageManifest? manifest,
        ChildListeningCatalog.Loaded catalog,
        StoryScene currentScene,
        StorySegment currentSegment,
        StorytellingPackageState? approvedPackage,
        string safeTurnId,
        string initiator,
        double currentRate,
        double? heardTextRatio,
        StorytellingResumePointDto defaultResume,
        Func<CancellationToken, IReadOnlyList<StoryVocabulary>, StorytellingPagePosition, Task<(string Intent, string? TargetText)>> resolveIntent,
        IntentTrace trace,
        long startedAt,
        Func<string?>? readTranscript,
        IReadOnlyList<int>? pagesPerScene,
        int? currentPage,
        CancellationToken ct)
    {
        var telemetry = await _unitOfWork.Repository<TelemetryLog>().FindAsync(
            log => log.ReadingSessionId == session.Id && !log.IsDeleted, cancellationToken: ct);
        var heardThisTime = StorytellingHeardContextResolver.Build(telemetry);
        var heardContext = session.Status == SessionStatus.Completed
                           || await HasHeardWholeStoryAsync(session, versionId, catalog, telemetry, heardThisTime, ct)
            ? StorytellingHeardContext.WholeStory(catalog.Scenes, catalog.Segments)
            : heardThisTime;
        var currentSceneAccessible = heardContext.IsSceneAccessible(currentScene.SceneIndex);
        var heardSegments = _conversationOptions.AiFirst
                ? heardContext.KnownSegments(catalog.Scenes, catalog.Segments, currentScene)
                : heardContext.FilterHeardSegments(catalog.Scenes, catalog.Segments, currentScene);
        var futureSegments = catalog.Segments.Except(heardSegments).ToList();
        var sceneFullyHeard = catalog.Segments.Where(segment => segment.StorySceneId == currentScene.Id)
            .All(heardSegments.Contains);
        // Đoạn đang kể dở: các câu bé đã nghe trọn vẹn cũng là phần đã nghe; phần còn lại vẫn là chưa kể.
        var (partialHeard, partialUnheard) = currentSceneAccessible && futureSegments.Contains(currentSegment)
            ? StorytellingPartialScene.Split(currentSegment.TextContent, heardTextRatio)
            : (string.Empty, currentSegment.TextContent);
        string UnheardTextOf(StorySegment segment) => segment.Id == currentSegment.Id ? partialUnheard : segment.TextContent;
        var heardText = string.Join('\n', heardSegments.Select(seg => seg.TextContent).Append(partialHeard));
        var futureText = string.Join('\n', futureSegments.Select(UnheardTextOf));
        var normalizedHeard = StorytellingIntentResolver.NormalizeText(heardText);
        var normalizedFuture = StorytellingIntentResolver.NormalizeText(futureText);
        trace.NormalizedHeard = normalizedHeard;
        trace.HeardItAll = normalizedHeard.Length > 0 && normalizedFuture.Length == 0;
        trace.FinishedNow = trace.HeardItAll && heardThisTime.HasReachedTheEnd(catalog.Scenes, catalog.Segments)
                            && currentScene.SceneIndex == catalog.Scenes.Max(scene => scene.SceneIndex);
        var partialScene = partialHeard.Length == 0 ? null : new StorytellingPartialScene(
            currentScene.SceneIndex, currentSegment.Id, normalizedHeard,
            StorytellingIntentResolver.NormalizeText(string.Join('\n', heardSegments
                .Where(segment => segment.StorySceneId == currentScene.Id)
                .Select(segment => segment.TextContent).Append(partialHeard))),
            StorytellingIntentResolver.NormalizeText(string.Join('\n',
                futureSegments.Where(segment => segment.StorySceneId == currentScene.Id).Select(UnheardTextOf))));

        var allowedVocabIds = manifest?.VocabularyIds.ToList() ?? [];
        var vocabulary = await _unitOfWork.Repository<StoryVocabulary>().FindAsync(
            word => word.StoryVersionId == versionId
                    && word.ParentStoryPackageId == session.ParentStoryPackageId
                    && (parentPackage == null || allowedVocabIds.Contains(word.Id))
                    && !word.IsDeleted,
            cancellationToken: ct);

        var heardVocab = vocabulary
            .Where(word => ContainsNormalizedTerm(normalizedHeard, word.Term))
            .OrderBy(word => word.Id)
            .ToList();
        var futureOnlyVocab = vocabulary
            .Where(word => !ContainsNormalizedTerm(normalizedHeard, word.Term)
                           && ContainsNormalizedTerm(normalizedFuture, word.Term))
            .ToList();

        // Mới sang trang mà chưa nghe trọn câu nào thì "đoạn vừa nghe" là đoạn liền trước.
        var pageLimit = sceneFullyHeard ? null : currentPage;
        var position = PositionOf(session, catalog, currentScene, currentSegment, heardTextRatio, heardContext, heardThisTime, telemetry,
            pagesPerScene, currentPage, pageLimit, currentSceneAccessible);
        if (approvedPackage is not null)
            position = position with { Asked = _sessionMemory.GetSection(session.Id, approvedPackage.StoryVersionId, approvedPackage.PackageRevision) };
        var (intent, targetText) = await resolveIntent(ct, heardVocab, position);
        var sceneNow = currentScene;
        async Task<StorytellingInteractResponseDto?> ReplayAsync(string asked, string? target) =>
            asked == StorytellingIntents.Repeat && StorytellingPageRequest.Parse(target) is { Count: > 0 } requestedPages
                ? await ResolvePageReplayAsync(safeTurnId, requestedPages, pagesPerScene, catalog.Scenes, sceneNow,
                    pageLimit, currentSceneAccessible, heardContext, defaultResume, approvedPackage, ct) : null;
        if (await ReplayAsync(intent, targetText) is { } replay) return replay;
        if (trace.Heard?.Command is { } also)
            trace.AlsoDo = await ReplayAsync(also.Intent, also.TargetText) ?? PlaybackResponse(safeTurnId, also.Intent, currentRate, defaultResume);
        var topicContext = approvedPackage is null ? null : new TopicContext(
            session, safeTurnId, initiator, catalog.Scenes, currentScene, currentSegment, currentSceneAccessible, heardContext,
            catalog.Segments, heardSegments, partialHeard, partialScene, normalizedHeard, normalizedFuture, approvedPackage,
            defaultResume, pagesPerScene, currentPage, trace, startedAt);
        var spoken = readTranscript?.Invoke();
        var normalizedQuestion = StorytellingIntentResolver.NormalizeText(spoken ?? targetText);
        var detail = StorytellingTopicMatcher.WithoutSection(normalizedQuestion);
        var scoped = detail != normalizedQuestion && intent is (StorytellingIntents.Unknown or StorytellingIntents.Explain
            or StorytellingIntents.CharacterInfo or StorytellingIntents.WordMeaning);
        IReadOnlyList<RequestedSection>? sections = null;
        if (scoped && approvedPackage is not null && topicContext is not null)
        {
            (var requested, var stop) = await RequestedScenesAsync(normalizedQuestion, intent, topicContext, ct);
            if (stop is not null) return stop;
            RememberSection(topicContext, requested[^1].Page > 0 ? requested[^1].Page : currentPage ?? 0);
            if (requested[0].Page > 0) sections = requested;
            var scene = requested.FirstOrDefault(item => item.Scene.Id == currentScene.Id)?.Scene ?? requested[^1].Scene;
            var index = scene.SceneIndex;
            var requestedIds = requested.Select(item => item.Scene.Id).ToHashSet();
            if (!heardContext.IsSceneAccessible(index))
                return await ResolveFallbackAsync(safeTurnId, StorytellingIntents.FutureSpoiler, defaultResume,
                    approvedPackage, currentScene.Id, StorytellingAudioCatalog.FallbackFuture, ct);
            if (index != currentScene.SceneIndex)
            {
                partialHeard = string.Empty;
                partialScene = null;
            }
            currentScene = scene;
            heardSegments = heardSegments.Where(segment => requestedIds.Contains(segment.StorySceneId)).ToList();
            if (heardSegments.Count == 0 && partialHeard.Length == 0)
                return Reply(StorytellingFixedReplies.SectionUnfinished, safeTurnId, defaultResume, intent, isFallback: true);
            var ids = catalog.Segments.Where(segment => requestedIds.Contains(segment.StorySceneId)).Select(segment => segment.Id).ToHashSet();
            sceneFullyHeard = heardSegments.Count == ids.Count;
            normalizedHeard = StorytellingIntentResolver.NormalizeText(string.Join(' ', heardSegments.Select(segment => segment.TextContent).Append(partialHeard)));
            if (partialScene is not null)
                partialScene = new StorytellingPartialScene(index, currentSegment.Id, normalizedHeard, normalizedHeard,
                    StorytellingIntentResolver.NormalizeText(string.Join(' ', futureSegments.Where(segment => ids.Contains(segment.Id)).Select(UnheardTextOf))));
            heardVocab = heardVocab.Where(word => ContainsNormalizedTerm(normalizedHeard, word.Term)).ToList();
            approvedPackage = approvedPackage with
            {
                Items = approvedPackage.Items.Where(item => requestedIds.Contains(item.SceneId)).ToList(),
                Facts = approvedPackage.Facts?.Where(fact => fact.EvidenceSegmentIds is { Count: > 0 }
                    && fact.EvidenceSegmentIds.All(ids.Contains)).ToList()
            };
            (intent, targetText) = StorytellingIntentResolver.ResolveContentQuestion(
                StorytellingIntentResolver.NormalizeText(detail), heardVocab.Select(word => word.Term).ToList());
        }
        // "Em thích bạn Miu", "hay quá": AI là chính thì đáp đúng điều bé kể; câu vui có sẵn chỉ dùng khi AI không đáp được.
        var sharesJoy = _conversationOptions.AiFirst && intent == StorytellingIntents.FixedReply
                        && targetText == StorytellingFixedReplies.FeelHappy.Key;
        // "Hôm nay là ngày gì" khi truyện có kể hôm nay là ngày gì: hỏi về truyện, không phải hỏi chuyện ngoài.
        var asksStoryDay = _conversationOptions.AiFirst && intent == StorytellingIntents.FixedReply
                           && targetText == StorytellingFixedReplies.OffTopic.Key
                           && StorytellingChildQuestion.AsksOfTheStoryDay(normalizedQuestion, normalizedHeard);
        if (sharesJoy || asksStoryDay) (intent, targetText) = (StorytellingIntents.Unknown, spoken);
        // "Truyện tên gì và vì sao Thỏ khóc": câu có sẵn chỉ đáp được một ý, để AI đáp cả hai.
        IReadOnlyList<string>? aboutStory = null;
        if (_conversationOptions.AiFirst && topicContext is not null && spoken is not null
            && intent is StorytellingIntents.StoryTitle or StorytellingIntents.StoryProgress or StorytellingIntents.StoryCharacters
                or StorytellingIntents.StoryContent or StorytellingIntents.Unknown or StorytellingIntents.WordMeaning
                or StorytellingIntents.Explain or StorytellingIntents.CharacterInfo or StorytellingIntents.Recap
            && StorytellingSpokenRequest.AsksSeveralThings(normalizedQuestion))
        {
            var info = new List<string?>();
            var asked = StorytellingSpokenRequest.Parts(normalizedQuestion);
            if (asked.Any(StorytellingTopicMatcher.AsksTitle)) info.Add(await StoryInfoAsync(StorytellingIntents.StoryTitle, topicContext, ct));
            if (asked.Any(StorytellingTopicMatcher.AsksProgress)) info.Add(await StoryInfoAsync(StorytellingIntents.StoryProgress, topicContext, ct));
            aboutStory = info.OfType<string>().ToArray();
            if (intent is StorytellingIntents.StoryTitle or StorytellingIntents.StoryProgress or StorytellingIntents.StoryCharacters
                or StorytellingIntents.StoryContent)
                (intent, targetText) = (StorytellingIntents.Unknown, spoken);
        }
        // Danh sách nhân vật soạn sẵn hay thiếu người: AI đọc truyện mà đếm, danh sách đó chỉ dùng khi AI không đáp được.
        // Hỏi nhân vật của cả truyện thì đáp được ngay lúc vừa mở truyện: AI đọc cả phần chưa kể, lời đáp chỉ có con số và tên.
        var wholeCast = _conversationOptions.AiFirst && !scoped && intent is StorytellingIntents.StoryCharacters or StorytellingIntents.Unknown
                            or StorytellingIntents.Explain or StorytellingIntents.CharacterInfo
                        && StorytellingTopicMatcher.AsksWholeCast(normalizedQuestion);
        var asksCharacters = _conversationOptions.AiFirst && (wholeCast || intent == StorytellingIntents.StoryCharacters) && !string.IsNullOrWhiteSpace(spoken);
        if (asksCharacters) (intent, targetText) = (StorytellingIntents.Unknown, spoken);
        if (topicContext is not null && await ResolveTopicAsync(intent, targetText, topicContext, ct) is { } topicReply)
            return topicReply;
        // Không có sẵn danh sách nhân vật, tên truyện…: hỏi như câu hỏi nội dung bình thường.
        if (intent is StorytellingIntents.StoryCharacters or StorytellingIntents.StoryTitle)
            (intent, targetText) = (StorytellingIntents.Unknown, readTranscript?.Invoke());
        if (targetText is { Length: > 120 }) targetText = targetText[..120];
        // Đã nghe hết truyện thì không còn gì để tiết lộ: câu hỏi về kết thúc được trả lời như câu hỏi thường.
        if (intent == StorytellingIntents.FutureSpoiler && normalizedFuture.Length == 0 && heardSegments.Count > 0)
            intent = StorytellingIntents.Unknown;

        if (!currentSceneAccessible && intent is StorytellingIntents.Explain or StorytellingIntents.Recap
                or StorytellingIntents.WordMeaning or StorytellingIntents.CharacterInfo)
        {
            return await ResolveFallbackAsync(safeTurnId, StorytellingIntents.FutureSpoiler, defaultResume,
                approvedPackage, currentScene.Id, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        // Cảnh đã nghe hết: có lời kể và mọi đoạn đều đã nghe. Cảnh bé lật qua không tính.
        var heardScenes = catalog.Scenes
            .Where(scene =>
            {
                var sceneSegments = catalog.Segments.Where(segment => segment.StorySceneId == scene.Id).ToList();
                return sceneSegments.Count > 0 && sceneSegments.All(heardSegments.Contains);
            })
            .ToList();
        var previousSceneId = heardScenes
            .Where(scene => scene.SceneIndex < currentScene.SceneIndex)
            .OrderByDescending(scene => scene.SceneIndex)
            .Select(scene => (int?)scene.Id)
            .FirstOrDefault();
        var bank = new BankContext(
            currentScene.SceneIndex, heardScenes.Select(scene => scene.SceneIndex).ToHashSet(), normalizedHeard, partialScene);

        // AI là chính: AI hiểu và trả lời trước; quy tắc và câu có sẵn bên dưới chỉ dùng khi AI không trả lời được. Nghĩa của từ mà
        // tác giả đã soạn thì đọc luôn; chữ không an toàn vẫn theo câu đã duyệt. "Nếu… thì sao" thì AI chỉ kể lại việc thật, không nghĩ thêm.
        var aiTried = false;
        if (_conversationOptions.AiFirst && approvedPackage is not null && (currentSceneAccessible || wholeCast)
            && intent is (StorytellingIntents.Unknown or StorytellingIntents.WordMeaning or StorytellingIntents.Explain
                or StorytellingIntents.CharacterInfo or StorytellingIntents.Recap)
            && (heardSegments.Count > 0 || partialHeard.Length > 0 || wholeCast)
            && readTranscript?.Invoke() is { } said && !string.IsNullOrWhiteSpace(said)
            && StorytellingIntentResolver.NormalizeText(said) is var plain && StorytellingChildQuestion.IsWhatIf(plain) is var supposes
            && (supposes ? StorytellingChildQuestion.DeedSupposed(plain) : said) is { } toAnswer
            && StorytellingUnsafeWords.Find(said) is null
            && !AsksPreparedWord(intent, targetText, heardVocab))
        {
            aiTried = true;
            var (toRead, partOfScene, partRead, textRead, textUnread) = wholeCast
                ? (catalog.Segments, null, string.Empty, StorytellingIntentResolver.NormalizeText(string.Join('\n', catalog.Segments.Select(segment => segment.TextContent))), string.Empty)
                : (heardSegments, partialScene, partialHeard, normalizedHeard, normalizedFuture);
            var byAi = await TryResolveGroundedFactsAsync(
                session, approvedPackage, catalog.Scenes, currentScene.Id, initiator, toRead, partOfScene, partRead,
                textRead, textUnread, toAnswer,
                await ResolveFallbackAsync(safeTurnId, intent, defaultResume, approvedPackage, currentScene.Id, StorytellingAudioCatalog.FallbackNoAnswer, ct),
                trace, startedAt, ct, scoped: scoped, sections: sections, aboutStory: wholeCast ? null : aboutStory, wholeCast: wholeCast,
                at: StorytellingPageRequest.MayBeMove(said) && !StorytellingIntentResolver.IsStoryQuestionText(said) ? position : null,
                closing: supposes ? StorytellingFixedReplies.OnlySupposedText : null);
            if (trace.GoToPage is { } wanted)
                return await ResolvePageReplayAsync(safeTurnId, [wanted], pagesPerScene, catalog.Scenes, sceneNow,
                    pageLimit, currentSceneAccessible, heardContext, defaultResume, approvedPackage, ct);
            if (!byAi.IsFallback || trace.Source == "grounded_unheard") return byAi;
        }
        if (asksCharacters && topicContext is not null
            && await ResolveTopicAsync(StorytellingIntents.StoryCharacters, null, topicContext, ct) is { } prepared)
            return prepared;
        if (sharesJoy)
        {
            trace.Source = FixedReplySource;
            return Reply(StorytellingFixedReplies.FeelHappy, safeTurnId, defaultResume);
        }

        var question = currentSceneAccessible && topicContext is not null
                       && intent is StorytellingIntents.Unknown or StorytellingIntents.WordMeaning or StorytellingIntents.Explain
                           or StorytellingIntents.CharacterInfo
            ? StorytellingIntentResolver.NormalizeText(readTranscript?.Invoke()) : string.Empty;
        StorytellingInteractResponseDto? known = null;
        if (question.Length > 0 && topicContext is not null)
        {
            // "Nếu… thì sao": mời em tự tưởng tượng. Không để AI nghĩ tình tiết mới vì chưa có người lớn duyệt.
            if (StorytellingChildQuestion.IsWhatIf(question) && approvedPackage is not null)
            {
                if (StorytellingUnsafeWords.Find(question) is not null)
                    return Reply(StorytellingFixedReplies.WordUnknown, safeTurnId, defaultResume, StorytellingIntents.Explain, isFallback: true);
                return await SpeakInfoAsync(StorytellingIntents.Explain, StorytellingFixedReplies.ImagineText, topicContext, ct);
            }

            if (!scoped)
            {
                (var understood, known) = await ResolveApprovedQuestionAsync(question, topicContext, bank, ct);
                if (understood is not null) return understood;
            }
        }

        var response = await BuildGroundedResponseAsync(
            safeTurnId,
            intent,
            targetText,
            currentRate,
            defaultResume,
            currentScene.Id,
            previousSceneId,
            bank,
            heardSegments.LastOrDefault(segment => segment.StorySceneId == currentScene.Id),
            sceneFullyHeard,
            heardSegments,
            normalizedHeard,
            normalizedFuture,
            heardVocab,
            futureOnlyVocab,
            parentPackage,
            catalog.Assets,
            approvedPackage,
            ct);

        if (!currentSceneAccessible || approvedPackage is null || readTranscript?.Invoke() is not { } transcript
            || !response.IsFallback
            || response.ResolvedIntent is not (StorytellingIntents.Unknown or StorytellingIntents.WordMeaning
                or StorytellingIntents.Explain or StorytellingIntents.CharacterInfo or StorytellingIntents.Recap))
            return response;

        // Bạo lực, tự hại, tình dục, ma tuý: không để AI soạn lời, nhờ người lớn giải thích.
        if (StorytellingUnsafeWords.Find(transcript) is not null)
            return Reply(StorytellingFixedReplies.WordUnknown, safeTurnId, defaultResume, response.ResolvedIntent, isFallback: true);

        var hasGroundingContext = approvedPackage.Facts is { Count: > 0 }
            || heardSegments.Count > 0 || partialHeard.Length > 0;
        if (hasGroundingContext)
        {
            if (!aiTried)
                response = await TryResolveGroundedFactsAsync(
                    session, approvedPackage, catalog.Scenes, currentScene.Id, initiator, heardSegments, partialScene,
                    partialHeard, normalizedHeard, normalizedFuture, transcript, response, trace, startedAt, ct, scoped: scoped, sections: sections);
            // Dữ kiện không đủ để soạn lời đáp thì câu đã duyệt trong kho vẫn có thể trả lời được.
            // Không thử tiếp khi bé hỏi phần chưa nghe, đã hết giờ, hết lượt AI hoặc bị thu hồi quyền.
            if (!response.IsFallback || trace.Source is not ("keyword" or "grounded_insufficient"
                    or "grounded_out_of_story" or "grounded_rejected"))
                return response.IsFallback ? known ?? response : response;
        }

        var groundedSource = trace.Source;
        var turnBudget = hasGroundingContext && groundedSource != "keyword" ? GroundedTurnBudget : TurnBudget;
        var summarySceneId = scoped || groundedSource is "grounded_insufficient" or "grounded_out_of_story" or "grounded_rejected"
            ? (int?)null
            : (sceneFullyHeard ? currentScene.Id : previousSceneId);
        var answer = await TryResolveAiIntentAsync(session, approvedPackage, bank, heardVocab,
            parentPackage, catalog.Assets, summarySceneId,
            transcript, response, trace, turnBudget, startedAt, ct);
        // Không tìm thêm được gì thì nhật ký giữ lý do của bước dữ kiện.
        if (answer.IsFallback && groundedSource != "keyword") trace.Source = groundedSource;
        return answer.IsFallback ? known ?? answer : answer;
    }

    /// <summary>
    /// "Nghe lại đoạn 1 đoạn 2": số đoạn là số trang bé thấy trên màn. Chỉ mở lại trang đã tới (đã mở trong phiên, đứng trước
    /// trang đang đọc, hoặc truyện đã nghe hết); trang chưa tới thì không nhảy để không lộ phần sau.
    /// </summary>
    private async Task<StorytellingInteractResponseDto> ResolvePageReplayAsync(
        string turnId, IReadOnlyList<int> requested, IReadOnlyList<int>? pagesPerScene, IReadOnlyCollection<StoryScene> scenes,
        StoryScene currentScene, int? lastPageOfCurrentScene, bool currentSceneAccessible, StorytellingHeardContext heardContext,
        StorytellingResumePointDto resume, StorytellingPackageState? package, CancellationToken ct)
    {
        var sceneOfPage = SceneOfPages(scenes, pagesPerScene);
        var existing = requested.Where(page => page <= sceneOfPage.Count).ToList();
        if (existing.Count == 0)
        {
            return NoSuchPage(turnId, StorytellingIntents.Repeat, sceneOfPage.Count, resume);
        }

        var reached = existing
            .Where(page => IsReached(page, sceneOfPage, currentScene, lastPageOfCurrentScene, currentSceneAccessible, heardContext)).ToList();
        if (reached.Count == 0)
        {
            return await ResolveFallbackAsync(turnId, StorytellingIntents.FutureSpoiler, resume, package,
                currentScene.Id, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        var list = JoinNames(reached.Select(page => $"đoạn {page}").ToList());
        return new StorytellingInteractResponseDto(turnId, StorytellingIntents.Repeat, StorytellingActions.ReplaySegment,
            $"Mình cùng nghe lại {list} nhé.", null, null, false, false, resume with { PlaybackTimeMs = 0 }, ReplayPages: reached);
    }

    private async Task<StorytellingInteractResponseDto> BuildGroundedResponseAsync(
        string turnId,
        string intent,
        string? targetText,
        double currentRate,
        StorytellingResumePointDto defaultResume,
        int currentSceneId,
        int? previousSceneId,
        BankContext bank,
        StorySegment? currentSegment,
        bool sceneFullyHeard,
        IReadOnlyList<StorySegment> heardSegments,
        string normalizedHeard,
        string normalizedFuture,
        IReadOnlyList<StoryVocabulary> heardVocab,
        IReadOnlyList<StoryVocabulary> futureOnlyVocab,
        ParentStoryPackage? parentPackage,
        IReadOnlyList<MediaAsset> packageAssets,
        StorytellingPackageState? approvedPackage,
        CancellationToken ct)
    {
        if (PlaybackResponse(turnId, intent, currentRate, defaultResume) is { } playback) return playback;
        switch (intent)
        {
            case StorytellingIntents.Agree:
            {
                var approved = await ResolveApprovedItemAsync(approvedPackage, currentSceneId, StorytellingAudioCatalog.Agree, ct);
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.PlayApprovedResponse,
                    approved?.Text ?? "Tuyệt quá! Mình cùng nghe tiếp xem chuyện gì xảy ra nhé.",
                    approved?.AudioUrl, null, false, false, defaultResume, approved?.ItemId, approved is not null);
            }

            case StorytellingIntents.Decline:
            {
                var approved = await ResolveApprovedItemAsync(approvedPackage, currentSceneId, StorytellingAudioCatalog.Decline, ct);
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.PlayApprovedResponse,
                    approved?.Text ?? "Không sao đâu, mình cứ nhẹ nhàng nghe tiếp câu chuyện nhé.",
                    approved?.AudioUrl, null, false, false, defaultResume, approved?.ItemId, approved is not null);
            }

            case StorytellingIntents.Afraid:
            {
                var approved = await ResolveApprovedItemAsync(approvedPackage, currentSceneId, StorytellingAudioCatalog.Afraid, ct);
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.PlayApprovedResponse,
                    approved?.Text ?? "Đừng lo nhé, có người kể ở bên em rồi. Mình nghe tiếp thật êm ái nha.",
                    approved?.AudioUrl, null, false, false, defaultResume, approved?.ItemId, approved is not null);
            }

            case StorytellingIntents.Participate:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.PlayApprovedResponse,
                    "Em nghĩ hay lắm! Mình cùng nghe tiếp để xem diễn biến nhé.",
                    null, null, false, false, defaultResume);

            case StorytellingIntents.FutureSpoiler:
                return await ResolveFallbackAsync(turnId, intent, defaultResume, approvedPackage,
                    currentSceneId, StorytellingAudioCatalog.FallbackFuture, ct);

            case StorytellingIntents.Recap:
            {
                var approved = await ResolveSceneSummaryAsync(
                    approvedPackage, currentSceneId, previousSceneId, sceneFullyHeard, StorytellingAudioCatalog.Recap, ct);
                if (approved is { } recap)
                    return ApprovedResponse(turnId, intent, defaultResume, recap);

                return await ResolveFallbackAsync(turnId, intent, defaultResume, approvedPackage,
                    currentSceneId, StorytellingAudioCatalog.FallbackNoAnswer, ct);
            }

            case StorytellingIntents.WordMeaning:
                return await ResolveWordMeaningAsync(
                    turnId, targetText, defaultResume, currentSceneId, bank, normalizedHeard, normalizedFuture,
                    heardVocab, futureOnlyVocab, parentPackage, packageAssets, approvedPackage, ct);

            case StorytellingIntents.CharacterInfo:
                return await ResolveFromBankAsync(
                    turnId, intent, targetText, defaultResume, currentSceneId, bank, normalizedHeard, normalizedFuture,
                    approvedPackage, ct);

            case StorytellingIntents.Explain:
            {
                var normalizedTarget = StorytellingIntentResolver.NormalizeText(targetText);
                if (normalizedTarget.Length > 0)
                {
                    var vocabHit = heardVocab.FirstOrDefault(v => IsDirectVocabularyQuery(normalizedTarget, v.Term));
                    if (vocabHit is not null)
                    {
                        var signedVocabUrl = await SignVocabularyAudioAsync(vocabHit.Id, parentPackage, packageAssets, ct);
                        return new StorytellingInteractResponseDto(
                            turnId, intent, StorytellingActions.PlayApprovedResponse,
                            $"{vocabHit.Term}: {vocabHit.Definition}",
                            signedVocabUrl, null, false, false, defaultResume, null, true);
                    }
                }

                if (normalizedTarget.Length == 0 || GenericExplainInputs.Contains(normalizedTarget, StringComparer.Ordinal))
                {
                    var approved = await ResolveSceneSummaryAsync(
                        approvedPackage, currentSceneId, previousSceneId, sceneFullyHeard, StorytellingAudioCatalog.Explain, ct);
                    if (approved is { } explain)
                        return ApprovedResponse(turnId, intent, defaultResume, explain);

                    return await ResolveFallbackAsync(turnId, intent, defaultResume, approvedPackage,
                        currentSceneId, StorytellingAudioCatalog.FallbackNoAnswer, ct);
                }

                return await ResolveFromBankAsync(
                    turnId, intent, targetText, defaultResume, currentSceneId, bank, normalizedHeard, normalizedFuture,
                    approvedPackage, ct);
            }

            case StorytellingIntents.Unknown when !string.IsNullOrWhiteSpace(targetText):
                return await ResolveFromBankAsync(
                    turnId, intent, targetText, defaultResume, currentSceneId, bank, normalizedHeard, normalizedFuture,
                    approvedPackage, ct, checkFutureSpoiler: false);

            default:
                return await ResolveFallbackAsync(turnId, StorytellingIntents.Unknown, defaultResume, approvedPackage,
                    currentSceneId, StorytellingAudioCatalog.Fallback, ct);
        }
    }

    /// <summary>Bé hỏi đúng một từ mà tác giả đã soạn nghĩa.</summary>
    private static bool AsksPreparedWord(string intent, string? targetText, IReadOnlyList<StoryVocabulary> heardVocab)
    {
        var target = StorytellingIntentResolver.NormalizeText(targetText);
        return target.Length > 0 && intent switch
        {
            StorytellingIntents.WordMeaning => heardVocab.Any(word => MatchesVocabulary(target, word.Term)),
            StorytellingIntents.Explain => heardVocab.Any(word => IsDirectVocabularyQuery(target, word.Term)),
            _ => false
        };
    }

    private async Task<StorytellingInteractResponseDto> ResolveWordMeaningAsync(
        string turnId,
        string? targetText,
        StorytellingResumePointDto defaultResume,
        int currentSceneId,
        BankContext bank,
        string normalizedHeard,
        string normalizedFuture,
        IReadOnlyList<StoryVocabulary> heardVocab,
        IReadOnlyList<StoryVocabulary> futureOnlyVocab,
        ParentStoryPackage? parentPackage,
        IReadOnlyList<MediaAsset> packageAssets,
        StorytellingPackageState? approvedPackage,
        CancellationToken ct)
    {
        var normalizedTarget = StorytellingIntentResolver.NormalizeText(targetText);
        if (normalizedTarget.Length > 0
            && futureOnlyVocab.Any(v => MatchesVocabulary(normalizedTarget, v.Term))
            && !heardVocab.Any(v => MatchesVocabulary(normalizedTarget, v.Term)))
        {
            return await ResolveFallbackAsync(turnId, StorytellingIntents.FutureSpoiler, defaultResume,
                approvedPackage, currentSceneId, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        var match = normalizedTarget.Length == 0
            ? heardVocab.FirstOrDefault()
            : heardVocab.FirstOrDefault(v => MatchesVocabulary(normalizedTarget, v.Term));

        if (match is null)
        {
            // "X của Y là gì" thường là câu hỏi nội dung chứ không phải hỏi nghĩa từ: thử kho câu trả lời đã duyệt.
            return await ResolveFromBankAsync(
                turnId, StorytellingIntents.WordMeaning, targetText, defaultResume, currentSceneId, bank,
                normalizedHeard, normalizedFuture, approvedPackage, ct);
        }

        var signedUrl = await SignVocabularyAudioAsync(match.Id, parentPackage, packageAssets, ct);
        return new StorytellingInteractResponseDto(
            turnId, StorytellingIntents.WordMeaning, StorytellingActions.PlayApprovedResponse,
            $"{match.Term}: {match.Definition}", signedUrl, null, false, false, defaultResume, null, true);
    }

    /// <summary>
    /// Câu hỏi nội dung: chỉ trả câu đã duyệt trong gói (khớp theo <see cref="StorytellingResponseBankMatcher"/>).
    /// Câu hỏi chỉ nhắc tới điều ở phần sau → dự phòng chống tiết lộ; không khớp → dự phòng đã duyệt. Không trích câu truyện.
    /// </summary>
    private async Task<StorytellingInteractResponseDto> ResolveFromBankAsync(
        string turnId,
        string intent,
        string? utterance,
        StorytellingResumePointDto defaultResume,
        int currentSceneId,
        BankContext bank,
        string normalizedHeard,
        string normalizedFuture,
        StorytellingPackageState? approvedPackage,
        CancellationToken ct,
        bool checkFutureSpoiler = true)
    {
        var queryTokens = StorytellingResponseBankMatcher.ContentTokens(StorytellingIntentResolver.NormalizeText(utterance));
        if (checkFutureSpoiler && queryTokens.Count > 0 && queryTokens.All(token =>
                !StorytellingIntentResolver.ContainsPhrase(normalizedHeard, token)
                && StorytellingIntentResolver.ContainsPhrase(normalizedFuture, token)))
        {
            return await ResolveFallbackAsync(turnId, StorytellingIntents.FutureSpoiler, defaultResume,
                approvedPackage, currentSceneId, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        if (approvedPackage is not null
            && StorytellingResponseBankMatcher.Match(approvedPackage.Items, utterance, intent, bank) is { } item)
        {
            return ApprovedResponse(turnId, intent, defaultResume, await SignItemAsync(item, ct));
        }

        return await ResolveFallbackAsync(turnId, intent, defaultResume, approvedPackage,
            currentSceneId, StorytellingAudioCatalog.FallbackNoAnswer, ct);
    }

    private async Task<StorytellingInteractResponseDto> ResolveFallbackAsync(
        string turnId, string intent, StorytellingResumePointDto resume, StorytellingPackageState? package,
        int sceneId, string partKey, CancellationToken ct)
    {
        // Gói đã duyệt từ trước có thể thiếu audio cho tình huống này. Dùng câu định sẵn dạng chữ.
        var approved = await ResolveApprovedItemAsync(package, sceneId, partKey, ct);
        return new StorytellingInteractResponseDto(turnId, intent, StorytellingActions.Fallback,
            approved?.Text ?? StorytellingAudioCatalog.FallbackText(partKey), approved?.AudioUrl,
            null, true, false, resume, approved?.ItemId, approved is not null, AnswerSource: "fallback");
    }

    /// <summary>Tóm tắt / giải thích đã duyệt: của cảnh hiện tại nếu đã nghe hết, nếu không thì của cảnh trước.</summary>
    private async Task<(string ItemId, string Text, string? AudioUrl)?> ResolveSceneSummaryAsync(
        StorytellingPackageState? package, int currentSceneId, int? previousSceneId, bool sceneFullyHeard, string partKey,
        CancellationToken ct)
    {
        if (sceneFullyHeard)
            return await ResolveApprovedItemAsync(package, currentSceneId, partKey, ct);
        return previousSceneId is { } previous
            ? await ResolveApprovedItemAsync(package, previous, partKey, ct)
            : null;
    }

    private static StorytellingInteractResponseDto ApprovedResponse(
        string turnId, string intent, StorytellingResumePointDto resume, (string ItemId, string Text, string? AudioUrl) item) =>
        new(turnId, intent, StorytellingActions.PlayApprovedResponse, item.Text, item.AudioUrl, null, false, false, resume,
            item.ItemId, true, AnswerSource: "approved_bank");

    private async Task<(string ItemId, string Text, string? AudioUrl)?> ResolveApprovedItemAsync(
        StorytellingPackageState? package, int sceneId, string partKey, CancellationToken ct)
    {
        if (package is null) return null;
        var item = package.Items.FirstOrDefault(x =>
                       x.SceneId == sceneId && string.Equals(x.PartKey, partKey, StringComparison.Ordinal))
                   ?? (string.Equals(partKey, StorytellingAudioCatalog.Fallback, StringComparison.Ordinal)
                       ? package.Items.FirstOrDefault(x => string.Equals(x.PartKey, partKey, StringComparison.Ordinal))
                       : null);
        if (item is null || string.IsNullOrWhiteSpace(item.AudioStoragePath))
            return null;

        return await SignItemAsync(item, ct);
    }

    private async Task<(string ItemId, string Text, string? AudioUrl)> SignItemAsync(
        StorytellingPackageItemState item, CancellationToken ct)
    {
        return (item.ItemId, item.Text, await SignResponseAudioAsync(item.AudioStoragePath, ct));
    }

    private async Task<string?> SignVocabularyAudioAsync(
        int vocabularyId,
        ParentStoryPackage? parentPackage,
        IReadOnlyList<MediaAsset> packageAssets,
        CancellationToken ct)
    {
        string? rawUrl;
        if (parentPackage is not null)
        {
            rawUrl = FindPackageVocabularyAudio(packageAssets, vocabularyId);
        }
        else
        {
            var urls = await VocabularyAudioLookup.FindUrlsAsync(_unitOfWork, [vocabularyId], ct);
            rawUrl = urls.GetValueOrDefault(vocabularyId);
        }

        return await SignResponseAudioAsync(rawUrl, ct);
    }

    private static string? FindPackageVocabularyAudio(IReadOnlyList<MediaAsset> packageAssets, int vocabularyId) =>
        packageAssets.FirstOrDefault(asset => asset.Type == MediaType.VocabularyAudio && asset.StoryVocabularyId == vocabularyId)?.Url;

    private async Task<string?> SignResponseAudioAsync(string? rawUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || _mediaUrls is null)
            return rawUrl;

        var signer = await _mediaUrls.SignAsync([rawUrl], ct);
        return signer(rawUrl);
    }

    /// <param name="allowFinished">Nhận cả phiên vừa đọc xong, để bé kể lại và hỏi thêm trong <see cref="StorytellingAfterStory.Window"/>.</param>
    private async Task<ReadingSession> RequireActiveSessionAsync(
        int childProfileId, int sessionId, CancellationToken ct, bool allowFinished = false)
    {
        var session = await _unitOfWork.Repository<ReadingSession>().FirstOrDefaultAsync(
            value => value.Id == sessionId, cancellationToken: ct);
        if (session == null || session.IsDeleted || session.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Phiên đọc", sessionId);
        }

        var justFinished = allowFinished && session.Status == SessionStatus.Completed
                           && session.CompletedAt > DateTime.UtcNow - StorytellingAfterStory.Window;
        if (session.Status == SessionStatus.ForceExited || session.ForceExitRequestedAt != null
            || !(ChildReadingPolicy.IsActive(session.Status) || justFinished))
        {
            throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
        }

        await ParentManualGrantReader.EnsureParentStoryGrantAsync(_unitOfWork, session, ct);
        return session;
    }

    /// <summary>Đọc công tắc ở mỗi lượt để Admin tắt là có hiệu lực ngay từ lượt kế tiếp, trước khi nghe giọng hay gọi AI.</summary>
    private async Task EnsureEnabledAsync(CancellationToken ct)
    {
        if (_availability is null ? !_conversationOptions.Enabled : !await _availability.IsOpenAsync(ct))
            throw StorytellingConversationOptions.Disabled();
    }

    public async Task<StorytellingPreferencesDto> UpdatePreferencesAsync(
        int childProfileId, int sessionId, UpdateStorytellingPreferencesRequestDto request, CancellationToken ct = default)
    {
        await RequireActiveSessionAsync(childProfileId, sessionId, ct);
        var profile = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(
            value => value.Id == childProfileId && !value.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);

        var preferences = StorytellingPreferences.Parse(profile.StorytellingPreferences);
        if (request.PlaybackRate is { } rate)
        {
            if (!StorytellingPreferences.TryNormalizeRate(rate, out var normalized))
                throw new BadRequestException("Tốc độ kể phải trong khoảng 0,8–1,2.");
            preferences = preferences with { PlaybackRate = normalized };
        }
        if (request.ConversationMuted is { } muted) preferences = preferences with { ConversationMuted = muted };

        profile.StorytellingPreferences = preferences.ToJson();
        _unitOfWork.Repository<ChildProfile>().Update(profile);
        await _unitOfWork.SaveChangesAsync(ct);
        return new StorytellingPreferencesDto(preferences.PlaybackRate, preferences.ConversationMuted);
    }

    private async Task<StorytellingSettings> LoadStorytellingSettingsAsync(int childProfileId, CancellationToken ct)
    {
        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId && !value.IsDeleted, cancellationToken: ct);
        return StorytellingSettings.Parse(policy?.StorytellingSettings);
    }

    private async Task RequireVoicePermissionAsync(int childProfileId, string? initiator, CancellationToken ct)
    {
        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId && !value.IsDeleted, cancellationToken: ct);
        if (policy is not { VoiceAnswersEnabled: true, VoiceConsentAt: not null }
            || !StorytellingSettings.Parse(policy.StorytellingSettings)
                .AllowsVoice(StorytellingInitiators.Normalize(initiator ?? string.Empty)))
            throw new ForbiddenException(ReadAloudPolicy.VoiceOffMessage);
    }

    private static bool ContainsNormalizedTerm(string normalizedCorpus, string term)
    {
        var normalizedTerm = StorytellingIntentResolver.NormalizeText(term);
        return StorytellingIntentResolver.ContainsPhrase(normalizedCorpus, normalizedTerm);
    }

    private static bool MatchesVocabulary(string normalizedQuery, string term) =>
        IsDirectVocabularyQuery(normalizedQuery, term);

    private static readonly string[] NonVocabularyQuestionMarkers =
    [
        "vì sao", "tại sao", "sao lại", "bài học", "ý nghĩa", "kết quả", "nguyên nhân",
        "của câu chuyện", "trong truyện"
    ];

    private static readonly string[] VocabularyWrapperPrefixes =
    [
        "giải thích", "chưa hiểu", "nghĩa của", "nghĩa", "từ", "chữ", "cái", "chiếc", "con", "bạn", "sự"
    ];

    private static readonly IReadOnlySet<string> NonVocabularyConnectors = new HashSet<string>(StringComparer.Ordinal)
    {
        "của", "về", "khi", "để", "đã", "đang", "bị", "làm", "cảm", "thấy", "lại", "nên", "vì"
    };

    /// <summary>
    /// Chỉ coi là câu hỏi nghĩa từ khi đích hỏi trực tiếp nhắm vào từ vựng (vd "đom đóm", "từ đom đóm",
    /// "giải thích từ đom đóm"), tránh để câu hỏi nguyên nhân/bài học ("Vì sao Bút Chì Nhỏ ân hận?",
    /// "Bài học về sự khiêm tốn là gì?") bị chặn bằng định nghĩa từ điển.
    /// </summary>
    internal static bool IsDirectVocabularyQuery(string normalizedQuery, string term)
    {
        var normalizedTerm = StorytellingIntentResolver.NormalizeText(term);
        if (normalizedTerm.Length == 0 || string.IsNullOrWhiteSpace(normalizedQuery))
            return false;
        if (StorytellingQuestionKinds.AsksWhyWithBareSao(normalizedQuery)
            || NonVocabularyQuestionMarkers.Any(marker => StorytellingIntentResolver.ContainsPhrase(normalizedQuery, marker)))
            return false;

        var cleaned = normalizedQuery.Trim();
        var stripped = true;
        while (stripped)
        {
            stripped = false;
            foreach (var prefix in VocabularyWrapperPrefixes)
            {
                var candidate = $"{prefix} ";
                if (cleaned.StartsWith(candidate, StringComparison.Ordinal) && cleaned.Length > candidate.Length)
                {
                    cleaned = cleaned[candidate.Length..].Trim();
                    stripped = true;
                    break;
                }
            }
        }

        if (string.Equals(cleaned, normalizedTerm, StringComparison.Ordinal))
            return true;
        if (cleaned.Length >= 2 && StorytellingIntentResolver.ContainsPhrase(normalizedTerm, cleaned))
            return true;
        if (!StorytellingIntentResolver.ContainsPhrase(cleaned, normalizedTerm))
            return false;

        var cleanedWords = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var termWords = normalizedTerm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return cleanedWords.Length <= termWords.Length + 1
               && !cleanedWords.Any(NonVocabularyConnectors.Contains);
    }
}
