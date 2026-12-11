using System.Diagnostics;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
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
        bool sentencesOnly = false)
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
            || _aiConsent is null || (_groundedSpeechSynthesizer is null && _ttsProvider is null))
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

            var request = new GroundedAnswerRequest(
                utterance,
                factInputs,
                heardSentences,
                recentTurns.Count > 0 ? recentTurns : null);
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
                draft = await _groundedAnswerComposer.ComposeAsync(request, composeDeadline.Token)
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
            var detCheck = StorytellingGroundedAnswerVerifier.VerifyDeterministic(
                draft, selection.SelectedHeardFacts, selection.UnheardFacts, normalizedFutureText, utterance, normalizedHeardStory,
                heardSentences, allowAntecedentContext: _claimVerifier is not null);
            if (!detCheck.IsValid || string.IsNullOrWhiteSpace(detCheck.VerifiedText))
            {
                trace.Source = "grounded_rejected";
                trace.VerificationOutcome = $"rejected:{detCheck.FailureReason}";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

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
                var citedSentences = heardSentences.Where(s => citedSet.Contains(s.SentenceId)).ToArray();
                var verifyReq = new ClaimVerificationRequest(detCheck.VerifiedClaims ?? draft.Claims, citedInputs, citedSentences);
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
                    verifyResult = await _claimVerifier.VerifyAsync(verifyReq, verifyDeadline.Token)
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

            // 5. Kiểm tra lại quyền, phiên hoạt động, chế độ hội thoại và revision gói TRƯỚC KHI gọi TTS (dùng ct để timeout không che 403/409).
            if (await CheckGroundedDeliveryBlockAsync(session, child, package, initiator, ct) is { } preBlock)
            {
                trace.Source = preBlock;
                return fallback;
            }

            var ttsRemaining = GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
            if (ttsRemaining <= TimeSpan.Zero)
            {
                trace.Source = "grounded_timeout";
                return fallback;
            }
            using var ttsDeadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
            ttsDeadline.CancelAfter(ttsRemaining < GroundedTtsLimit ? ttsRemaining : GroundedTtsLimit);

            byte[] audioBytes;
            string mimeType;
            var ttsStartedAt = Stopwatch.GetTimestamp();
            try
            {
                var generated = await (_groundedSpeechSynthesizer is not null
                    ? _groundedSpeechSynthesizer.SynthesizeAsync(detCheck.VerifiedText, ttsDeadline.Token)
                    : _ttsProvider!.GenerateAsync(detCheck.VerifiedText, ttsDeadline.Token))
                    .WaitAsync(ttsDeadline.Token);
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
