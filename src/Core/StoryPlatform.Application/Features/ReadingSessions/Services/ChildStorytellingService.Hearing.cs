using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>
/// Nghe lời nói khi AI là chính: hai bộ nghe chạy cùng lúc và cả hai cách nghe được giữ lại cho AI tự hiểu. Một chữ nghe không chắc
/// không còn làm mất cả câu, và Tale không bắt người nghe nói lại.
/// </summary>
public sealed partial class ChildStorytellingService
{
    /// <summary>Chỉ có một cách nghe và trung bình còn dưới mức này thì là tiếng ồn, không phải câu nói.</summary>
    private const double MinUsableConfidence = 0.40;

    /// <summary>Lời nói của một lượt. Chỉ ở trong bộ nhớ của lượt đó.</summary>
    private sealed class HeardTurn
    {
        public string? Transcript { get; set; }
        /// <summary>Cách nghe thứ hai, khác <see cref="Transcript"/>.</summary>
        public string? Other { get; set; }
        public (string Intent, string? TargetText)? Command { get; set; }
    }

    /// <summary>Hai cách nghe đang chạy. Rời lượt thì huỷ cách nghe chưa dùng tới.</summary>
    private sealed class Hearings(CancellationToken ct) : IDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public Task<IReadOnlyList<RecognizedWord>?> First { get; private set; } = Task.FromResult<IReadOnlyList<RecognizedWord>?>(null);
        public Task<IReadOnlyList<string>> Second { get; private set; } = Task.FromResult<IReadOnlyList<string>>([]);

        public void Start(
            Func<CancellationToken, Task<IReadOnlyList<RecognizedWord>>> first, Func<CancellationToken, Task<IReadOnlyList<string>>>? second)
        {
            First = Try<IReadOnlyList<RecognizedWord>?>(async token => await first(token), null);
            if (second is not null) Second = Try(second, []);
        }

        /// <summary>Bộ nghe không dùng được thì coi như không nghe thấy gì, còn cách kia.</summary>
        private async Task<T> Try<T>(Func<CancellationToken, Task<T>> hear, T nothing)
        {
            try { return await hear(_stop.Token); }
            catch (SpeechRecognitionUnavailableException) { return nothing; }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return nothing; }
        }

        public void Dispose()
        {
            _stop.Cancel();
            foreach (Task task in new Task[] { First, Second })
                _ = task.ContinueWith(done => _ = done.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }

    private void StartHearing(Hearings hearings, int sessionId, byte[] audio)
    {
        if (audio.Length == 0) return;
        var known = _sessionMemory.TakeHearing(sessionId, audio);
        var second = _wakePhraseRecognizer is null or { SharesQuestionModel: true } ? null : _wakePhraseRecognizer;
        hearings.Start(token => _recognizer.RecognizeAsync(audio, token),
            known is not null ? _ => Task.FromResult(known)
            : second is null ? null : token => second.TranscribeAsync(audio, StorytellingWakeWord.PhraseHints, token));
    }

    private async Task<(string Intent, string? TargetText)> UnderstandSpeechAsync(
        int childProfileId, StorytellingVoiceInteractRequest request, Hearings hearings, HeardTurn turn,
        IReadOnlyList<StoryVocabulary> heardVocab, StorytellingPagePosition at, string silence, CancellationToken ct)
    {
        var listening = (StorytellingIntents.FixedReply, (string?)StorytellingFixedReplies.Listening.Key);
        var childAsks = StorytellingInitiators.Normalize(request.Initiator ?? string.Empty) == StorytellingInitiators.Child;
        var vocabTerms = heardVocab.Select(word => word.Term).ToArray();

        var heard = await hearings.First.WaitAsync(ct);
        await RequireVoicePermissionAsync(childProfileId, request.Initiator, ct);
        if (heard is { Count: 0 } && silence == StorytellingIntents.Skip) return (silence, null);
        var words = heard ?? [];
        var said = Text(words);
        if (StorytellingWakeWord.Match(said) is { Addressed: true, HasQuestion: false }
            || request.CalledByName && (StorytellingWakeWord.ConfirmsCall(said) || StorytellingWakeWord.IsOnlyACall(words)))
            return listening;
        if (request.CalledByName) words = StorytellingWakeWord.StripCall(words);
        words = StorytellingPageRequest.NamePages(words, at);
        var first = Text(words);

        // Nghe chắc và rõ là lệnh hay câu hỏi: đi tiếp ngay, cách nghe thứ hai chỉ dùng nếu đã có sẵn.
        var resolved = StorytellingIntentResolver.ResolveFromSpeech(words, vocabTerms, out var sure);
        if (childAsks && StorytellingIntentResolver.IsUnfinishedRequest(sure)) return listening;
        var clear = sure is not null && (!childAsks || resolved.Intent != StorytellingIntents.Unknown
                                         || StorytellingIntentResolver.IsStoryQuestionText(sure));
        if (clear)
            return Take(first, hearings.Second.IsCompletedSuccessfully ? SecondText(await hearings.Second) : string.Empty);

        var hearing = await hearings.Second.WaitAsync(ct);
        await RequireVoicePermissionAsync(childProfileId, request.Initiator, ct);
        if (StorytellingWakeWord.Match(hearing) is { Addressed: true, HasQuestion: false }) return listening;
        var second = SecondText(hearing);
        if (sure is null && request.CalledByName && StorytellingWakeWord.IsCallWithoutRequest(hearing)) return listening;
        if (StorytellingIntentResolver.ResolvePlaybackCommand(second) is { } command && StorytellingSpokenRequest.Split(second) is null)
            return command;
        if (sure is not null) return Take(first, second);

        // Bé kể bị đau, bị đánh: một trong hai cách nghe ra là đủ.
        if (StorytellingTopicMatcher.MatchSafety(StorytellingIntentResolver.NormalizeText(first)) is { } safety)
            return (StorytellingIntents.FixedReply, safety.Key);
        var usable = words.Count > 0 && words.Average(word => word.Confidence ?? 0) >= MinUsableConfidence;
        return second.Length > 0 ? Take(second, first) : usable ? Take(first, string.Empty) : (StorytellingIntents.Unknown, null);

        static string Text(IReadOnlyList<RecognizedWord> spoken) => string.Join(' ', spoken.Select(word => word.Text));

        string SecondText(IReadOnlyList<string> hearing) =>
            StorytellingPageRequest.NamePages(StorytellingWakeWord.StripCall(hearing.FirstOrDefault()), at);

        (string Intent, string? TargetText) Take(string text, string other)
        {
            if (StorytellingSpokenRequest.Split(StorytellingIntentResolver.NormalizeText(text)) is var (order, question))
            {
                var asked = StorytellingIntentResolver.ResolveText(order, vocabTerms);
                if (asked.Intent == StorytellingIntents.Stop) return asked;
                // Trả lời xong thì truyện tự kể tiếp, không cần làm riêng.
                if (asked.Intent != StorytellingIntents.Resume) turn.Command = asked;
                text = question;
                if (StorytellingSpokenRequest.Split(StorytellingIntentResolver.NormalizeText(other)) is var (_, sameQuestion)) other = sameQuestion;
            }

            turn.Transcript = text;
            turn.Other = StorytellingIntentResolver.NormalizeText(other) is { Length: > 0 } plain
                         && plain != StorytellingIntentResolver.NormalizeText(text) ? other : null;
            return StorytellingIntentResolver.ResolveText(text, vocabTerms);
        }
    }

    /// <summary>Lệnh phát không cần gì thêm ngoài tốc độ hiện tại; null với các ý định khác.</summary>
    private static StorytellingInteractResponseDto? PlaybackResponse(
        string turnId, string intent, double currentRate, StorytellingResumePointDto resume) => intent switch
    {
        StorytellingIntents.Repeat => new(turnId, intent, StorytellingActions.ReplaySegment,
            "Mình cùng nghe lại đoạn này nhé.", null, null, false, false, resume with { PlaybackTimeMs = 0 }),
        StorytellingIntents.SlowDown => new(turnId, intent, StorytellingActions.SetPlaybackRate,
            "Mình sẽ kể chậm lại một chút để em nghe rõ hơn nhé.", null,
            Math.Round(Math.Clamp(currentRate - RateStep, MinPlaybackRate, MaxPlaybackRate), 2), false, false, resume),
        StorytellingIntents.SpeedUp => new(turnId, intent, StorytellingActions.SetPlaybackRate,
            "Mình sẽ kể nhanh hơn một chút nhé.", null,
            Math.Round(Math.Clamp(currentRate + RateStep, MinPlaybackRate, MaxPlaybackRate), 2), false, false, resume),
        StorytellingIntents.Pause => new(turnId, intent, StorytellingActions.Pause,
            "Mình tạm dừng ở đây nhé, khi nào muốn nghe tiếp em bấm nút loa nha.", null, null, false, false, resume),
        StorytellingIntents.Resume => new(turnId, intent, StorytellingActions.Resume, null, null, null, false, false, resume),
        StorytellingIntents.Stop => new(turnId, intent, StorytellingActions.Stop, null, null, null, false, false, resume),
        StorytellingIntents.Skip => new(turnId, intent, StorytellingActions.Continue, null, null, null, false, false, resume),
        _ => null
    };

    /// <summary>Lời đáp nói trước, lệnh làm sau. Lời về an toàn hay nhu cầu của bé thì dừng truyện, không làm lệnh nữa.</summary>
    private async Task<StorytellingInteractResponseDto> WithCommandAsync(
        StorytellingInteractResponseDto answer, StorytellingInteractResponseDto command, CancellationToken ct)
    {
        if (answer.Action is not (StorytellingActions.PlayApprovedResponse or StorytellingActions.Fallback)) return answer;
        if (command.IsFallback) return await AppendSpokenAsync(answer, StorytellingFixedReplies.LeftOutText, ct);
        return answer with
        {
            Action = command.Action, PlaybackRate = command.PlaybackRate, ReplayPages = command.ReplayPages, Resume = command.Resume,
            IsFallback = false, ListenAgain = false
        };
    }

    /// <summary>Nói thêm một câu cố định sau lời đáp. Hai đoạn âm thanh không ghép được thì đọc lại cả lời.</summary>
    private async Task<StorytellingInteractResponseDto> AppendSpokenAsync(
        StorytellingInteractResponseDto response, string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(response.ResponseText) || response.ReplyKey is not null
            || response.ResponseText.EndsWith(text, StringComparison.Ordinal)) return response;
        var whole = $"{response.ResponseText} {text}";
        return response with { ResponseText = whole, ResponseAudioUrl = await SpeakInfoAsync(whole, ct) ?? response.ResponseAudioUrl };
    }
}
