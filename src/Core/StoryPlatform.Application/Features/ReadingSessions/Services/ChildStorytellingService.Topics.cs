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

            case StorytellingIntents.StoryTitle or StorytellingIntents.StoryProgress or StorytellingIntents.StoryCharacters:
                return await StoryInfoAsync(intent, context, ct) is { } info ? await SpeakInfoAsync(intent, info, context, ct) : null;

            case StorytellingIntents.SectionContent:
                return await ResolveSectionContentAsync(targetText, context, ct);

            case StorytellingIntents.StoryContent:
                return await ResolveStoryContentAsync(context, ct);

            default:
                return null;
        }
    }

    /// <summary>Tên truyện, số trang còn lại hoặc các nhân vật đã gặp, viết thành câu; null khi không có dữ liệu.</summary>
    private async Task<string?> StoryInfoAsync(string intent, TopicContext context, CancellationToken ct)
    {
        if (intent == StorytellingIntents.StoryTitle)
            return (await _unitOfWork.Repository<Story>().GetByIdAsync(context.Session.StoryId, ct))?.Title?.Trim() is { Length: > 0 } title
                ? $"Truyện này tên là {title}." : null;
        if (intent == StorytellingIntents.StoryCharacters)
        {
            // Tên nhân vật lấy từ mục đã duyệt và phải có trong phần bé đã nghe.
            var names = context.Package.Items
                .Where(item => item.PartKey.StartsWith(StorytellingAudioCatalog.CharacterPrefix, StringComparison.Ordinal)
                               && item.MatchPhrases is { Count: > 0 })
                .OrderBy(item => item.SceneIndex).Select(item => item.MatchPhrases![0].Trim())
                .Where(name => name.Length > 0 && ContainsNormalizedTerm(context.NormalizedHeard, name))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxListedCharacters).ToList();
            return names.Count == 0 ? null : $"Tới giờ mình đã gặp {JoinNames(names)}.";
        }
        var total = SceneOfPages(context).Count;
        var page = Math.Clamp(context.CurrentPage ?? SceneOfPages(context).IndexOf(context.CurrentScene.SceneIndex) + 1, 1, total);
        return page == total ? "Đây là trang cuối rồi em nhé." : $"Mình đang ở trang {page}, còn {total - page} trang nữa là hết truyện.";
    }

    /// <summary>
    /// "Nội dung đoạn 3 là gì": đoạn đã nghe hết hoặc đã lật qua thì đọc câu đã duyệt của đúng đoạn đó: câu về hoạt động, cảm xúc,
    /// bài học nếu bé hỏi riêng điều đó, không thì tóm tắt. Đang nghe dở thì chỉ nhắc phần đã nghe; chưa tới thì không kể trước.
    /// </summary>
    private async Task<StorytellingInteractResponseDto> ResolveSectionContentAsync(
        string? question, TopicContext context, CancellationToken ct)
    {
        const string intent = StorytellingIntents.SectionContent;
        var (requested, stop) = await RequestedScenesAsync(question ?? string.Empty, intent, context, ct);
        if (stop is not null) return stop;
        RememberSection(context, requested[^1].Page > 0 ? requested[^1].Page : context.CurrentPage ?? 0);
        if (requested.Count > 1) return await ResolveSectionsContentAsync(question!, requested, context, ct);
        var scene = requested[0].Scene;

        var heardOfScene = context.HeardSegments.Where(segment => segment.StorySceneId == scene.Id).ToList();
        var segmentCount = context.Segments.Count(segment => segment.StorySceneId == scene.Id);
        var isCurrent = scene.Id == context.CurrentScene.Id;
        var partial = isCurrent ? context.PartialHeard : string.Empty;
        var heardToTheEnd = segmentCount > 0 && (heardOfScene.Count == segmentCount || context.Heard.HasMovedPast(scene.SceneIndex));
        // Bé hỏi riêng cảm xúc, hành động… của đoạn thì giữ đúng điều đó suốt cả lượt, không đổi thành xin tóm tắt.
        var detail = WithPersonMeant(
            StorytellingTopicMatcher.WithoutSection(StorytellingIntentResolver.NormalizeText(question)).Trim(), context.Session, context.Package);
        var told = StorytellingHeardContextResolver.ExtractHeardSentences(context.Scenes,
            heardToTheEnd ? context.Segments.Where(segment => segment.StorySceneId == scene.Id).ToList() : heardOfScene, scene.Id,
            heardToTheEnd ? string.Empty : partial);
        var prepared = AnswerSection(detail, scene, requested[0].Page, heardToTheEnd, told, context);
        if (prepared.IsComplete && !_conversationOptions.AiFirst) return (await SpeakSectionAnswerAsync(prepared, context, ct))!;
        if (!heardToTheEnd && !context.Heard.IsSceneAccessible(scene.SceneIndex)
                 && !(context.CurrentSceneAccessible && scene.SceneIndex <= context.CurrentScene.SceneIndex))
        {
            return await ResolveFallbackAsync(context.TurnId, StorytellingIntents.FutureSpoiler, context.Resume, context.Package,
                context.CurrentScene.Id, StorytellingAudioCatalog.FallbackFuture, ct);
        }

        // Đoạn đã nghe hết mà chưa có tóm tắt thì không được báo là chưa kể xong.
        var unfinished = heardToTheEnd
            ? await ResolveFallbackAsync(context.TurnId, intent, context.Resume, context.Package, context.CurrentScene.Id, StorytellingAudioCatalog.FallbackNoAnswer, ct)
            : Reply(StorytellingFixedReplies.SectionUnfinished, context.TurnId, context.Resume, intent, isFallback: true);
        if (heardOfScene.Count == 0 && partial.Length == 0) return await SpeakSectionAnswerAsync(prepared, context, ct) ?? unfinished;
        var normalizedSection = StorytellingIntentResolver.NormalizeText(
            string.Join(' ', heardOfScene.Select(segment => segment.TextContent).Append(partial)));
        var sent = HasMoreThanASummary(detail) ? detail : SectionContentQuestion;
        var reply = await TryResolveGroundedFactsAsync(
            context.Session, context.Package, context.Scenes, scene.Id, context.Initiator, heardOfScene,
            isCurrent ? context.PartialScene : null, partial, normalizedSection, context.NormalizedFuture,
            sent, unfinished, context.Trace, context.StartedAt, ct, sentencesOnly: true, scoped: true);
        if (!reply.IsFallback || context.Trace.Source == "grounded_unheard") return reply;
        if (await SpeakSectionAnswerAsync(prepared, context, ct) is { } ready) return ready;
        return sent == SectionContentQuestion
            ? await InTheStorysOwnWordsAsync(reply, heardOfScene, scene.Id, partial, context, ct) : reply;
    }

    /// <summary>"Đoạn 1 và đoạn 2 kể gì": trả lời luôn về mọi đoạn đã nghe trong số đó, không hỏi lại là đoạn nào trước.</summary>
    private async Task<StorytellingInteractResponseDto> ResolveSectionsContentAsync(
        string question, IReadOnlyList<RequestedSection> requested, TopicContext context, CancellationToken ct)
    {
        const string intent = StorytellingIntents.SectionContent;
        var ids = requested.Select(section => section.Scene.Id).ToHashSet();
        var heard = context.HeardSegments.Where(segment => ids.Contains(segment.StorySceneId)).ToList();
        var partial = ids.Contains(context.CurrentScene.Id) ? context.PartialHeard : string.Empty;
        var unfinished = Reply(StorytellingFixedReplies.SectionUnfinished, context.TurnId, context.Resume, intent, isFallback: true);
        var unanswered = unfinished;
        if (_conversationOptions.AiFirst && (heard.Count > 0 || partial.Length > 0))
        {
            var reply = await TryResolveGroundedFactsAsync(
                context.Session, context.Package, context.Scenes, partial.Length > 0 ? context.CurrentScene.Id : requested[^1].Scene.Id,
                context.Initiator, heard, partial.Length > 0 ? context.PartialScene : null, partial,
                StorytellingIntentResolver.NormalizeText(string.Join(' ', heard.Select(segment => segment.TextContent).Append(partial))),
                context.NormalizedFuture, question, unfinished, context.Trace, context.StartedAt, ct,
                sentencesOnly: true, scoped: true, sections: requested);
            if (!reply.IsFallback || context.Trace.Source == "grounded_unheard") return reply;
            unanswered = reply;
        }

        // Hỏi hai đoạn khác nhau thế nào: nêu số đoạn trước mỗi câu để nghe ra câu nào của đoạn nào.
        var compares = StorytellingAnswerFocus.Of(question).Contains(StorytellingAnswerFocus.Comparison);
        var told = StorytellingHeardContextResolver.ExtractHeardSentences(context.Scenes, heard, context.CurrentScene.Id, partial);
        var detail = WithPersonMeant(StorytellingTopicMatcher.WithoutSection(StorytellingIntentResolver.NormalizeText(question)).Trim(), context.Session, context.Package);
        var recaps = requested.Select(section => (section.Page, Text: compares || !HasMoreThanASummary(detail)
                ? RecapOf(section.Scene) ?? OwnSentenceOf(section.Scene.SceneIndex, told, context.Trace.DraftedFromIds)
                : AnswerSection(detail, section.Scene, section.Page, IsTold(section.Scene),
                    [.. told.Where(sentence => sentence.SceneIndex == section.Scene.SceneIndex)], context).Texts is { Count: > 0 } texts ? string.Join(' ', texts) : null))
            .Where(section => section.Text is not null)
            .Select(section => compares ? $"Đoạn {section.Page}: {section.Text}" : section.Text!).ToList();
        if (recaps.Count == 0) return unanswered;
        if (context.Trace.LeftOutSection || recaps.Count < requested.Count) recaps.Add(StorytellingFixedReplies.LeftOutText);
        return await SpeakInfoAsync(intent, string.Join(' ', recaps), context, ct);

        // Tóm tắt nói về cả đoạn nên chỉ dùng khi đoạn đó đã nghe hết hoặc đã qua.
        bool IsTold(StoryScene scene) => context.Heard.HasMovedPast(scene.SceneIndex)
            || context.Segments.Where(segment => segment.StorySceneId == scene.Id).All(context.HeardSegments.Contains);
        string? RecapOf(StoryScene scene) => IsTold(scene)
            && context.Package.Items.FirstOrDefault(item => item.SceneId == scene.Id && item.PartKey == StorytellingAudioCatalog.Recap)?.Text is { } recap
            && !string.IsNullOrWhiteSpace(recap) ? FirstSentence(recap) : null;
    }

    private static readonly HashSet<string> SummaryWords = new(StringComparer.Ordinal)
        { "nội", "dung", "kể", "nói", "chuyện", "truyện", "tóm", "tắt", "xảy", "biết", "hỏi", "muốn", "đoạn", "trang", "cảnh", "phần", "tale" };

    /// <summary>"Nội dung đoạn 2 có bạn Gấu không": ngoài xin tóm tắt còn hỏi điều khác, phải gửi đúng lời bé.</summary>
    private static bool HasMoreThanASummary(string detail) =>
        StorytellingAnswerFocus.Of(detail).Any(focus => focus != StorytellingAnswerFocus.Summary)
        || StorytellingResponseBankMatcher.ContentTokens(detail).Any(token => !SummaryWords.Contains(token));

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
        if (recaps.Count > 0 && !_conversationOptions.AiFirst) return await FromRecapsAsync();

        // Đã nghe hết đoạn nào đó thì không được báo là chưa kể xong.
        var unanswered = finished.Count > 0
            ? await ResolveFallbackAsync(context.TurnId, intent, context.Resume, context.Package, context.CurrentScene.Id, StorytellingAudioCatalog.FallbackNoAnswer, ct)
            : Reply(StorytellingFixedReplies.SectionUnfinished, context.TurnId, context.Resume, intent, isFallback: true);
        if (context.HeardSegments.Count == 0 && context.PartialHeard.Length == 0) return recaps.Count > 0 ? await FromRecapsAsync() : unanswered;
        var reply = await TryResolveGroundedFactsAsync(
            context.Session, context.Package, context.Scenes, context.CurrentScene.Id, context.Initiator, context.HeardSegments,
            context.PartialScene, context.PartialHeard, context.NormalizedHeard, context.NormalizedFuture,
            StoryContentQuestion, unanswered, context.Trace, context.StartedAt, ct, sentencesOnly: true);
        if (!reply.IsFallback) return reply;
        return recaps.Count > 0 ? await FromRecapsAsync()
            : await InTheStorysOwnWordsAsync(reply, context.HeardSegments, context.CurrentScene.Id, context.PartialHeard, context, ct);

        Task<StorytellingInteractResponseDto> FromRecapsAsync()
        {
            int[] picked = [0, recaps.Count / 2, recaps.Count - 1];
            return SpeakInfoAsync(intent, recaps.Count == 1 ? recaps[0] : string.Join(' ', picked.Distinct().Select(index => FirstSentence(recaps[index]))), context, ct);
        }
    }

    private const int MaxOwnSentences = 3;

    /// <summary>
    /// Hỏi truyện hay đoạn kể gì mà lời AI soạn không dùng được, lại không có tóm tắt đã duyệt: đọc nguyên văn vài câu đã nghe, trước hết là
    /// những câu AI đã chọn. Lời của chính truyện nên không thể sai hay kể trước phần sau.
    /// </summary>
    private async Task<StorytellingInteractResponseDto> InTheStorysOwnWordsAsync(
        StorytellingInteractResponseDto unanswered, IReadOnlyList<StorySegment> heard, int currentSceneId, string partial,
        TopicContext context, CancellationToken ct)
    {
        if (!_conversationOptions.AiFirst || context.Trace.Source is not ("grounded_rejected" or "grounded_insufficient"
                or "grounded_out_of_story" or "grounded_error" or "grounded_timeout" or "ai_capped")) return unanswered;
        // Lời thoại dài bị cắt giữa ngoặc kép thì đọc lên cụt: bỏ câu đó.
        var sentences = StorytellingHeardContextResolver.ExtractHeardSentences(context.Scenes, heard, currentSceneId, partial)
            .Where(sentence => sentence.Text.Count(letter => letter == '“') == sentence.Text.Count(letter => letter == '”')).ToList();
        var chosen = (context.Trace.DraftedFromIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var told = sentences.Where(sentence => chosen.Contains(sentence.SentenceId)).ToList();
        if (told.Count == 0)
        {
            // Mỗi cảnh một câu; câu có nhân vật nói được chuyện gì xảy ra, câu tả nắng gió thì không.
            var names = sentences.SelectMany(sentence => StorytellingGroundedAnswerVerifier.NamesInside(sentence.Text)).ToHashSet(StringComparer.Ordinal);
            var aboutSomeone = sentences.OrderByDescending(sentence => sentence.Text.Split(' ').Any(names.Contains)).ToList();
            told = (sentences.Select(sentence => sentence.SceneIndex).Distinct().Count() > 1
                    ? aboutSomeone.DistinctBy(sentence => sentence.SceneIndex) : aboutSomeone.Take(MaxOwnSentences))
                .OrderBy(sentence => sentences.IndexOf(sentence)).ToList();
        }
        if (told.Count == 0) return unanswered;
        if (told.Count > MaxOwnSentences) told = [told[0], told[told.Count / 2], told[^1]];
        while (told.Count > 1 && told.Sum(sentence => sentence.Text.Length + 1) > StorytellingGroundedAnswerVerifier.MaxAnswerLength)
            told.RemoveAt(told.Count / 2);
        return await SpeakInfoAsync(unanswered.ResolvedIntent, string.Join(' ', told.Select(sentence => sentence.Text.Trim())), context, ct);
    }

    private static string FirstSentence(string text)
    {
        var end = text.IndexOfAny(['.', '!', '?']);
        return (end < 0 ? text : text[..(end + 1)]).Trim();
    }

    private static List<int> SceneOfPages(TopicContext context) => SceneOfPages(context.Scenes, context.PagesPerScene);

    private sealed record RequestedSection(int Page, StoryScene Scene);

    private const int MaxNamedSections = 3;

    /// <summary>Các đoạn bé hỏi theo số trang trên màn; không nêu số thì là đoạn đang nghe. Không mở phần chưa kể tới.</summary>
    private async Task<(IReadOnlyList<RequestedSection> Requested, StorytellingInteractResponseDto? Stop)> RequestedScenesAsync(
        string question, string intent, TopicContext context, CancellationToken ct)
    {
        var pages = StorytellingPageRequest.Parse(question);
        var indexes = SceneOfPages(context);
        if (pages.All(page => page > indexes.Count) && pages.Count > 0 || StorytellingTopicMatcher.HasInvalidPageNumber(question))
            return ([], NoSuchPage(context.TurnId, intent, indexes.Count, context.Resume));
        if (pages.Count == 0) return ([new RequestedSection(0, context.CurrentScene)], null);

        var named = pages.Where(page => page <= indexes.Count)
            .Select(page => new RequestedSection(page, context.Scenes.First(scene => scene.SceneIndex == indexes[page - 1])))
            .DistinctBy(section => section.Scene.Id).ToList();
        if (pages.Count == 1)
            return NotReached(named[0])
                ? (named, await ResolveFallbackAsync(context.TurnId, StorytellingIntents.FutureSpoiler, context.Resume,
                    context.Package, named[0].Scene.Id, StorytellingAudioCatalog.FallbackFuture, ct))
                : (named, null);

        var reached = named.Where(section => !NotReached(section) && (context.Heard.IsSceneAccessible(section.Scene.SceneIndex)
                || context.CurrentSceneAccessible && section.Scene.SceneIndex <= context.CurrentScene.SceneIndex))
            .Take(MaxNamedSections).ToList();
        context.Trace.LeftOutSection = reached.Count < named.Count || pages.Any(page => page > indexes.Count);
        return reached.Count > 0 ? (reached, null)
            : ([], await ResolveFallbackAsync(context.TurnId, StorytellingIntents.FutureSpoiler, context.Resume, context.Package,
                context.CurrentScene.Id, StorytellingAudioCatalog.FallbackFuture, ct));

        // Cảnh có nhiều tranh: trang sau của chính cảnh đang kể vẫn là phần chưa nghe.
        bool NotReached(RequestedSection section) => section.Scene.Id == context.CurrentScene.Id
            && context.CurrentPage is > 0 && section.Page > context.CurrentPage
            && context.Segments.Any(segment => segment.StorySceneId == section.Scene.Id && !context.HeardSegments.Contains(segment));
    }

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
        if (_groundedSpeechSynthesizer is null && _ttsProvider is null) return null;
        if (SpokenInfo.TryGetValue(text, out var ready)) return ready;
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

    /// <summary>Hai bộ nghe đều không ra chữ nào: nói thật một câu rồi kể tiếp.</summary>
    private async Task<StorytellingInteractResponseDto> SayMissedAsync(StorytellingInteractResponseDto response, CancellationToken ct) =>
        response with
        {
            ResponseText = StorytellingFixedReplies.MissedText, ResponseAudioUrl = await SpeakInfoAsync(StorytellingFixedReplies.MissedText, ct),
            ApprovedItemId = null, IsApprovedResponse = false
        };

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

        var reply = StorytellingUtterancePrivacy.Sanitize(transcript, null) is null && transcript.Length <= StorytellingUtterancePrivacy.MaxLength
            ? StorytellingFixedReplies.Private
            : trace.Source == "grounded_out_of_story" ? StorytellingFixedReplies.OffTopic
            : response.ResolvedIntent == StorytellingIntents.WordMeaning && StorytellingIntentResolver.AsksForAWord(transcript)
                ? StorytellingFixedReplies.WordUnknown
            : trace.Source == "grounded_insufficient" ? StorytellingFixedReplies.NotTold : null;
        return reply is null ? response
            : Reply(reply, response.TurnId, response.Resume, response.ResolvedIntent, isFallback: true);
    }
}
