using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private const int MaxNamesToChoose = 3;

    /// <summary>Kết quả tìm câu đã duyệt cho một ý: một câu, hoặc nhiều nhân vật cùng hợp nên phải hỏi lại.</summary>
    private sealed record ApprovedLookup(
        StorytellingPackageItemState? Item, string? Name = null,
        IReadOnlyDictionary<string, StorytellingPackageItemState>? Choices = null);

    /// <summary>
    /// Câu hỏi mà cách so khớp từng chữ không hiểu được: nhiều ý, "bạn ấy", giả định, xin giải thích lại, hỏi trống không.
    /// Chỉ chọn trong câu đã duyệt của phần đã nghe. <c>Known</c> là phần đã trả lời được khi còn ý phải nhờ AI.
    /// </summary>
    private async Task<(StorytellingInteractResponseDto? Reply, StorytellingInteractResponseDto? Known)> ResolveApprovedQuestionAsync(
        string question, TopicContext context, BankContext bank, CancellationToken ct)
    {
        const string intent = StorytellingIntents.Explain;
        var focus = _sessionMemory.GetFocus(context.Session.Id, context.Package.StoryVersionId, context.Package.PackageRevision);
        var names = HeardNames(context);

        if (focus?.Choices is { } choices && ChosenName(question, choices.Keys) is { } chosen
            && context.Package.Items.FirstOrDefault(item => item.ItemId == choices[chosen]) is { } picked)
            return (await ApprovedAsync(picked), null);

        if (StorytellingChildQuestion.IsAboutRealWorld(question))
            return (Reply(StorytellingFixedReplies.OffTopic, context.TurnId, context.Resume), null);

        if (StorytellingChildQuestion.AsksToExplainAgain(question))
        {
            // Vừa giới thiệu nhân vật thì "chưa hiểu" là nói về đoạn đang nghe, không phải đoạn nhân vật xuất hiện lần đầu.
            var last = context.Package.Items.FirstOrDefault(item => item.ItemId == focus?.ItemId && !StorytellingAudioCatalog.IsCharacterPart(item.PartKey));
            var sceneId = last?.SceneId ?? (bank.HeardSceneIndexes.Contains(context.CurrentScene.SceneIndex) ? context.CurrentScene.Id : null as int?);
            var otherWords = last?.PartKey == StorytellingAudioCatalog.Explain ? StorytellingAudioCatalog.Recap : StorytellingAudioCatalog.Explain;
            if (context.Package.Items.FirstOrDefault(item => item.SceneId == sceneId && item.PartKey == otherWords
                    && !string.IsNullOrWhiteSpace(item.AudioStoragePath)) is { } again)
                return (await ApprovedAsync(again), null);
        }

        // Không nói rõ lúc nào thì là chuyện của đoạn đang nghe, không phải chuyện trùng chữ ở đoạn đầu.
        if (StorytellingChildQuestion.WhatHappenedTo(question) is { } who && bank.HeardSceneIndexes.Contains(context.CurrentScene.SceneIndex)
            && (who.Length == 0 || names.Any(name => StorytellingIntentResolver.NormalizeText(name) == who))
            && context.Package.Items.FirstOrDefault(item => item.SceneId == context.CurrentScene.Id && item.PartKey == StorytellingAudioCatalog.Recap
                && !string.IsNullOrWhiteSpace(item.AudioStoragePath)) is { } recap
            && (who.Length == 0 || ContainsNormalizedTerm(StorytellingIntentResolver.NormalizeText(recap.Text), who)))
            return (await ApprovedAsync(recap), null);

        var parts = StorytellingChildQuestion.Parts(question);
        if (parts.Count == 1 && !StorytellingChildQuestion.HasPronoun(question))
        {
            if (FindByAspect(question, context, bank) is { } ofAspect) return (await ApprovedAsync(ofAspect), null);
            return (focus?.ItemId is null && StorytellingChildQuestion.HasNothingToLookUp(question)
                ? await AskBackAsync(StorytellingFixedReplies.UnclearText) : null, null);
        }

        var found = new List<StorytellingPackageItemState>();
        var name = focus?.Name;
        var complete = true;
        foreach (var part in parts)
        {
            var lookup = LookUp(part, name, names, context, bank);
            // AI là chính: hai bạn cùng hợp thì đáp về cả hai, không hỏi lại là ai.
            if (lookup.Choices is { } several && _conversationOptions.AiFirst)
            {
                found.AddRange(several.Values.Take(2).Where(item => !found.Contains(item)));
                continue;
            }
            if (lookup.Choices is { } unclear)
            {
                _sessionMemory.SetFocus(context.Session.Id, context.Package.StoryVersionId, context.Package.PackageRevision,
                    new StorytellingFocus(null, null, unclear.ToDictionary(pair => pair.Key, pair => pair.Value.ItemId)));
                return (await AskBackAsync($"Em đang hỏi {string.Join(" hay ", unclear.Keys)} vậy?"), null);
            }

            name = lookup.Name ?? name;
            complete &= lookup.Item is not null;
            if (lookup.Item is { } item && !found.Contains(item)) found.Add(item);
            else if (lookup.Item is null && parts.Count == 1)
                return (StorytellingChildQuestion.HasNothingToLookUp(part) && name is null ? await AskBackAsync(StorytellingFixedReplies.UnclearText) : null, null);
        }

        if (found.Count == 0) return (null, null);
        var answer = await ApprovedAsync(found[0]);
        if (found.Count > 1)
        {
            var text = string.Join(' ', found.Select(item => item.Text.Trim()));
            answer = answer with { ResponseText = text, ResponseAudioUrl = await SpeakInfoAsync(text, ct) };
        }

        return complete ? (answer, null) : (null, answer);

        async Task<StorytellingInteractResponseDto?> AskBackAsync(string text) => _conversationOptions.AiFirst ? null :
            (await SpeakInfoAsync(intent, text, context, ct)) with { ListenAgain = true };

        async Task<StorytellingInteractResponseDto> ApprovedAsync(StorytellingPackageItemState item) =>
            ApprovedResponse(context.TurnId, intent, context.Resume, await SignItemAsync(item, ct));
    }

    /// <summary>"Thỏ Trắng đang làm gì", "Sóc Nhỏ có buồn không", "con học được gì": tìm theo điều bé hỏi khi không trùng chữ.</summary>
    private static StorytellingPackageItemState? FindByAspect(string question, TopicContext context, BankContext bank)
    {
        if (!StorytellingSectionAspects.NamesSomeoneOrLesson(question, context.Package)) return null;
        var heard = context.Scenes.Where(scene => bank.HeardSceneIndexes.Contains(scene.SceneIndex)).ToList();
        var candidates = StorytellingSectionAspects.AsksAboutEarlier(question)
            ? heard.Where(scene => scene.SceneIndex < context.CurrentScene.SceneIndex).OrderByDescending(scene => scene.SceneIndex)
            : heard.Where(scene => scene.Id == context.CurrentScene.Id).OrderBy(scene => scene.SceneIndex);
        return candidates.Select(scene => StorytellingSectionAspects.Find(context.Package.Items, scene.Id, question))
            .FirstOrDefault(item => item is not null);
    }

    /// <summary>
    /// "Bạn ấy" là nhân vật vừa được nói tới. Chưa nói tới ai thì thử từng nhân vật đã gặp: một người hợp thì trả lời, nhiều người
    /// cùng hợp thì hỏi lại chứ không tự chọn.
    /// </summary>
    private static ApprovedLookup LookUp(
        string part, string? focusName, IReadOnlyList<string> names, TopicContext context, BankContext bank)
    {
        var mentioned = NamesIn(part, names) is [var only] ? only : null;
        if (!StorytellingChildQuestion.HasPronoun(part))
            return new ApprovedLookup(FindByAspect(part, context, bank) ?? Match(part), mentioned);

        StorytellingPackageItemState? Match(string text) => StorytellingResponseBankMatcher.Match(context.Package.Items, text,
            text.EndsWith(" là ai", StringComparison.Ordinal) ? StorytellingIntents.CharacterInfo : StorytellingIntents.Unknown, bank);
        string About(string name) => StorytellingChildQuestion.WithName(part, StorytellingIntentResolver.NormalizeText(name));

        if (focusName is not null && (FindByAspect(About(focusName), context, bank) ?? Match(About(focusName))) is { } ofFocus)
            return new ApprovedLookup(ofFocus, focusName);

        var fits = names.Where(name => name != focusName)
            .Select(name => (Name: name, Item: (focusName is null ? FindByAspect(About(name), context, bank) : null) ?? Match(About(name))))
            .Where(fit => fit.Item is not null).ToList();
        if (fits.Count == 0) return new ApprovedLookup(null);
        // "Là ai" hợp với mọi nhân vật như nhau, gần hay xa; điều khác thì ưu tiên đoạn gần nhất.
        var nearest = fits.Min(fit => Math.Abs(fit.Item!.SceneIndex - context.CurrentScene.SceneIndex));
        var close = fits.Where(fit => StorytellingAudioCatalog.IsCharacterPart(fit.Item!.PartKey)
                                      || Math.Abs(fit.Item.SceneIndex - context.CurrentScene.SceneIndex) == nearest).ToList();
        return close.Count == 1 ? new ApprovedLookup(close[0].Item, close[0].Name)
            : new ApprovedLookup(null, null, close.Take(MaxNamesToChoose).ToDictionary(fit => fit.Name, fit => fit.Item!));
    }

    private static List<string> HeardNames(TopicContext context) => context.Package.Items
        .Where(item => StorytellingAudioCatalog.IsCharacterPart(item.PartKey) && item.MatchPhrases is { Count: > 0 })
        .OrderBy(item => item.SceneIndex).Select(item => item.MatchPhrases![0].Trim())
        .Where(name => name.Length > 0 && ContainsNormalizedTerm(context.NormalizedHeard, name))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Bé trả lời "Sóc" hay "bạn Sóc Nhỏ ạ" khi được hỏi lại: đủ để chỉ đúng một nhân vật.</summary>
    private static string? ChosenName(string answer, IEnumerable<string> names)
    {
        var said = StorytellingResponseBankMatcher.ContentTokens(answer);
        var fits = names.Where(name => said.All(StorytellingIntentResolver.NormalizeText(name).Split(' ').Contains)).ToList();
        return said.Count > 0 && fits.Count == 1 ? fits[0] : null;
    }

    private static List<string> NamesIn(string question, IEnumerable<string> names) => names
        .Where(name => StorytellingIntentResolver.ContainsPhrase(question, StorytellingIntentResolver.NormalizeText(name))).ToList();

    /// <summary>
    /// Nhớ nhân vật và câu vừa trả lời để hiểu "bạn ấy", "nói lại dễ hiểu hơn". Chỉ giữ tên nhân vật và mã câu đã duyệt trong
    /// bộ nhớ tạm, không giữ lời bé.
    /// </summary>
    private const int MaxWordsBeforeTheDoer = 3;

    private void RememberFocus(
        ReadingSession session, StorytellingPackageState package, IReadOnlyList<StorySegment> segments, string? transcript,
        StorytellingInteractResponseDto response)
    {
        var question = StorytellingIntentResolver.NormalizeText(transcript);
        if (response.IsFallback || response.ListenAgain || response.Action != StorytellingActions.PlayApprovedResponse
            || (response.ApprovedItemId is null && response.AnswerSource != "grounded_ai"))
        {
            // Câu "Thỏ Trắng là ai" chưa trả lời được thì "bạn ấy" ở câu sau vẫn là Thỏ Trắng.
            if (!response.ListenAgain && NamesIn(question, NamesOfStory()) is [var unanswered])
                _sessionMemory.SetFocus(session.Id, package.StoryVersionId, package.PackageRevision, new StorytellingFocus(
                    _sessionMemory.GetFocus(session.Id, package.StoryVersionId, package.PackageRevision)?.ItemId, unanswered, null));
            return;
        }
        var previous = _sessionMemory.GetFocus(session.Id, package.StoryVersionId, package.PackageRevision);
        var names = NamesOfStory();
        // Bé hỏi trống "nhân vật vừa làm gì" thì "bạn ấy" ở câu sau là người mà lời đáp vừa nói tới.
        var name = NamesIn(question, names) is [var asked] ? asked
            : ToldAbout(StorytellingIntentResolver.NormalizeText(response.ResponseText))
                ?? (StorytellingChildQuestion.PointsBack(question) ? previous?.Name : null);
        _sessionMemory.SetFocus(session.Id, package.StoryVersionId, package.PackageRevision,
            new StorytellingFocus(response.ApprovedItemId ?? previous?.ItemId, name, null));

        // Nhiều tên thì người đứng ngay đầu lời đáp là người làm: "Gấu Nâu tặng Thỏ Trắng…".
        string? ToldAbout(string reply) => NamesIn(reply, names) switch
        {
            [var only] => only,
            { Count: > 1 } several => several.Select(known => (Name: known, At: reply.IndexOf(StorytellingIntentResolver.NormalizeText(known), StringComparison.Ordinal)))
                .Where(known => known.At >= 0 && reply[..known.At].Count(letter => letter == ' ') <= MaxWordsBeforeTheDoer)
                .OrderBy(known => known.At).ThenByDescending(known => known.Name.Length).Select(known => known.Name).FirstOrDefault(),
            _ => null
        };

        // Truyện chưa có gói đã duyệt thì lấy tên ngay trong lời kể.
        List<string> NamesOfStory()
        {
            var prepared = package.Items.Where(item => StorytellingAudioCatalog.IsCharacterPart(item.PartKey) && item.MatchPhrases is { Count: > 0 })
                .Select(item => item.MatchPhrases![0].Trim()).Where(known => known.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return prepared.Count > 0 ? prepared : [.. StorytellingStoryWords.NamesIn(segments.Select(segment => segment.TextContent))];
        }
    }
}
