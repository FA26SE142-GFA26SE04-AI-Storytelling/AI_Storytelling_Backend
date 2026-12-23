using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>Trả lời từng ý của câu hỏi về một đoạn khi AI tắt hoặc không trả lời được.</summary>
public sealed partial class ChildStorytellingService
{
    private const int MaxOwnDeeds = 2;

    /// <summary>Lời đáp ghép từ câu đã duyệt và câu của chính truyện. <c>IsComplete</c> khi mọi ý đều có câu đã duyệt.</summary>
    private sealed record SectionAnswer(IReadOnlyList<StorytellingPackageItemState> Items, IReadOnlyList<string> Texts, bool LeavesOut, bool IsComplete);

    /// <summary>
    /// Mỗi ý một câu: xin tóm tắt thì tóm tắt, hỏi việc làm hay cảm xúc thì câu đã duyệt về điều đó, không có thì câu của chính truyện
    /// nói điều đó. Không bao giờ đọc bản tóm tắt thay cho một ý khác, vì hai câu hỏi khác nhau sẽ nghe cùng một lời đáp.
    /// </summary>
    /// <param name="detail">Điều bé hỏi, đã bỏ phần "đoạn 3".</param>
    /// <param name="told">Phần của đoạn được phép kể: các câu đã nghe, hoặc cả đoạn khi bé đã qua đoạn đó.</param>
    private static SectionAnswer AnswerSection(
        string detail, StoryScene scene, int page, bool mayUsePrepared, IReadOnlyList<GroundedSentenceInput> told, TopicContext context)
    {
        var parts = StorytellingChildQuestion.Parts(detail);
        var items = new List<StorytellingPackageItemState>();
        var texts = new List<string>();
        bool leavesOut = false, complete = true;
        foreach (var part in parts)
        {
            if (StorytellingTopicMatcher.AsksWhoIsThere(part) && WhoIsIn(told, context) is { Count: > 0 } names)
            {
                complete = false;
                texts.Add($"Đoạn {(page > 0 ? page : "này")} có {JoinNames(names)}.");
                continue;
            }

            var focus = StorytellingAnswerFocus.Of(part);
            var isSummary = focus.Contains(StorytellingAnswerFocus.Summary) || focus.Count == 0 && (parts.Count == 1 || !HasMoreThanASummary(part));
            var prepared = !mayUsePrepared ? null
                : StorytellingSectionAspects.Find(context.Package.Items, scene.Id, part)
                  ?? (isSummary ? context.Package.Items.FirstOrDefault(item => item.SceneId == scene.Id && item.PartKey == StorytellingAudioCatalog.Recap
                      && !string.IsNullOrWhiteSpace(item.AudioStoragePath)) : null);
            if (prepared is not null)
            {
                if (!items.Contains(prepared)) { items.Add(prepared); texts.Add(prepared.Text.Trim()); }
                continue;
            }

            complete = false;
            var own = !focus.Contains(StorytellingAnswerFocus.Reason)
                      && (focus.Contains(StorytellingAnswerFocus.Action) || focus.Contains(StorytellingAnswerFocus.Emotion))
                ? StorytellingSectionAspects.OwnSentences(part, [.. told.Select(sentence => sentence.Text)], MaxOwnDeeds) : [];
            if (own.Count == 0) leavesOut = true;
            else texts.AddRange(own.Where(text => !texts.Contains(text)));
        }

        return new SectionAnswer(items, texts, leavesOut, complete && items.Count > 0);
    }

    /// <summary>Nhân vật đã duyệt của truyện có tên trong phần được phép kể của đoạn.</summary>
    private static List<string> WhoIsIn(IReadOnlyList<GroundedSentenceInput> told, TopicContext context)
    {
        var text = StorytellingIntentResolver.NormalizeText(string.Join(' ', told.Select(sentence => sentence.Text)));
        return context.Package.Items
            .Where(item => StorytellingAudioCatalog.IsCharacterPart(item.PartKey) && item.MatchPhrases is { Count: > 0 })
            .OrderBy(item => item.SceneIndex).Select(item => item.MatchPhrases![0].Trim())
            .Where(name => name.Length > 0 && ContainsNormalizedTerm(text, name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxListedCharacters).ToList();
    }

    /// <summary>Một câu nguyên văn cho mỗi đoạn: câu AI đã chọn, không có thì câu đầu tiên nói về một nhân vật.</summary>
    private static string? OwnSentenceOf(int sceneIndex, IReadOnlyList<GroundedSentenceInput> told, IReadOnlyList<string>? chosenIds)
    {
        var sentences = told.Where(sentence => sentence.SceneIndex == sceneIndex
            && sentence.Text.Count(letter => letter == '“') == sentence.Text.Count(letter => letter == '”')).ToList();
        return (sentences.FirstOrDefault(sentence => chosenIds?.Contains(sentence.SentenceId, StringComparer.OrdinalIgnoreCase) == true)
            ?? sentences.FirstOrDefault(sentence => StorytellingGroundedAnswerVerifier.NamesInside(sentence.Text).Any())
            ?? sentences.FirstOrDefault())?.Text.Trim();
    }

    /// <summary>Null khi không ý nào trả lời được.</summary>
    private async Task<StorytellingInteractResponseDto?> SpeakSectionAnswerAsync(SectionAnswer answer, TopicContext context, CancellationToken ct)
    {
        const string intent = StorytellingIntents.SectionContent;
        if (answer.Texts.Count == 0) return null;
        // Bé hỏi thêm một đoạn chưa nghe tới, hoặc một ý chưa trả lời được: phải nói rõ, không bỏ qua trong im lặng.
        var leavesOut = answer.LeavesOut || context.Trace.LeftOutSection;
        if (answer.Texts.Count == 1 && answer.Items is [var only])
        {
            var prepared = ApprovedResponse(context.TurnId, intent, context.Resume, await SignItemAsync(only, ct));
            return leavesOut ? await AppendSpokenAsync(prepared, StorytellingFixedReplies.LeftOutText, ct) : prepared;
        }

        var text = string.Join(' ', leavesOut ? answer.Texts.Append(StorytellingFixedReplies.LeftOutText) : answer.Texts);
        return await SpeakInfoAsync(intent, text, context, ct);
    }

    /// <summary>
    /// Đoạn vừa được hỏi, để "đoạn đó" ở câu sau chỉ đúng đoạn ấy. Chỉ nhớ số trang, không nhớ lời bé.
    /// </summary>
    private void RememberSection(TopicContext context, int page)
    {
        if (page > 0) _sessionMemory.SetSection(context.Session.Id, context.Package.StoryVersionId, context.Package.PackageRevision, page);
    }

    /// <summary>"Bạn ấy làm gì ở đoạn 2" ngay sau khi hỏi về Thỏ Trắng: thay bằng tên, vì câu hỏi về một đoạn không gửi kèm các lượt trước.</summary>
    private string? PersonMeant(string question, ReadingSession session, StorytellingPackageState package)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(question);
        if (!StorytellingChildQuestion.PointsBack(normalized)
            || _sessionMemory.GetFocus(session.Id, package.StoryVersionId, package.PackageRevision)?.Name is not { } name) return null;
        // "Bác ấy" không thể là Bướm Xanh: để AI tự hiểu theo truyện.
        return StorytellingChildQuestion.HasPronoun(normalized)
            && StorytellingChildQuestion.WithFittingName(normalized, StorytellingIntentResolver.NormalizeText(name)) == normalized ? null : name;
    }

    private string WithPersonMeant(string question, ReadingSession session, StorytellingPackageState package)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(question);
        return StorytellingChildQuestion.HasPronoun(normalized)
            && _sessionMemory.GetFocus(session.Id, package.StoryVersionId, package.PackageRevision)?.Name is { } name
            ? StorytellingChildQuestion.WithFittingName(normalized, StorytellingIntentResolver.NormalizeText(name)) : question;
    }
}
