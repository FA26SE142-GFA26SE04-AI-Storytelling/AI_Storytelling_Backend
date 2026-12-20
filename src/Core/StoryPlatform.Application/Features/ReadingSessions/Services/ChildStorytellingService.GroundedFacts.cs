using System.Diagnostics;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private TimeSpan GroundedTurnBudget =>
        TimeSpan.FromMilliseconds(Math.Clamp(_conversationOptions.GroundedTurnTimeoutMs, 4000, 30000));
    private TimeSpan GroundedComposeLimit =>
        TimeSpan.FromMilliseconds(Math.Clamp(_conversationOptions.GroundedComposeTimeoutMs, 1000, 15000));
    private TimeSpan GroundedVerifyLimit =>
        TimeSpan.FromMilliseconds(Math.Clamp(_conversationOptions.GroundedVerifyTimeoutMs, 1000, 15000));
    private TimeSpan GroundedTtsLimit =>
        TimeSpan.FromMilliseconds(Math.Clamp(_conversationOptions.GroundedTtsTimeoutMs, 1000, 20000));

    /// <summary>Bình thường soạn câu mất khoảng 1 giây, kiểm tra khoảng nửa giây; lâu hơn mức này thì gọi thêm một lần.</summary>
    private static readonly TimeSpan ComposePatience = TimeSpan.FromMilliseconds(1800);
    private static readonly TimeSpan VerifyPatience = TimeSpan.FromMilliseconds(1200);

    private async Task<StorytellingInteractResponseDto> TryResolveGroundedFactsAsync(
        ReadingSession session,
        StorytellingPackageState package,
        IReadOnlyList<StoryScene> scenes,
        int currentSceneId,
        string initiator,
        IReadOnlyList<StorySegment> heardSegments,
        StorytellingPartialScene? partialScene,
        string partialHeard,
        string normalizedHeardStory,
        string normalizedFutureText,
        string transcript,
        StorytellingInteractResponseDto fallback,
        IntentTrace trace,
        long startedAt,
        CancellationToken ct,
        bool sentencesOnly = false,
        bool imagine = false)
    {
        // Hỏi một đoạn kể gì: chỉ dựa vào câu của đoạn đó, không lẫn dữ kiện và lượt hỏi của đoạn khác.
        if (sentencesOnly) package = package with { Facts = [] };
        var heardSegmentIds = heardSegments.Select(s => s.Id).ToHashSet();

        // 1. Lọc dữ kiện đã duyệt theo phần bé thực sự nghe (kiểm tra chống tiết lộ bài học/dữ kiện chưa nghe trước).
        var preSelection = StorytellingFactSelector.Select(
            package.Facts, heardSegmentIds, transcript, fallback.ResolvedIntent, partialScene,
            normalizedHeardStory, normalizedFutureText);
        if (preSelection.TargetsUnheardFact)
        {
            trace.Source = "grounded_unheard";
            return await ResolveFallbackAsync(
                fallback.TurnId, StorytellingIntents.FutureSpoiler, fallback.Resume,
                package, currentSceneId, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        if (!_aiIntentEnabled || _groundedAnswerComposer is null || _aiDispatchLimiter is null
            || _aiConsent is null || (imagine && _claimVerifier is null) || (_groundedSpeechSynthesizer is null && _ttsProvider is null))
            return fallback;

        var remaining = GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
        if (remaining <= TimeSpan.Zero)
        {
            trace.Source = "grounded_timeout";
            return fallback;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var budget = deadline.Token;
        var asyncWorkStarted = false;
        try
        {
            var child = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(
                value => value.Id == session.ChildProfileId && !value.IsDeleted, cancellationToken: budget);
            if (child is null
                || StorytellingUtterancePrivacy.Sanitize(transcript, child.Nickname) is not { } utterance)
                return fallback;

            if (!await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, budget))
            {
                _sessionMemory.ClearSession(session.Id);
                return fallback;
            }

            trace.SanitizedUtteranceForMemory = utterance;
            var recentTurns = sentencesOnly ? [] : _sessionMemory.GetRecentTurns(
                session.Id, session.ChildProfileId, session.StoryVersionId ?? package.StoryVersionId, package.PackageRevision);

            var selection = StorytellingFactSelector.Select(
                package.Facts, heardSegmentIds, utterance, fallback.ResolvedIntent, partialScene,
                normalizedHeardStory, normalizedFutureText, recentTurns);
            if (selection.TargetsUnheardFact)
            {
                trace.Source = "grounded_unheard";
                return await ResolveFallbackAsync(
                    fallback.TurnId, StorytellingIntents.FutureSpoiler, fallback.Resume,
                    package, currentSceneId, StorytellingAudioCatalog.FallbackFuture, budget);
            }

            var heardSentences = StorytellingHeardContextResolver.ExtractHeardSentences(
                scenes, heardSegments, currentSceneId, partialHeard);
            if (selection.SelectedHeardFacts.Count == 0 && heardSentences.Count == 0)
            {
                trace.Source = "grounded_insufficient";
                return fallback;
            }

            var factInputs = selection.SelectedHeardFacts
                .Select(f => new GroundedFactInput(f.FactId, f.Category, f.Title, f.Statement))
                .ToArray();
            trace.SelectedFactIds = factInputs.Select(f => f.FactId).ToArray();

            var focus = StorytellingAnswerFocus.Of(utterance);
            var request = new GroundedAnswerRequest(
                utterance,
                factInputs,
                heardSentences,
                !imagine && recentTurns.Count > 0 ? recentTurns : null,
                focus.Count > 0 ? focus : null,
                CurrentSceneIndex: scenes.FirstOrDefault(scene => scene.Id == currentSceneId)?.SceneIndex);
            if (!_groundedAnswerComposer.CanDispatch(request))
                return fallback;

            var reservation = await _aiDispatchLimiter.TryReserveAsync(session.Id, fallback.TurnId, budget);
            trace.AiReserved = reservation == StorytellingAiReservation.Reserved;
            if (reservation == StorytellingAiReservation.Capped) trace.Source = "ai_capped";
            if (reservation == StorytellingAiReservation.Unavailable) trace.Source = "grounded_error";
            if (reservation != StorytellingAiReservation.Reserved)
                return fallback;
            if (!await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, budget))
            {
                _sessionMemory.ClearSession(session.Id);
                return fallback;
            }

            // 2. Gemini soạn lời đáp ngắn kèm mã dữ kiện căn cứ.
            var composeRemaining = GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
            if (composeRemaining <= TimeSpan.Zero)
            {
                trace.Source = "grounded_timeout";
                return fallback;
            }
            using var composeDeadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
            composeDeadline.CancelAfter(composeRemaining < GroundedComposeLimit ? composeRemaining : GroundedComposeLimit);
            trace.Source = "grounded_error";
            asyncWorkStarted = true;
            GroundedAnswerDraft? draft;
            var aiStartedAt = Stopwatch.GetTimestamp();
            try
            {
                draft = await StorytellingHedge.RunAsync(
                        token => _groundedAnswerComposer.ComposeAsync(request, token), ComposePatience, composeDeadline.Token)
                    .WaitAsync(composeDeadline.Token);
                composeDeadline.Token.ThrowIfCancellationRequested();
            }
            finally
            {
                trace.AiLatencyMs = (long)Stopwatch.GetElapsedTime(aiStartedAt).TotalMilliseconds;
            }

            if (draft is null)
            {
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            if (string.Equals(draft.Status, GroundedAnswerStatuses.OutOfStory, StringComparison.Ordinal))
            {
                trace.Source = "grounded_out_of_story";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            if (!string.Equals(draft.Status, GroundedAnswerStatuses.Answered, StringComparison.Ordinal))
            {
                trace.Source = "grounded_insufficient";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            // 3. Core kiểm tra trước khi phát (quy tắc xác định: mã hợp lệ, không rò rỉ chưa nghe,
            //    không tự thêm nhân vật/nguyên nhân/bài học, an toàn cho trẻ).
            GroundedVerificationResult Check(GroundedAnswerDraft? answer) => imagine
                ? StorytellingGroundedAnswerVerifier.VerifyImagined(answer, heardSentences)
                : StorytellingGroundedAnswerVerifier.VerifyDeterministic(
                    answer, selection.SelectedHeardFacts, selection.UnheardFacts, normalizedFutureText, utterance, normalizedHeardStory,
                    heardSentences, allowAntecedentContext: _claimVerifier is not null,
                    causeIsCheckedLater: _claimVerifier is not null
                        && (focus.Contains(StorytellingAnswerFocus.Reason) || focus.Contains(StorytellingAnswerFocus.Relationship)));
            var detCheck = Check(draft);

            // Hỏi điều khác mà lại đọc gần y câu trước: soạn lại đúng một lần, và chỉ khi còn đủ giờ. Không có câu tốt hơn thì giữ câu đầu.
            if (!imagine && detCheck is { IsValid: true, VerifiedText: { } firstText }
                && StorytellingAnswerFocus.RepeatsForAnotherQuestion(utterance, firstText, recentTurns.LastOrDefault())
                && GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt) > GroundedComposeLimit + GroundedVerifyLimit
                && await RecomposeAsync(request with { AvoidRepeating = recentTurns[^1].NarratorReply }, budget) is { } other
                && Check(other) is { IsValid: true } otherCheck)
            {
                draft = other;
                detCheck = otherCheck;
            }

            if (!detCheck.IsValid || string.IsNullOrWhiteSpace(detCheck.VerifiedText))
            {
                trace.Source = "grounded_rejected";
                trace.VerificationOutcome = $"rejected:{detCheck.FailureReason}";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            // Kiểm tra lại quyền, phiên, chế độ hội thoại và revision gói TRƯỚC KHI gọi TTS (dùng ct để timeout không che 403/409).
            if (await CheckGroundedDeliveryBlockAsync(session, child, package, initiator, ct) is { } preBlock)
            {
                trace.Source = preBlock;
                return fallback;
            }

            // Tạo giọng cùng lúc với bước kiểm tra độc lập để bé không phải chờ hai việc nối nhau. Câu không qua kiểm tra thì giọng
            // bị huỷ và không bao giờ được gửi đi.
            using var ttsDeadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
            using var dropSpeech = new SpeechDropper(ttsDeadline);
            ttsDeadline.CancelAfter(GroundedTtsLimit);
            var ttsStartedAt = Stopwatch.GetTimestamp();
            var speaking = SynthesizeReplyAsync(detCheck.VerifiedText, ttsDeadline.Token);
            dropSpeech.Watch(speaking);

            // 4. Kiểm tra hỗ trợ độc lập (nếu có đăng ký verifier): không chắc chắn -> dùng lời dự phòng.
            if (_claimVerifier is not null)
            {
                var verifyRemaining = GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
                if (verifyRemaining <= TimeSpan.Zero)
                {
                    trace.Source = "grounded_timeout";
                    trace.VerificationOutcome = "uncertain:timeout";
                    await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                    return fallback;
                }
                var citedSet = detCheck.CitedFactIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var citedInputs = factInputs.Where(f => citedSet.Contains(f.FactId)).ToArray();
                // Bộ kiểm tra đọc cả cảnh có câu dẫn (và cảnh liền trước) để biết "bác", "họ" là ai và việc nào xảy ra trước.
                var citedScenes = heardSentences.Where(s => citedSet.Contains(s.SentenceId)).Select(s => s.SceneIndex).ToHashSet();
                var citedSentences = heardSentences
                    .Where(s => imagine || citedScenes.Contains(s.SceneIndex) || citedScenes.Contains(s.SceneIndex + 1)).ToArray();
                var verifyReq = new ClaimVerificationRequest(detCheck.VerifiedClaims ?? draft.Claims, citedInputs, citedSentences,
                    imagine ? utterance : null);
                if (!_claimVerifier.CanDispatch(verifyReq))
                {
                    trace.Source = "grounded_rejected";
                    trace.VerificationOutcome = "uncertain:cannot_dispatch";
                    await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                    return fallback;
                }

                using var verifyDeadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
                verifyDeadline.CancelAfter(verifyRemaining < GroundedVerifyLimit ? verifyRemaining : GroundedVerifyLimit);
                ClaimVerificationResult? verifyResult;
                var verifyStartedAt = Stopwatch.GetTimestamp();
                try
                {
                    verifyResult = await StorytellingHedge.RunAsync(
                            token => _claimVerifier.VerifyAsync(verifyReq, token), VerifyPatience, verifyDeadline.Token)
                        .WaitAsync(verifyDeadline.Token);
                    verifyDeadline.Token.ThrowIfCancellationRequested();
                }
                finally
                {
                    trace.VerifyLatencyMs = (long)Stopwatch.GetElapsedTime(verifyStartedAt).TotalMilliseconds;
                }

                if (verifyResult?.Supported != true)
                {
                    trace.Source = "grounded_rejected";
                    trace.VerificationOutcome = verifyResult is null
                        ? "uncertain:null"
                        : $"rejected:{verifyResult.Reason ?? "unsupported"}";
                    await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                    return fallback;
                }
            }

            // 5. Câu đã qua kiểm tra: chờ giọng đọc xong.
            byte[] audioBytes;
            string mimeType;
            try
            {
                var generated = await speaking.WaitAsync(ttsDeadline.Token);
                ttsDeadline.Token.ThrowIfCancellationRequested();
                if (_audioQualityGate is not null)
                {
                    var gate = _audioQualityGate.Validate(generated, SsmlTokenizer.Tokenize(detCheck.VerifiedText));
                    if (!gate.IsPass)
                    {
                        trace.Source = "grounded_tts_error";
                        await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                        return fallback;
                    }
                }
                else if (generated.Content.Length == 0)
                {
                    trace.Source = "grounded_tts_error";
                    await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                    return fallback;
                }

                audioBytes = generated.Content;
                mimeType = string.IsNullOrWhiteSpace(generated.MimeType) ? "audio/wav" : generated.MimeType;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                trace.Source = "grounded_timeout";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not ForbiddenException and not NotFoundException and not ConflictException)
            {
                trace.Source = "grounded_tts_error";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }
            finally
            {
                trace.TtsLatencyMs = (long)Stopwatch.GetElapsedTime(ttsStartedAt).TotalMilliseconds;
            }

            // 6. Kiểm tra lại quyền, phiên, consent, revision và hủy SAU KHI có audio TTS (dùng ct để bỏ kết quả nếu bị thu hồi/đổi bản).
            ct.ThrowIfCancellationRequested();
            if (await CheckGroundedDeliveryBlockAsync(session, child, package, initiator, ct) is { } postBlock)
            {
                trace.Source = postBlock;
                return fallback;
            }

            var audioDataUri = $"data:{mimeType};base64,{Convert.ToBase64String(audioBytes)}";
            trace.Source = "grounded_ai";
            trace.VerificationOutcome = "passed";
            trace.CitedFactIds = detCheck.CitedFactIds;

            return new StorytellingInteractResponseDto(
                fallback.TurnId,
                fallback.ResolvedIntent == StorytellingIntents.Unknown ? StorytellingIntents.Explain : fallback.ResolvedIntent,
                StorytellingActions.PlayApprovedResponse,
                detCheck.VerifiedText,
                audioDataUri,
                null,
                false,
                false,
                fallback.Resume,
                ApprovedItemId: null,
                IsApprovedResponse: false,
                AnswerSource: "grounded_ai",
                CitedFactIds: detCheck.CitedFactIds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            trace.Source = "grounded_timeout";
            if (asyncWorkStarted)
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
            return fallback;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not ForbiddenException and not NotFoundException and not ConflictException)
        {
            trace.Source = "grounded_error";
            if (asyncWorkStarted)
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
            return fallback;
        }
    }

    private Task<GeneratedMedia> SynthesizeReplyAsync(string text, CancellationToken ct) =>
        StorytellingReplySpeech.SynthesizeAsync(text,
            (sentence, token) => _groundedSpeechSynthesizer is not null
                ? _groundedSpeechSynthesizer.SynthesizeAsync(sentence, token)
                : _ttsProvider!.GenerateAsync(sentence, token), ct);

    /// <summary>Rời lượt mà chưa dùng giọng thì huỷ việc tạo giọng; lỗi của việc đã bỏ không ảnh hưởng gì.</summary>
    private sealed class SpeechDropper(CancellationTokenSource speech) : IDisposable
    {
        public void Watch(Task speaking) => _ = speaking.ContinueWith(
            task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

        public void Dispose() => speech.Cancel();
    }

    /// <summary>Lần soạn lại hỏng hay quá giờ thì bỏ qua, câu đầu vẫn dùng được.</summary>
    private async Task<GroundedAnswerDraft?> RecomposeAsync(GroundedAnswerRequest request, CancellationToken budget)
    {
        if (!_groundedAnswerComposer!.CanDispatch(request)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
        deadline.CancelAfter(GroundedComposeLimit);
        try
        {
            return await _groundedAnswerComposer.ComposeAsync(request, deadline.Token).WaitAsync(deadline.Token);
        }
        catch (Exception) when (!budget.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task EnsureGroundedTurnStillDeliverableAsync(
        ReadingSession session, StorytellingPackageState package, string initiator, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await RequireActiveSessionAsync(session.ChildProfileId, session.Id, ct);
        await RequireVoicePermissionAsync(session.ChildProfileId, initiator, ct);
        var settings = await LoadStorytellingSettingsAsync(session.ChildProfileId, ct);
        if (!settings.ConversationEnabled)
            throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        var currentPackage = await _storytellingPackages!.LoadApprovedForVersionAsync(
            session.StoryId, package.StoryVersionId, ct);
        if (currentPackage is null || currentPackage.PackageRevision != package.PackageRevision)
            throw new ConflictException("STALE_STORYTELLING_PACKAGE");
    }

    private async Task<string?> CheckGroundedDeliveryBlockAsync(
        ReadingSession session, ChildProfile child, StorytellingPackageState package, string initiator, CancellationToken ct)
    {
        await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
        if (!await _aiConsent!.IsGrantedAsync(child.Id, child.OwnerUserId, ct))
            return "grounded_consent_revoked";
        return null;
    }
}
