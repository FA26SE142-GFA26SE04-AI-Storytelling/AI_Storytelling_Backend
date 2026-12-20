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
    private const string VoiceInputMode = "Voice";

    private static readonly string[] GenericExplainInputs =
    [
        "con chưa hiểu", "em chưa hiểu", "con không hiểu", "em không hiểu", "không hiểu", "giải thích", "giải thích đoạn này", "chưa hiểu"
    ];

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISpeechRecognizer _recognizer;
    private readonly StorytellingTurnGuard _turnGuard;
    private readonly IChildMediaUrlSigner? _mediaUrls;
    private readonly bool _enabled;
    private readonly IStorytellingPackageService? _storytellingPackages;
    private readonly IStorytellingIntentClassifier? _intentClassifier;
    private readonly IStorytellingAiDispatchLimiter? _aiDispatchLimiter;
    private readonly IStorytellingAiConsent? _aiConsent;
    private readonly IStorytellingGroundedAnswerComposer? _groundedAnswerComposer;
    private readonly IStorytellingClaimVerifier? _claimVerifier;
    private readonly IWakePhraseRecognizer? _wakePhraseRecognizer;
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
        IWakePhraseRecognizer? wakePhraseRecognizer = null)
    {
        // Không có cấu hình thì coi như tắt: hội thoại chỉ chạy khi môi trường bật rõ ràng.
        _conversationOptions = options ?? new StorytellingConversationOptions();
        _enabled = _conversationOptions.Enabled;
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
        _ttsProvider = ttsProvider;
        _groundedSpeechSynthesizer = groundedSpeechSynthesizer;
        _audioQualityGate = audioQualityGate;
        _aiIntentEnabled = mediaOptions?.EnableAiIntentFallback == true;
    }

    public Task<StorytellingInteractResponseDto> InteractAsync(
        int childProfileId, int sessionId, StorytellingInteractRequestDto request, CancellationToken ct = default) =>
        ProcessAsync(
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
            (_, heardVocab) =>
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

    public async Task<StorytellingInteractResponseDto> InteractVoiceAsync(
        int childProfileId, int sessionId, StorytellingVoiceInteractRequest request, CancellationToken ct = default)
    {
        var startedAt = request.StartedAtTimestamp ?? Stopwatch.GetTimestamp();
        string? transcript = null;
        EnsureEnabled();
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
            async (cancellationToken, heardVocab) =>
            {
                // Hết giờ sau lời mời mà bé không nói gì: kể tiếp, không báo "chưa nghe rõ" (ST-TC-29).
                var silence = StorytellingInitiators.Normalize(request.Initiator ?? string.Empty) == StorytellingInitiators.Storyteller
                    ? StorytellingIntents.Skip : StorytellingIntents.Unknown;
                if (request.Audio.Length == 0) return (silence, null);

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
                        || request.CalledByName && StorytellingWakeWord.ConfirmsCall(said))
                        return (StorytellingIntents.FixedReply, StorytellingFixedReplies.Listening.Key);
                    if (request.CalledByName) words = StorytellingWakeWord.StripCall(words);
                    var vocabTerms = heardVocab.Select(v => v.Term).ToArray();
                    resolved = StorytellingIntentResolver.ResolveFromSpeech(words, vocabTerms, out transcript);
                }
                catch (SpeechRecognitionUnavailableException)
                {
                    // Không nghe được thì thử bộ nghe tên gọi bên dưới.
                }

                if (resolved.Intent != StorytellingIntents.Unknown || StorytellingIntentResolver.IsStoryQuestionText(transcript)
                    || StorytellingInitiators.Normalize(request.Initiator ?? string.Empty) != StorytellingInitiators.Child)
                    return resolved;
                if (await HearPlaybackCommandAsync(childProfileId, request, cancellationToken) is not { } command) return resolved;
                transcript = null;
                return command;
            },
            ct, startedAt, () => transcript, request.PagesPerScene, request.CurrentPage);
    }

    /// <summary>
    /// Bé nói mà bộ nghe câu hỏi không chắc, hoặc ra một câu không phải lệnh cũng không phải câu hỏi (thường là nghe nhầm):
    /// nghe lại bằng bộ nghe tên gọi, vốn nghe câu ngắn tốt hơn. Chỉ nhận lệnh phát; chữ nghe được không đưa cho AI và không lưu.
    /// </summary>
    private async Task<(string Intent, string? TargetText)?> HearPlaybackCommandAsync(
        int childProfileId, StorytellingVoiceInteractRequest request, CancellationToken ct)
    {
        if (_wakePhraseRecognizer is null or { SharesQuestionModel: true }) return null;
        try
        {
            var heard = await _wakePhraseRecognizer.TranscribeAsync(request.Audio, StorytellingWakeWord.PhraseHints, ct);
            await RequireVoicePermissionAsync(childProfileId, request.Initiator, ct);
            if (StorytellingWakeWord.Match(heard) is { Addressed: true, HasQuestion: false })
                return (StorytellingIntents.FixedReply, StorytellingFixedReplies.Listening.Key);
            return StorytellingIntentResolver.ResolvePlaybackCommand(StorytellingWakeWord.StripCall(heard.FirstOrDefault()));
        }
        catch (SpeechRecognitionUnavailableException)
        {
            return null;
        }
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
        Func<CancellationToken, IReadOnlyList<StoryVocabulary>, Task<(string Intent, string? TargetText)>> resolveIntent,
        CancellationToken ct,
        long? voiceStartedAt = null,
        Func<string?>? readTranscript = null,
        IReadOnlyList<int>? pagesPerScene = null,
        int? currentPage = null)
    {
        EnsureEnabled();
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

        var session = await RequireActiveSessionAsync(childProfileId, sessionId, ct);
        var settings = await LoadStorytellingSettingsAsync(childProfileId, ct);
        if (!settings.ConversationEnabled)
        {
            _sessionMemory.ClearSession(session.Id);
            throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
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

        var approvedPackage = _storytellingPackages is null ? null
            : await _storytellingPackages.LoadApprovedForVersionAsync(session.StoryId, versionId, ct);
        // Truyện chưa có gói hội thoại đã duyệt thì không có hội thoại: không phát câu mẫu chưa ai duyệt cho bé.
        if (approvedPackage is null) throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        // Gói gia đình chỉ có hội thoại khi phụ huynh chọn thành phần này và gói ghi đúng bản hội thoại đã xác nhận.
        if (manifest is not null && !manifest.AllowsConversation(approvedPackage?.PackageRevision))
            throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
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

        var trace = new IntentTrace();
        try
        {
            var response = await ResolveClaimedTurnAsync(
                session, versionId, parentPackage, manifest, catalog, currentScene, currentSegment,
                approvedPackage, safeTurnId, StorytellingInitiators.Normalize(initiator), currentRate, heardTextRatio, defaultResume, resolveIntent, trace, startedAt, readTranscript, pagesPerScene, currentPage, ct);
            if (readTranscript is not null) response = ClarifyFallback(response, trace, session.Id, readTranscript());
            response = await SpeakSharedFallbackAsync(response, ct);
            trace.UnansweredKind = UnansweredKind(response, readTranscript?.Invoke());
            await RequireActiveSessionAsync(childProfileId, sessionId, ct);
            ct.ThrowIfCancellationRequested();
            await LogTurnAsync(session.Id, safeClientEventId, StorytellingInitiators.Normalize(initiator), cueId,
                inputMode, currentScene.Id, currentSegment.Id, safeTimeMs, response, trace, startedAt, ct);
            if (approvedPackage is not null)
            {
                await UpdateSessionMemoryAfterTurnAsync(
                    session, versionId, approvedPackage.PackageRevision, response, trace, readTranscript, ct);
                if (response.Action != StorytellingActions.Stop) RememberFocus(session, approvedPackage, readTranscript?.Invoke(), response);
            }
            // A duplicate must not replay a response picked under consent that may since have been withdrawn.
            var replay = trace.Source is "ai" or "grounded_ai"
                ? new StorytellingInteractResponseDto(safeTurnId, StorytellingIntents.Skip,
                    StorytellingActions.Continue, null, null, null, false, true, response.Resume)
                : response;
            _turnGuard.RecordResolution(session.Id, safeClientEventId, safeTurnId, replay);
            return response;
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
            session.Id, session.ChildProfileId, versionId, packageRevision, sanitizedUtterance, response.ResponseText);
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
        Func<CancellationToken, IReadOnlyList<StoryVocabulary>, Task<(string Intent, string? TargetText)>> resolveIntent,
        IntentTrace trace,
        long startedAt,
        Func<string?>? readTranscript,
        IReadOnlyList<int>? pagesPerScene,
        int? currentPage,
        CancellationToken ct)
    {
        var telemetry = await _unitOfWork.Repository<TelemetryLog>().FindAsync(
            log => log.ReadingSessionId == session.Id && !log.IsDeleted, cancellationToken: ct);
        var heardContext = StorytellingHeardContextResolver.Build(telemetry);
        var currentSceneAccessible = heardContext.IsSceneAccessible(currentScene.SceneIndex);
        var heardSegments = heardContext.FilterHeardSegments(catalog.Scenes, catalog.Segments, currentScene);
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

        var (intent, targetText) = await resolveIntent(ct, heardVocab);
        if (intent == StorytellingIntents.Repeat && StorytellingPageRequest.Parse(targetText) is { Count: > 0 } requestedPages)
        {
            return await ResolvePageReplayAsync(safeTurnId, requestedPages, pagesPerScene, catalog.Scenes, currentScene,
                sceneFullyHeard ? null : currentPage, currentSceneAccessible, heardContext, defaultResume, approvedPackage, ct);
        }
        var topicContext = approvedPackage is null ? null : new TopicContext(
            session, safeTurnId, initiator, catalog.Scenes, currentScene, currentSegment, currentSceneAccessible, heardContext,
            catalog.Segments, heardSegments, partialHeard, partialScene, normalizedHeard, normalizedFuture, approvedPackage,
            defaultResume, pagesPerScene, currentPage, trace, startedAt);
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

            (var understood, known) = await ResolveApprovedQuestionAsync(question, topicContext, bank, ct);
            if (understood is not null) return understood;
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
            response = await TryResolveGroundedFactsAsync(
                session, approvedPackage, catalog.Scenes, currentScene.Id, initiator, heardSegments, partialScene,
                partialHeard, normalizedHeard, normalizedFuture, transcript, response, trace, startedAt, ct);
            // Dữ kiện không đủ để soạn lời đáp thì câu đã duyệt trong kho vẫn có thể trả lời được.
            // Không thử tiếp khi bé hỏi phần chưa nghe, đã hết giờ, hết lượt AI hoặc bị thu hồi quyền.
            if (!response.IsFallback || trace.Source is not ("keyword" or "grounded_insufficient"
                    or "grounded_out_of_story" or "grounded_rejected"))
                return response.IsFallback ? known ?? response : response;
        }

        var groundedSource = trace.Source;
        var turnBudget = hasGroundingContext && groundedSource != "keyword" ? GroundedTurnBudget : TurnBudget;
        var summarySceneId = groundedSource is "grounded_insufficient" or "grounded_out_of_story" or "grounded_rejected"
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
    /// "Nghe lại đoạn 1 đoạn 2": số đoạn là số trang bé thấy trên màn. Chỉ mở lại trang đã tới (đã mở trong phiên, hoặc đứng
    /// trước trang đang đọc); trang chưa tới thì không nhảy để không lộ phần sau.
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

        // Cảnh có nhiều tranh: trang sau của chính cảnh đang kể vẫn là phần chưa nghe.
        var reached = existing
            .Where(page => heardContext.IsSceneAccessible(sceneOfPage[page - 1])
                           || (currentSceneAccessible && sceneOfPage[page - 1] <= currentScene.SceneIndex))
            .Where(page => sceneOfPage[page - 1] != currentScene.SceneIndex || page <= (lastPageOfCurrentScene ?? int.MaxValue))
            .ToList();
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
        switch (intent)
        {
            case StorytellingIntents.Repeat:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.ReplaySegment,
                    "Mình cùng nghe lại đoạn này nhé.", null, null, false, false,
                    defaultResume with { PlaybackTimeMs = 0 });

            case StorytellingIntents.SlowDown:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.SetPlaybackRate,
                    "Mình sẽ kể chậm lại một chút để em nghe rõ hơn nhé.", null,
                    Math.Round(Math.Clamp(currentRate - RateStep, MinPlaybackRate, MaxPlaybackRate), 2),
                    false, false, defaultResume);

            case StorytellingIntents.SpeedUp:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.SetPlaybackRate,
                    "Mình sẽ kể nhanh hơn một chút nhé.", null,
                    Math.Round(Math.Clamp(currentRate + RateStep, MinPlaybackRate, MaxPlaybackRate), 2),
                    false, false, defaultResume);

            case StorytellingIntents.Pause:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.Pause,
                    "Mình tạm dừng ở đây nhé, khi nào muốn nghe tiếp em bấm nút loa nha.",
                    null, null, false, false, defaultResume);

            case StorytellingIntents.Resume:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.Resume, null, null, null, false, false, defaultResume);

            case StorytellingIntents.Stop:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.Stop, null, null, null, false, false, defaultResume);

            case StorytellingIntents.Skip:
                return new StorytellingInteractResponseDto(
                    turnId, intent, StorytellingActions.Continue, null, null, null, false, false, defaultResume);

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

    private async Task<ReadingSession> RequireActiveSessionAsync(int childProfileId, int sessionId, CancellationToken ct)
    {
        var session = await _unitOfWork.Repository<ReadingSession>().FirstOrDefaultAsync(
            value => value.Id == sessionId, cancellationToken: ct);
        if (session == null || session.IsDeleted || session.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Phiên đọc", sessionId);
        }

        if (session.Status == SessionStatus.ForceExited || session.ForceExitRequestedAt != null
            || !ChildReadingPolicy.IsActive(session.Status))
        {
            throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
        }

        await ParentManualGrantReader.EnsureParentStoryGrantAsync(_unitOfWork, session, ct);
        return session;
    }

    private void EnsureEnabled()
    {
        if (!_enabled) throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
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
