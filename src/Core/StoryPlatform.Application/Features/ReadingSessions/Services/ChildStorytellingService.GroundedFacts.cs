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
    internal const string GroundedAiSource = "grounded_ai";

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
    /// <summary>Lượt đã lâu hơn mức này thì không soạn lại cho đủ ý mà nói rõ là còn thiếu.</summary>
    /// <summary>Lời đáp bị bộ kiểm tra từ chối thì chỉ soạn lại khi bé chưa phải chờ lâu.</summary>
    private static readonly TimeSpan RefusedRetryUntil = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CoverRetryUntil = TimeSpan.FromSeconds(5);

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
        bool imagine = false, bool scoped = false,
        IReadOnlyList<RequestedSection>? sections = null, IReadOnlyList<string>? aboutStory = null,
        StorytellingPagePosition? at = null, string? closing = null, bool wholeCast = false)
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

            // Hỏi về một đoạn thì không gửi kèm các lượt trước, nên "bạn ấy" phải được thay bằng tên từ đây.
            if (scoped) utterance = WithPersonMeant(utterance, session, package);
            trace.SanitizedUtteranceForMemory = utterance;
            var keptTurns = _sessionMemory.GetRecentTurns(
                session.Id, session.ChildProfileId, session.StoryVersionId ?? package.StoryVersionId, package.PackageRevision);
            // Cắt cả lúc đọc để Admin giảm số lượt thì phiên đang nghe cũng theo ngay.
            IReadOnlyList<GroundedConversationTurn> earlierTurns = keptTurns.Count == 0 ? [] : [.. keptTurns.TakeLast(await MemoryTurnsAsync(budget))];
            var recentTurns = sentencesOnly || scoped ? [] : earlierTurns;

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

            // Tên truyện, số trang: lấy từ dữ liệu truyện, đưa cho AI như một dữ kiện để đáp cùng các ý khác.
            var info = (aboutStory ?? []).Where(text => text.Length > 0).Select((text, at) => new StorytellingFactState(
                $"info{at + 1}", StorytellingFactCategories.Event, "Về truyện này", text, [], [], new Dictionary<int, string>(),
                IsApproved: true, ApprovedByUserId: null, ApprovedAt: null, Origin: "story_data"));
            StorytellingFactState[] usableFacts = [.. info, .. selection.SelectedHeardFacts.Take(StorytellingFactSelector.MaxSelectedFacts - (aboutStory?.Count ?? 0))];
            var factInputs = usableFacts
                .Select(f => new GroundedFactInput(f.FactId, f.Category, f.Title, f.Statement))
                .ToArray();
            trace.SelectedFactIds = factInputs.Select(f => f.FactId).ToArray();

            // Trò chuyện quanh truyện chỉ khi AI là chính, và phải có bộ kiểm tra độc lập đọc lại lời đáp.
            var allowChat = _conversationOptions.AiFirst && !imagine && !sentencesOnly && !scoped && _claimVerifier is not null;
            // Vừa hỏi bé xong, giờ ngủ hoặc chế độ chỉ nghe thì không hỏi thêm: để truyện còn kể tiếp.
            var mayAskBack = allowChat && recentTurns.LastOrDefault()?.NarratorReply.TrimEnd().EndsWith('?') != true
                && !(await LoadStorytellingSettingsAsync(child.Id, budget)).BedtimeMode && !await IsListenOnlyAsync(session, budget);
            // Suy ra điều truyện không nói thẳng: chỉ khi AI là chính và có bộ kiểm tra độc lập đọc lại.
            var needsThinking = StorytellingAnswerFocus.NeedsThinking(utterance);
            var mayInterpret = _conversationOptions.AiFirst && !imagine && (!sentencesOnly || needsThinking) && _claimVerifier is not null;
            var personMeant = scoped ? null : PersonMeant(utterance, session, package);
            var doubtsReply = _conversationOptions.AiFirst && !imagine && StorytellingChildQuestion.DoubtsTheReply(utterance);
            var focus = doubtsReply ? [] : StorytellingAnswerFocus.Of(utterance);
            var asksMeaning = allowChat && StorytellingChildQuestion.AsksWhatAHeardThingIs(utterance, heardSentences);
            mayAskBack &= !doubtsReply && !asksMeaning;
            var toldAbout = _conversationOptions.AiFirst && !imagine ? StorytellingStoryWords.SentencesNaming(utterance, heardSentences) : null;
            var request = new GroundedAnswerRequest(
                _conversationOptions.AiFirst ? StorytellingStoryWords.WithNamesAsTold(utterance, heardSentences) : utterance,
                factInputs,
                heardSentences,
                !imagine && recentTurns.Count > 0 ? recentTurns : null,
                focus.Count > 0 ? focus : null,
                CurrentSceneIndex: scenes.FirstOrDefault(scene => scene.Id == currentSceneId)?.SceneIndex,
                IsSceneScoped: scoped,
                AllowChat: allowChat,
                MayAskBack: mayAskBack,
                OtherHearing: OtherHearing(trace.Heard, transcript, child.Nickname),
                Sections: sections?.Select(section => new NamedSection(section.Page, section.Scene.SceneIndex)).ToArray(),
                At: at,
                AllowInterpretation: mayInterpret,
                PersonMeant: personMeant,
                HeardToTheEnd: _conversationOptions.AiFirst && normalizedFutureText.Length == 0 && partialHeard.Length == 0,
                DoubtsReply: doubtsReply,
                // Nhân vật ở nhiều đoạn trước thì AI hay chỉ nhìn đoạn đang nghe rồi nói là chưa kể.
                ToldAbout: focus.Contains(StorytellingAnswerFocus.Action) ? toldAbout : null,
                WholeCast: wholeCast);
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

            draft = StorytellingListedAnswer.Settle(StorytellingStoryWords.SpelledAsTold(draft, request), request);
            if (draft is null)
            {
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            // Mỗi lượt chỉ soạn lại một lần, và chỉ khi bé chưa phải chờ lâu.
            var rewritten = false;
            var tellsOfIt = toldAbout ?? (_conversationOptions.AiFirst && !imagine ? StorytellingStoryWords.SentencesSharingWordsWith(utterance, heardSentences) : null);
            bool MayWriteAgain() => !rewritten && mayInterpret && Stopwatch.GetElapsedTime(startedAt) < RefusedRetryUntil;
            async Task<GroundedAnswerDraft?> WriteAgainAsync(GroundedAnswerRequest again)
            {
                rewritten = true;
                return await RecomposeAsync(again, budget)
                    is { } written && (written.Status is GroundedAnswerStatuses.Answered or GroundedAnswerStatuses.Interpreted
                        || asksMeaning && written.Status == GroundedAnswerStatuses.Chat) ? written : null;
            }
            // AI hay bỏ cuộc dù truyện có kể, bằng chữ khác hay ở đoạn trước: bảo nó đọc lại một lần rồi mới nhận là truyện không kể. Hỏi
            // chuyện sắp tới, hay có hay không một thứ ("có máy bay không"), thì không kể là không kể, không cần đọc lại.
            if (draft.Status is GroundedAnswerStatuses.InsufficientEvidence or GroundedAnswerStatuses.OutOfStory && _claimVerifier is not null
                && request.ToldAbout is not null && request.Sections is null && focus is [StorytellingAnswerFocus.Action] && !StorytellingChildQuestion.AsksWhatComesNext(utterance)
                && !StorytellingChildQuestion.AsksYesOrNo(utterance) && StorytellingStoryWords.DeedTold(utterance, heardSentences) is { } deed)
                draft = deed;
            // Nhân vật hay thứ bé hỏi đã có trong truyện thì "ngoài truyện" cũng là bỏ cuộc nhầm.
            if ((draft.Status == GroundedAnswerStatuses.InsufficientEvidence
                    || draft.Status == GroundedAnswerStatuses.OutOfStory && (tellsOfIt is not null || asksMeaning))
                && _conversationOptions.AiFirst && _claimVerifier is not null
                && !imagine && !StorytellingChildQuestion.AsksWhatComesNext(utterance)
                && (needsThinking || closing is null && !StorytellingChildQuestion.AsksYesOrNo(utterance))
                && Stopwatch.GetElapsedTime(startedAt) < RefusedRetryUntil
                && await WriteAgainAsync(request with { UnansweredParts = [utterance], ToldAbout = tellsOfIt }) is { } closerLook)
                draft = closerLook;

            // Chỉ ghi lại trang bé xin; trang đó đã nghe tới chưa thì nơi gọi mới quyết định.
            if (draft.Status == GroundedAnswerStatuses.GoTo)
            {
                trace.GoToPage = draft.GoToPage is > 0 ? draft.GoToPage : null;
                trace.Source = trace.GoToPage is null ? "grounded_insufficient" : "grounded_go_to";
                return fallback;
            }

            if (string.Equals(draft.Status, GroundedAnswerStatuses.OutOfStory, StringComparison.Ordinal))
            {
                // "Nhân vật có máy bay không" vẫn là hỏi về truyện: truyện chưa kể, chứ không phải hỏi chuyện khác.
                trace.Source = _conversationOptions.AiFirst && StorytellingChildQuestion.IsAboutTheStory(utterance, heardSentences)
                    ? "grounded_insufficient" : "grounded_out_of_story";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            var chatting = allowChat && draft.Status == GroundedAnswerStatuses.Chat;
            bool Lists(GroundedAnswerDraft? answer) => _claimVerifier is not null && !imagine && !chatting && answer?.Listed is { Count: > 0 };
            // Câu "vì sao" thì lời đáp nào cũng là nối việc này với việc kia, dù AI ghi là truyện nói thẳng hay phải suy ra.
            bool Interprets(GroundedAnswerDraft? answer) => mayInterpret && (answer?.Status == GroundedAnswerStatuses.Interpreted
                || answer is { Status: GroundedAnswerStatuses.Answered, Parts: null or { Count: 1 } } && focus is [StorytellingAnswerFocus.Reason] && !Lists(answer));
            if (!chatting && !Interprets(draft) && !string.Equals(draft.Status, GroundedAnswerStatuses.Answered, StringComparison.Ordinal))
            {
                trace.Source = "grounded_insufficient";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            trace.DraftedFromIds = draft.Claims.SelectMany(claim => claim.FactIds ?? []).ToArray();

            // 3. Core kiểm tra trước khi phát (quy tắc xác định: mã hợp lệ, không rò rỉ chưa nghe,
            //    không tự thêm nhân vật/nguyên nhân/bài học, an toàn cho trẻ).
            GroundedVerificationResult Check(GroundedAnswerDraft? answer)
            {
                if (!imagine && !chatting && normalizedFutureText.Length > 0 && answer?.Claims is { Count: > 0 } guessed
                    && answer.Listed is null
                    && StorytellingChildQuestion.GuessesWhatComesNext(utterance, string.Join(' ', guessed.Select(claim => claim?.Text)), heardSentences))
                    return new GroundedVerificationResult(false, null, [], GuessedAhead);
                var byRule = CheckByRule(answer);
                // So từng chữ hay loại nhầm câu diễn đạt lại đúng ý. AI là chính thì bộ kiểm tra độc lập, vốn chỉ đọc phần đã nghe, xét
                // từng chi tiết; ở đây vẫn giữ các rào chắc chắn: mã câu đã nghe, tên đã gặp, chữ an toàn.
                if (_conversationOptions.AiFirst && _claimVerifier is not null && !imagine && !chatting && !Interprets(answer)
                    && (byRule.FailureReason is "INSUFFICIENT_CLAIM_GROUNDING" or "UNHEARD_STORY_LEAKAGE" or "UNSUPPORTED_CAUSE"
                            or "UNSUPPORTED_LESSON" or "UNSUPPORTED_ADDED_DETAIL" or "UNSUPPORTED_NEGATION" or NamedElsewhere
                        || byRule.IsValid && byRule.VerifiedClaims?.Count < answer!.Claims.Count)
                    && StorytellingGroundedAnswerVerifier.VerifyInterpreted(answer, heardSentences) is { IsValid: true } reworded)
                    byRule = reworded;
                return byRule;
            }
            GroundedVerificationResult CheckByRule(GroundedAnswerDraft? answer) => imagine
                ? StorytellingGroundedAnswerVerifier.VerifyImagined(answer, heardSentences)
                : chatting ? StorytellingGroundedAnswerVerifier.VerifyChat(answer, heardSentences, mayAskBack)
                : Interprets(answer) || Lists(answer) ? StorytellingGroundedAnswerVerifier.VerifyInterpreted(answer, heardSentences, Lists(answer))
                : StorytellingGroundedAnswerVerifier.VerifyDeterministic(
                    answer, usableFacts, selection.UnheardFacts, normalizedFutureText, utterance, normalizedHeardStory,
                    heardSentences, allowAntecedentContext: _claimVerifier is not null,
                    causeIsCheckedLater: _claimVerifier is not null
                        // Tóm tắt thường nối các việc bằng "nên", "vì": để bộ kiểm tra độc lập xét, như khi bé hỏi "vì sao".
                        && (sentencesOnly || focus.Contains(StorytellingAnswerFocus.Reason) || focus.Contains(StorytellingAnswerFocus.Relationship)),
                    summarizesStory: sentencesOnly && _claimVerifier is not null);
            var detCheck = Check(draft);

            // Hỏi chuyện sắp tới mà truyện chưa kể: nhận là chưa kể, không để AI đoán.
            if (detCheck.FailureReason == GuessedAhead)
            {
                trace.Source = "grounded_insufficient";
                trace.VerificationOutcome = $"rejected:{GuessedAhead}";
                await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                return fallback;
            }

            // Hỏi điều khác mà lại đọc gần y câu trước: soạn lại đúng một lần, và chỉ khi còn đủ giờ. Không có câu tốt hơn thì giữ câu đầu.
            if (!imagine && !chatting && detCheck is { IsValid: true, VerifiedText: { } firstText }
                && StorytellingAnswerFocus.RepeatsForAnotherQuestion(utterance, firstText, earlierTurns.LastOrDefault())
                && GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt) > GroundedComposeLimit + GroundedVerifyLimit
                && await RecomposeAsync(request with { AvoidRepeating = earlierTurns[^1].NarratorReply }, budget) is { } other
                && Check(other) is { IsValid: true } otherCheck)
            {
                draft = other;
                detCheck = otherCheck;
            }

            // Câu hỏi nhiều ý mà một ý không đủ căn cứ thì chỉ bỏ ý đó, không bỏ cả lời đáp. Lời giảng giải cũng vậy, miễn câu đầu,
            // là câu trả lời, đứng vững; so sánh mà mất một vế thì không còn là so sánh.
            var droppedClaim = false;
            if (!detCheck.IsValid && !imagine && !chatting && draft.Claims.Count > 1
                && (draft.Parts is { Count: > 1 }
                    || Interprets(draft) && !focus.Contains(StorytellingAnswerFocus.Comparison) && Check(draft with { Claims = [draft.Claims[0]] }).IsValid)
                && draft.Claims.Where(claim => Check(draft with { Claims = [claim] }).IsValid).ToArray() is { Length: > 0 } sound
                && Check(draft with { Claims = sound }) is { IsValid: true } soundCheck)
            {
                (draft, detCheck, droppedClaim) = (draft with { Claims = sound }, soundCheck, true);
            }

            // Lời đáp không dùng được: soạn lại đúng một lần thay vì để câu hỏi không có lời đáp.
            async Task<GroundedAnswerDraft?> RewriteAsync(GroundedAnswerDraft refused) => chatting || !MayWriteAgain() ? null
                : await WriteAgainAsync(request with { RefusedAnswer = string.Join(' ', refused.Claims.Select(claim => claim.Text)) });
            if (!detCheck.IsValid && await RewriteAsync(draft) is { } secondTry && Check(secondTry) is { IsValid: true } secondCheck)
                (draft, detCheck, droppedClaim) = (secondTry, secondCheck, false);

            // Mới đáp được một nửa ("kết quả gì và con học được gì"): soạn lại một lần cho đủ, không đủ hơn thì giữ câu đầu.
            // Ý còn thiếu chỉ là chi tiết truyện không kể ("nhà bạn ấy màu gì") thì hỏi lại cũng không có thêm gì.
            if (!chatting && detCheck.IsValid && draft.Parts is { Count: > 1 } asked
                && asked.Any(part => !part.Answered && StorytellingAnswerFocus.NeedsThinking(part.Quote)) && MayWriteAgain()
                && await WriteAgainAsync(request with { UnansweredParts = asked.Where(part => !part.Answered).Select(part => part.Quote).ToArray() })
                    is { } whole
                && Unanswered(whole) < Unanswered(draft) && whole.Claims.Count >= draft.Claims.Count && Check(whole) is { IsValid: true } wholeCheck)
                (draft, detCheck, droppedClaim) = (whole, wholeCheck, false);

            // Đối chiếu với chính lời bé: AI bỏ sót ý nào thì soạn lại đúng một lần, và chỉ khi lượt này chưa lâu.
            IReadOnlyList<string> MissedOf(GroundedAnswerDraft answer) =>
            [
                // "Qua hành động vừa rồi" không phải hỏi nhân vật làm gì: câu suy luận thì không đối chiếu theo chữ.
                .. Interprets(answer) ? [] : StorytellingSpokenRequest.Missed(utterance, answer.Parts, heardSentences, string.Join(' ', answer.Claims.Select(claim => claim.Text))),
                // Hỏi nhiều đoạn thì đoạn nào đã nghe cũng phải có ý lấy từ đoạn đó.
                .. (sections ?? []).Where(section => heardSentences.Where(sentence => sentence.SceneIndex == section.Scene.SceneIndex)
                        .Select(sentence => sentence.SentenceId).ToHashSet(StringComparer.OrdinalIgnoreCase) is { Count: > 0 } ids
                        && !answer.Claims.Any(claim => (claim.FactIds ?? []).Any(ids.Contains)))
                    .Select(section => $"đoạn {section.Page}")
            ];
            static int Unanswered(GroundedAnswerDraft answer) => answer.Parts?.Count(part => !part.Answered) ?? 0;
            var missed = imagine || chatting ? [] : MissedOf(draft);
            if (missed.Count > 0 && detCheck.IsValid && Stopwatch.GetElapsedTime(startedAt) < CoverRetryUntil
                && await RecomposeAsync(request with { MissedParts = missed }, budget) is { } fuller
                && Check(fuller) is { IsValid: true } fullerCheck
                && MissedOf(fuller) is var stillMissed && stillMissed.Count < missed.Count
                // Soạn lại mà trả lời được ít ý hơn thì giữ câu đầu.
                && Unanswered(fuller) <= Unanswered(draft))
            {
                (draft, detCheck, missed, droppedClaim) = (fuller, fullerCheck, stillMissed, false);
            }
            trace.AskedParts = draft.Parts?.Count;
            trace.AnsweredParts = draft.Parts?.Count(part => part.Answered);
            // Ý chưa trả lời được thì nói rõ, không bỏ qua trong im lặng.
            var leavesOut = !chatting && !imagine && (trace.LeftOutSection || missed.Count > 0
                || draft.Parts is { Count: > 1 } parts
                && (droppedClaim || parts.Any(part => !part.Answered) || detCheck.VerifiedClaims?.Count < draft.Claims.Count));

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
            string Spoken(string text, bool missesOne) => string.Join(' ', new[]
                { text, missesOne ? StorytellingFixedReplies.LeftOutText : null, closing }.OfType<string>());
            var spokenReply = Spoken(detCheck.VerifiedText, leavesOut);
            var speaking = SynthesizeReplyAsync(spokenReply, ttsDeadline.Token);
            dropSpeech.Watch(speaking);

            // 4. Kiểm tra hỗ trợ độc lập (nếu có đăng ký verifier): không chắc chắn -> dùng lời dự phòng.
            // Tên truyện, số trang lấy thẳng từ dữ liệu truyện, đáp đúng nguyên câu thì đã chắc chắn, không cần AI xét lại.
            var infoTexts = info.Select(fact => StorytellingIntentResolver.NormalizeText(fact.Statement)).ToHashSet(StringComparer.Ordinal);
            var allClaims = detCheck.VerifiedClaims ?? draft.Claims;
            var toVerify = imagine || chatting ? allClaims
                : allClaims.Where(claim => !infoTexts.Contains(StorytellingIntentResolver.NormalizeText(claim.Text))).ToArray();
            if (_claimVerifier is not null && toVerify.Count > 0)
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
                // Tóm cả truyện thì phải xét với mọi điều đã nghe: AI dẫn vài câu nhưng lời tóm có thể nhắc việc ở cảnh khác.
                var wholeStory = sentencesOnly && !scoped;
                // AI nêu đúng tên nhưng quên dẫn câu có tên đó: cho bộ kiểm tra độc lập đọc hết phần đã nghe thay vì loại luôn.
                var namedElsewhere = _conversationOptions.AiFirst && CheckByRule(draft).FailureReason == NamedElsewhere;
                var citedSentences = heardSentences
                    .Where(s => imagine || chatting || wholeStory || Interprets(draft) || Lists(draft) || doubtsReply || namedElsewhere || citedScenes.Contains(s.SceneIndex) || citedScenes.Contains(s.SceneIndex + 1)).ToArray();
                var verifyReq = new ClaimVerificationRequest(Lists(draft) ? StorytellingListedAnswer.WithoutNumber(toVerify) : toVerify, citedInputs, citedSentences,
                    ImaginedFor: imagine ? utterance : null,
                    Question: imagine || chatting ? null : AskedAndAnswered(request.Utterance, draft.Parts, toVerify.Count < allClaims.Count),
                    ConversationFor: chatting ? utterance : null,
                    OtherHearing: imagine || chatting ? null : request.OtherHearing,
                    Sections: imagine || chatting ? null : request.Sections,
                    Interprets: Interprets(draft),
                    PersonMeant: imagine || chatting ? null : personMeant,
                    Lists: Lists(draft) || doubtsReply && !chatting);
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

                // Chỉ bỏ ý không đủ căn cứ, giữ các ý bộ kiểm tra đã xác nhận. So sánh hai đoạn mà mất một đoạn thì không còn là so sánh.
                (string Text, GroundedVerificationResult Check)? rest = null;
                if (!focus.Contains(StorytellingAnswerFocus.Comparison) && verifyResult is { Supported: false, UnsupportedClaims: { Count: > 0 } wrong } && !imagine && !chatting
                    && toVerify.Where((_, at) => wrong.Contains(at + 1)).ToArray() is { Length: > 0 } refused
                    && allClaims.Where(claim => !refused.Contains(claim)).ToArray() is { Length: > 0 } kept
                    && Check(draft with { Claims = kept }) is { IsValid: true, VerifiedText: { } keptText } keptCheck)
                    rest = (keptText, keptCheck);
                // Chỉ hỏi một điều thì các ý còn lại vẫn trả lời điều đó, không có gì phải báo thiếu. Hỏi nhiều điều thì thử soạn lại cho đủ trước.
                var losesPart = draft.Parts is { Count: > 1 };
                if (verifyResult is { Supported: false } && (rest is null || losesPart) && await RewriteAsync(draft) is { } better
                    && (rest is null || Unanswered(better) == 0 && better.Claims.Count > rest.Value.Check.VerifiedClaims?.Count)
                    && Check(better) is { IsValid: true, VerifiedText: { } betterText } betterCheck
                    && await IsSupportedAsync(better, betterCheck))
                {
                    (draft, detCheck) = (better, betterCheck);
                    spokenReply = Spoken(betterText, better.Parts?.Any(part => !part.Answered) == true && better.Parts.Count > 1);
                    ttsDeadline.CancelAfter(GroundedTtsLimit);
                    speaking = SynthesizeReplyAsync(spokenReply, ttsDeadline.Token);
                    dropSpeech.Watch(speaking);
                }
                else if (rest is { } sure)
                {
                    detCheck = sure.Check;
                    spokenReply = Spoken(sure.Text, leavesOut || losesPart);
                    ttsDeadline.CancelAfter(GroundedTtsLimit);
                    speaking = SynthesizeReplyAsync(spokenReply, ttsDeadline.Token);
                    dropSpeech.Watch(speaking);
                }
                else if (verifyResult?.Supported != true)
                {
                    trace.Source = "grounded_rejected";
                    trace.VerificationOutcome = verifyResult is null
                        ? "uncertain:null"
                        : $"rejected:{verifyResult.Reason ?? "unsupported"}";
                    await EnsureGroundedTurnStillDeliverableAsync(session, package, initiator, ct);
                    return fallback;
                }
            }

            // Lời soạn lại cũng phải qua đúng bộ kiểm tra độc lập đó, xét với mọi điều đã nghe.
            async Task<bool> IsSupportedAsync(GroundedAnswerDraft answer, GroundedVerificationResult check)
            {
                var claims = check.VerifiedClaims ?? answer.Claims;
                var again = new ClaimVerificationRequest(Lists(answer) ? StorytellingListedAnswer.WithoutNumber(claims) : claims, factInputs, heardSentences,
                    Question: AskedAndAnswered(request.Utterance, answer.Parts, false), OtherHearing: request.OtherHearing, Sections: request.Sections,
                    Interprets: Interprets(answer), PersonMeant: personMeant, Lists: Lists(answer) || doubtsReply);
                var left = GroundedTurnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
                if (left <= TimeSpan.Zero || !_claimVerifier!.CanDispatch(again)) return false;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(budget);
                limit.CancelAfter(left < GroundedVerifyLimit ? left : GroundedVerifyLimit);
                try
                {
                    return await StorytellingHedge.RunAsync(token => _claimVerifier.VerifyAsync(again, token), VerifyPatience, limit.Token)
                        .WaitAsync(limit.Token) is { Supported: true };
                }
                // Không kiểm tra kịp lời soạn lại thì coi như không dùng được, phần đã chắc chắn vẫn được nói.
                catch (Exception) when (!budget.IsCancellationRequested)
                {
                    return false;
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
                    var gate = _audioQualityGate.Validate(generated, SsmlTokenizer.Tokenize(spokenReply));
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
                spokenReply,
                audioDataUri,
                null,
                false,
                false,
                fallback.Resume,
                ApprovedItemId: null,
                IsApprovedResponse: false,
                AnswerSource: GroundedAiSource,
                CitedFactIds: detCheck.CitedFactIds,
                // Tale vừa hỏi bé thì mở micro nghe bé đáp thay vì kể luôn.
                ListenAgain: chatting && detCheck.VerifiedText.EndsWith('?'));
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

    /// <summary>
    /// Phần câu hỏi mà lời đáp có trả lời. Ý truyện chưa kể thì Tale nói riêng là chưa trả lời được, nên không để bộ kiểm tra loại cả
    /// lời đáp đúng chỉ vì thiếu ý đó.
    /// </summary>
    /// <param name="infoAlreadySure">Ý về tên truyện, số trang, nhân vật đã đáp bằng dữ liệu truyện và không gửi đi kiểm tra.</param>
    /// <summary>Lời đáp gọi tên một nhân vật không có trong câu được dẫn.</summary>
    private const string NamedElsewhere = "UNSUPPORTED_CHARACTER_OR_ENTITY";

    private static string AskedAndAnswered(string utterance, IReadOnlyList<GroundedQuestionPart>? parts, bool infoAlreadySure)
    {
        if (parts is not { Count: > 1 }) return utterance;
        var left = parts.Where(part => part.Answered && !(infoAlreadySure && StorytellingIntentResolver.NormalizeText(part.Quote) is var quote
            && (StorytellingTopicMatcher.AsksTitle(quote) || StorytellingTopicMatcher.AsksProgress(quote)
                || StorytellingTopicMatcher.AsksCharacters(quote)))).Select(part => part.Quote).ToArray();
        return left.Length == 0 || left.Length == parts.Count ? utterance : string.Join(", ", left);
    }

    /// <summary>
    /// Cách nghe thứ hai của chính câu đang hỏi. Câu hỏi đã được đổi thành câu chuẩn ("Đoạn này vừa kể chuyện gì?") thì không kèm;
    /// chứa điều riêng tư hay chữ không an toàn thì bỏ.
    /// </summary>
    private static string? OtherHearing(HeardTurn? heard, string transcript, string? nickname) =>
        heard is { Other: { } other } && heard.Transcript == transcript && StorytellingUnsafeWords.Find(other) is null
            ? StorytellingUtterancePrivacy.Sanitize(other, nickname) : null;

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

    private const string GuessedAhead = "GUESSED_AHEAD";

    /// <summary>Lần soạn lại hỏng hay quá giờ thì bỏ qua, câu đầu vẫn dùng được.</summary>
    private async Task<GroundedAnswerDraft?> RecomposeAsync(GroundedAnswerRequest request, CancellationToken budget)
    {
        if (!_groundedAnswerComposer!.CanDispatch(request)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
        deadline.CancelAfter(GroundedComposeLimit);
        try
        {
            return StorytellingListedAnswer.Settle(StorytellingStoryWords.SpelledAsTold(
                await _groundedAnswerComposer.ComposeAsync(request, deadline.Token).WaitAsync(deadline.Token), request), request);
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
        await RequireActiveSessionAsync(session.ChildProfileId, session.Id, ct, allowFinished: true);
        await RequireVoicePermissionAsync(session.ChildProfileId, initiator, ct);
        var settings = await LoadStorytellingSettingsAsync(session.ChildProfileId, ct);
        if (!settings.ConversationEnabled)
            throw StorytellingConversationOptions.Disabled();
        var currentPackage = await LoadConversationPackageAsync(session, package.StoryVersionId, ct);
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
