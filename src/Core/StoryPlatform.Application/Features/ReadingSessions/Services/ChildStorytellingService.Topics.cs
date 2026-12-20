using System.Collections.Concurrent;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private const string FixedReplySource = "fixed_reply";
    /// <summary>Câu gửi AI khi bé hỏi một đoạn kể gì; AI chỉ nhận các câu bé đã nghe của đoạn đó.</summary>
    private const string SectionContentQuestion = "Đoạn này vừa kể chuyện gì?";
    private const string StoryContentQuestion = "Tóm tắt nội dung truyện từ đầu tới giờ bằng hai hoặc ba câu ngắn, dùng đúng chữ trong truyện.";
    private const int MaxListedCharacters = 6;
    private const int MaxSpokenInfoCache = 200;
    private static readonly TimeSpan SpokenInfoLimit = TimeSpan.FromSeconds(8);
    /// <summary>Giọng đọc của câu ghép từ dữ liệu truyện ("Mình đang ở trang 2…"), dùng lại cho mọi bé vì không chứa gì về bé.</summary>
    private static readonly ConcurrentDictionary<string, string> SpokenInfo = new(StringComparer.Ordinal);

    private sealed record TopicContext(
        ReadingSession Session, string TurnId, string Initiator, IReadOnlyList<StoryScene> Scenes, StoryScene CurrentScene,
        StorySegment CurrentSegment, bool CurrentSceneAccessible, StorytellingHeardContext Heard,
        IReadOnlyList<StorySegment> Segments, IReadOnlyList<StorySegment> HeardSegments, string PartialHeard,
        StorytellingPartialScene? PartialScene, string NormalizedHeard, string NormalizedFuture,
        StorytellingPackageState Package, StorytellingResumePointDto Resume, IReadOnlyList<int>? PagesPerScene, int? CurrentPage,
        IntentTrace Trace, long StartedAt);

    private static StorytellingInteractResponseDto Reply(
        StorytellingFixedReply reply, string turnId, StorytellingResumePointDto resume, string intent = StorytellingIntents.FixedReply,
        bool isFallback = false) =>
        new(turnId, intent, reply.PausesStory ? StorytellingActions.Pause
                : isFallback ? StorytellingActions.Fallback : StorytellingActions.PlayApprovedResponse,
            reply.Text, null, null, isFallback, false, resume, AnswerSource: FixedReplySource, ReplyKey: reply.Key,
            ListenAgain: reply == StorytellingFixedReplies.Listening);

    /// <summary>Trả lời phần không phải câu hỏi chi tiết về truyện; null thì đi tiếp luồng trả lời nội dung.</summary>
    private async Task<StorytellingInteractResponseDto?> ResolveTopicAsync(
        string intent, string? targetText, TopicContext context, CancellationToken ct)
    {
        switch (intent)
        {
            // Nhật ký chỉ ghi là câu định sẵn, không ghi câu nào: bé kể bị đánh không được lộ ra nơi người khác xem được.
            case StorytellingIntents.FixedReply when StorytellingFixedReplies.Find(targetText) is { } reply:
                context.Trace.Source = FixedReplySource;
                return Reply(reply, context.TurnId, context.Resume);

            case StorytellingIntents.StoryTitle:
            {
                var story = await _unitOfWork.Repository<Story>().GetByIdAsync(context.Session.StoryId, ct);
                return string.IsNullOrWhiteSpace(story?.Title) ? null
                    : await SpeakInfoAsync(intent, $"Truyện này tên là {story.Title.Trim()}.", context, ct);
            }

            case StorytellingIntents.StoryProgress:
            {
                var total = SceneOfPages(context).Count;
                var page = Math.Clamp(context.CurrentPage ?? SceneOfPages(context).IndexOf(context.CurrentScene.SceneIndex) + 1, 1, total);
                return await SpeakInfoAsync(intent, page == total ? "Đây là trang cuối rồi em nhé."
                    : $"Mình đang ở trang {page}, còn {total - page} trang nữa là hết truyện.", context, ct);
            }

            case StorytellingIntents.StoryCharacters:
            {
                // Tên nhân vật lấy từ mục đã duyệt và phải có trong phần bé đã nghe.
                var names = context.Package.Items
                    .Where(item => item.PartKey.StartsWith(StorytellingAudioCatalog.CharacterPrefix, StringComparison.Ordinal)
                                   && item.MatchPhrases is { Count: > 0 })
                    .OrderBy(item => item.SceneIndex).Select(item => item.MatchPhrases![0].Trim())
                    .Where(name => name.Length > 0 && ContainsNormalizedTerm(context.NormalizedHeard, name))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxListedCharacters).ToList();
                return names.Count == 0 ? null
                    : await SpeakInfoAsync(intent, $"Tới giờ mình đã gặp {JoinNames(names)}.", context, ct);
            }

            case StorytellingIntents.SectionContent:
                return await ResolveSectionContentAsync(targetText, context, ct);

            case StorytellingIntents.StoryContent:
                return await ResolveStoryContentAsync(context, ct);

            default:
                return null;
        }
    }

    /// <summary>
    /// "Nội dung đoạn 3 là gì": đoạn đã nghe hết hoặc đã lật qua thì đọc câu đã duyệt của đúng đoạn đó: câu về hoạt động, cảm xúc,
    /// bài học nếu bé hỏi riêng điều đó, không thì tóm tắt. Đang nghe dở thì chỉ nhắc phần đã nghe; chưa tới thì không kể trước.
    /// </summary>
    private async Task<StorytellingInteractResponseDto> ResolveSectionContentAsync(
        string? question, TopicContext context, CancellationToken ct)
    {
        const string intent = StorytellingIntents.SectionContent;
        var sceneOfPage = SceneOfPages(context);
        var scene = context.CurrentScene;
        if (StorytellingPageRequest.Parse(question) is { Count: > 0 } pages)
        {
            if (pages[0] > sceneOfPage.Count) return NoSuchPage(context.TurnId, intent, sceneOfPage.Count, context.Resume);
            scene = context.Scenes.First(value => value.SceneIndex == sceneOfPage[pages[0] - 1]);
        }

        var heardOfScene = context.HeardSegments.Where(segment => segment.StorySceneId == scene.Id).ToList();
        var segmentCount = context.Segments.Count(segment => segment.StorySceneId == scene.Id);
        var isCurrent = scene.Id == context.CurrentScene.Id;
        var partial = isCurrent ? context.PartialHeard : string.Empty;
        var heardToTheEnd = segmentCount > 0 && (heardOfScene.Count == segmentCount || context.Heard.HasMovedPast(scene.SceneIndex));
        if (heardToTheEnd)
        {
            if (StorytellingSectionAspects.Find(context.Package.Items, scene.Id, question) is { } asked)
                return ApprovedResponse(context.TurnId, intent, context.Resume, await SignItemAsync(asked, ct));
            if (await ResolveApprovedItemAsync(context.Package, scene.Id, StorytellingAudioCatalog.Recap, ct) is { } recap)
                return ApprovedResponse(context.TurnId, intent, context.Resume, recap);
        }
        else if (!context.Heard.IsSceneAccessible(scene.SceneIndex)
                 && !(context.CurrentSceneAccessible && scene.SceneIndex <= context.CurrentScene.SceneIndex))
        {
            return await ResolveFallbackAsync(context.TurnId, StorytellingIntents.FutureSpoiler, context.Resume, context.Package,
                context.CurrentScene.Id, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        // Đoạn đã nghe hết mà chưa có tóm tắt thì không được báo là chưa kể xong.
        var unfinished = heardToTheEnd
            ? await ResolveFallbackAsync(context.TurnId, intent, context.Resume, context.Package, context.CurrentScene.Id, StorytellingAudioCatalog.FallbackNoAnswer, ct)
            : Reply(StorytellingFixedReplies.SectionUnfinished, context.TurnId, context.Resume, intent, isFallback: true);
        if (heardOfScene.Count == 0 && partial.Length == 0) return unfinished;
        return await TryResolveGroundedFactsAsync(
            context.Session, context.Package, context.Scenes, context.CurrentScene.Id, context.Initiator, heardOfScene,
            isCurrent ? context.PartialScene : null, partial, context.NormalizedHeard, context.NormalizedFuture,
            SectionContentQuestion, unfinished, context.Trace, context.StartedAt, ct, sentencesOnly: true);
    }

    /// <summary>
    /// "Nội dung của truyện này là gì": kể gọn phần bé đã nghe, không kể trước phần sau. Ghép câu mở đầu của các tóm tắt đã duyệt
    /// (đoạn đầu, đoạn giữa, đoạn mới nghe nhất); chưa nghe hết đoạn nào hoặc truyện chưa có tóm tắt thì AI soạn từ câu đã nghe.
    /// </summary>
    private async Task<StorytellingInteractResponseDto> ResolveStoryContentAsync(TopicContext context, CancellationToken ct)
    {
        const string intent = StorytellingIntents.StoryContent;
        var finished = context.Scenes.OrderBy(scene => scene.SceneIndex)
            .Where(scene => context.Segments.Count(segment => segment.StorySceneId == scene.Id) is > 0 and var all
                && (context.HeardSegments.Count(segment => segment.StorySceneId == scene.Id) == all || context.Heard.HasMovedPast(scene.SceneIndex)))
            .ToList();
        var recaps = finished
            .Select(scene => context.Package.Items.FirstOrDefault(item => item.SceneId == scene.Id && item.PartKey == StorytellingAudioCatalog.Recap)?.Text)
            .OfType<string>().Select(text => text.Trim()).Where(text => text.Length > 0).ToList();
        if (recaps.Count > 0)
        {
            int[] picked = [0, recaps.Count / 2, recaps.Count - 1];
            return await SpeakInfoAsync(intent, recaps.Count == 1 ? recaps[0] : string.Join(' ', picked.Distinct().Select(index => FirstSentence(recaps[index]))), context, ct);
        }

        // Đã nghe hết đoạn nào đó thì không được báo là chưa kể xong.
        var unanswered = finished.Count > 0
            ? await ResolveFallbackAsync(context.TurnId, intent, context.Resume, context.Package, context.CurrentScene.Id, StorytellingAudioCatalog.FallbackNoAnswer, ct)
            : Reply(StorytellingFixedReplies.SectionUnfinished, context.TurnId, context.Resume, intent, isFallback: true);
        if (context.HeardSegments.Count == 0 && context.PartialHeard.Length == 0) return unanswered;
        return await TryResolveGroundedFactsAsync(
            context.Session, context.Package, context.Scenes, context.CurrentScene.Id, context.Initiator, context.HeardSegments,
            context.PartialScene, context.PartialHeard, context.NormalizedHeard, context.NormalizedFuture,
            StoryContentQuestion, unanswered, context.Trace, context.StartedAt, ct, sentencesOnly: true);
    }

    private static string FirstSentence(string text)
    {
        var end = text.IndexOfAny(['.', '!', '?']);
        return (end < 0 ? text : text[..(end + 1)]).Trim();
    }

    private static List<int> SceneOfPages(TopicContext context) => SceneOfPages(context.Scenes, context.PagesPerScene);

    /// <summary>Cảnh của từng trang bé thấy trên màn; số trang gửi lên không khớp truyện thì coi như mỗi cảnh một trang.</summary>
    private static List<int> SceneOfPages(IEnumerable<StoryScene> scenes, IReadOnlyList<int>? pagesPerScene)
    {
        var ordered = scenes.OrderBy(scene => scene.SceneIndex).ToList();
        var valid = pagesPerScene is not null && pagesPerScene.Count == ordered.Count
                                              && pagesPerScene.All(count => count is >= 1 and <= MaxPagesPerScene);
        return ordered.SelectMany((scene, index) => Enumerable.Repeat(scene.SceneIndex, valid ? pagesPerScene![index] : 1)).ToList();
    }

    private static StorytellingInteractResponseDto NoSuchPage(
        string turnId, string intent, int pageCount, StorytellingResumePointDto resume) =>
        new(turnId, intent, StorytellingActions.Fallback, $"Truyện này chỉ có {pageCount} đoạn thôi, em chọn đoạn khác nhé.",
            null, null, true, false, resume, AnswerSource: "fallback");

    private static string JoinNames(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} và {names[^1]}";

    /// <summary>Câu ghép từ dữ liệu truyện, đọc bằng giọng tạo ngay lúc đó; không tạo được giọng thì vẫn hiện chữ.</summary>
    private async Task<StorytellingInteractResponseDto> SpeakInfoAsync(
        string intent, string text, TopicContext context, CancellationToken ct)
    {
        context.Trace.Source = "story_data";
        return new StorytellingInteractResponseDto(context.TurnId, intent, StorytellingActions.PlayApprovedResponse, text,
            await SpeakInfoAsync(text, ct), null, false, false, context.Resume, AnswerSource: "story_data");
    }

    private async Task<string?> SpeakInfoAsync(string text, CancellationToken ct)
    {
        if (SpokenInfo.TryGetValue(text, out var ready)) return ready;
        if (_groundedSpeechSynthesizer is null && _ttsProvider is null) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(SpokenInfoLimit);
        try
        {
            var generated = await SynthesizeReplyAsync(text, deadline.Token).WaitAsync(deadline.Token);
            if (generated is null || generated.Content.Length == 0
                || _audioQualityGate?.Validate(generated, SsmlTokenizer.Tokenize(text)).IsPass == false) return null;
            var audio = $"data:{(string.IsNullOrWhiteSpace(generated.MimeType) ? "audio/wav" : generated.MimeType)};base64,{Convert.ToBase64String(generated.Content)}";
            if (SpokenInfo.Count >= MaxSpokenInfoCache) SpokenInfo.Clear();
            return SpokenInfo.GetOrAdd(text, audio);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Bé hỏi về truyện mà chưa có lời đáp: chỉ lấy nhãn loại câu hỏi để người tạo biết nên soạn thêm gì.</summary>
    private static string? UnansweredKind(StorytellingInteractResponseDto response, string? transcript)
    {
        if (!response.IsFallback || string.IsNullOrWhiteSpace(transcript)
            || response.ResolvedIntent is not (StorytellingIntents.Unknown or StorytellingIntents.WordMeaning
                or StorytellingIntents.Explain or StorytellingIntents.CharacterInfo or StorytellingIntents.StoryCharacters)
            || (response.ReplyKey is { } key && key != StorytellingFixedReplies.WordUnknown.Key && key != StorytellingFixedReplies.NotTold.Key))
            return null;
        return response.ResolvedIntent == StorytellingIntents.WordMeaning
            ? StorytellingQuestionKinds.Meaning : StorytellingQuestionKinds.Of(transcript);
    }

    /// <summary>Gói hội thoại cũ chưa có giọng cho câu đáp chung: đọc đúng câu cố định của hệ thống để bé không chỉ thấy chữ.</summary>
    private async Task<StorytellingInteractResponseDto> SpeakSharedFallbackAsync(StorytellingInteractResponseDto response, CancellationToken ct) =>
        response is { IsFallback: true, ReplyKey: null, ResponseAudioUrl: null, ResponseText: { } text } && SharedFallbackTexts.Contains(text)
            ? response with { ResponseAudioUrl = await SpeakInfoAsync(text, ct) }
            : response;

    private static readonly HashSet<string> SharedFallbackTexts = new[]
    {
        StorytellingAudioCatalog.Fallback, StorytellingAudioCatalog.FallbackNoAnswer, StorytellingAudioCatalog.FallbackFuture
    }.Select(StorytellingAudioCatalog.FallbackText).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Lượt nói không có câu trả lời: thay câu chung chung bằng lời nói đúng lý do (ngoài truyện, chưa kể tới, từ chưa có nghĩa,
    /// chuyện riêng, nghe hai lần vẫn chưa rõ).
    /// </summary>
    private StorytellingInteractResponseDto ClarifyFallback(
        StorytellingInteractResponseDto response, IntentTrace trace, int sessionId, string? transcript)
    {
        var unheard = response is { IsFallback: true, ResolvedIntent: StorytellingIntents.Unknown } && transcript is null;
        if (!unheard)
            _turnGuard.ClearUnheard(sessionId);
        else if (_turnGuard.CountUnheard(sessionId) >= 2)
        {
            _turnGuard.ClearUnheard(sessionId);
            return Reply(StorytellingFixedReplies.NotHeardAgain, response.TurnId, response.Resume, response.ResolvedIntent, isFallback: true);
        }
        // Câu đáp mời bé "thử nói lại" thì phải nghe tiếp, không kể luôn. Lần thứ hai thì thôi để tiếng ồn không giữ truyện mãi.
        else return response with { ListenAgain = true };

        if (transcript is null || !response.IsFallback || response.ReplyKey is not null
            || response.ResolvedIntent is not (StorytellingIntents.Unknown or StorytellingIntents.WordMeaning
                or StorytellingIntents.Explain or StorytellingIntents.CharacterInfo or StorytellingIntents.StoryCharacters))
            return response;

        var reply = StorytellingUtterancePrivacy.Sanitize(transcript, null) is null && transcript.Length <= 240
            ? StorytellingFixedReplies.Private
            : trace.Source == "grounded_out_of_story" ? StorytellingFixedReplies.OffTopic
            : response.ResolvedIntent == StorytellingIntents.WordMeaning && StorytellingIntentResolver.AsksForAWord(transcript)
                ? StorytellingFixedReplies.WordUnknown
            : trace.Source == "grounded_insufficient" ? StorytellingFixedReplies.NotTold : null;
        return reply is null ? response
            : Reply(reply, response.TurnId, response.Resume, response.ResolvedIntent, isFallback: true);
    }
}
