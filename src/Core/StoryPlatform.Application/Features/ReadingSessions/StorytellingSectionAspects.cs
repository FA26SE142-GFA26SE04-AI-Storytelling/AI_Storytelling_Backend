using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// "Hoạt động ở đoạn 3 là gì", "bài học đoạn 2": chọn câu đã duyệt của đúng đoạn nói về điều bé hỏi. Null khi bé chỉ hỏi nội dung
/// chung, hoặc đoạn không có câu nào về điều đó; nơi gọi khi ấy đọc tóm tắt.
/// </summary>
public static class StorytellingSectionAspects
{
    private static readonly string[] LessonWords = ["bài học", "ý nghĩa", "thông điệp", "học được gì", "học được điều gì", "truyện dạy", "chuyện dạy"];
    private static readonly string[] EarlierWords = ["lúc nãy", "hồi nãy", "khi nãy", "vừa nãy", "lúc trước", "đoạn trước", "trang trước"];
    private static readonly string[] BadFeelings = ["buồn", "sợ", "lo", "giận"];
    private static readonly string[] BadFeelingAnswers =
        ["buồn", "sợ", "hoảng", "lo", "lo lắng", "giận", "tủi thân", "tủi", "xấu hổ", "hụt hẫng", "cô đơn", "khóc", "nước mắt", "run", "âu lo", "ngập ngừng"];
    private static readonly string[] GoodFeelingAnswers =
        ["vui", "vui mừng", "vui vẻ", "sung sướng", "hạnh phúc", "hân hoan", "mừng", "tự hào", "háo hức", "biết ơn", "cười"];
    private static readonly string[] GroupWords = ["nhân vật", "các bạn", "hai bạn", "mọi người"];

    /// <summary>Chữ bé dùng để hỏi, và chữ cho biết một câu hỏi đã duyệt cùng hỏi điều đó.</summary>
    private static readonly (string[] Asked, string[] Approved)[] QuestionAspects =
    [
        (["hoạt động", "hành động", "việc làm", "làm gì", "làm những gì"], ["làm gì", "làm những gì", "hành động"]),
        (["cảm xúc", "tâm trạng", "cảm giác", "buồn không", "vui không", "sợ không", "lo không", "lo lắng không", "giận không",
            "cảm thấy thế nào", "cảm thấy ra sao", "cảm thấy sao", "thấy thế nào", "thấy ra sao"], ["cảm thấy", "cảm xúc", "tâm trạng"])
    ];

    /// <summary>Chữ không chỉ ra nhân vật nào.</summary>
    private static readonly IReadOnlySet<string> Unspecific = new HashSet<string>(StringComparer.Ordinal)
        { "các", "những", "nhân", "vật", "chính", "muốn", "diễn", "ra", "tale", "ơi", "tại", "cái", "điều", "hai", "lúc", "nãy", "hồi", "vừa", "trước", "mọi" };

    public static bool AsksAboutEarlier(string question) => ContainsAny(question, EarlierWords);

    /// <summary>
    /// Câu không nêu đoạn chỉ được trả lời theo điều hỏi khi có nói tới nhân vật ("mình làm gì bây giờ" là bé nói về mình), hoặc
    /// hỏi bài học mà gói không có thẻ bài học riêng của cả truyện.
    /// </summary>
    public static bool NamesSomeoneOrLesson(string question, StorytellingPackageState package)
    {
        if (ContainsAny(question, LessonWords))
            return package.Facts?.Any(fact => fact.Category == StorytellingFactCategories.Lesson) != true;
        return ContainsAny(question, GroupWords) || QuestionAspects.Any(aspect => ContainsAny(question, aspect.Asked) && NamesIn(question, aspect.Asked).Count > 0);
    }

    private static List<string> NamesIn(string question, string[] askedWords) =>
        StorytellingResponseBankMatcher.ContentTokens(
                askedWords.Aggregate(question, (text, word) => text.Replace(word, " ", StringComparison.Ordinal)))
            .Where(token => !Unspecific.Contains(token)).ToList();

    /// <param name="question">Câu đã qua <c>StorytellingIntentResolver.NormalizeText</c>.</param>
    public static StorytellingPackageItemState? Find(
        IReadOnlyList<StorytellingPackageItemState> items, int sceneId, string? question)
    {
        var asked = StorytellingTopicMatcher.WithoutSection(question ?? string.Empty);
        var ofScene = items.Where(item => item.SceneId == sceneId && !string.IsNullOrWhiteSpace(item.AudioStoragePath)).ToList();
        // Câu "giải thích" của đoạn là câu rút ra điều hay từ đoạn đó.
        if (ContainsAny(asked, LessonWords))
            return ofScene.FirstOrDefault(item => item.PartKey == StorytellingAudioCatalog.Explain
                // Gói cũ có câu "giải thích" chỉ chép lại đoạn truyện: không phải bài học.
                && !item.Text.StartsWith(StorytellingAudioCatalog.CopiedExplainPrefix, StringComparison.Ordinal));

        var characters = StorytellingItemLabels.NamesOf(items);
        foreach (var (askedWords, approvedWords) in QuestionAspects)
        {
            if (!ContainsAny(asked, askedWords)) continue;
            var names = NamesIn(asked, askedWords);
            return ofScene
                .Where(item => StorytellingAudioCatalog.IsQuestionPart(item.PartKey) && item.MatchPhrases is { Count: > 0 }
                               && TellsThatFeeling(asked, item.Text) && StorytellingItemLabels.Fits(asked, item, characters))
                .Select(item => (Item: item, Score: item.MatchPhrases!.Count(phrase => AsksAbout(phrase, approvedWords, names)
                    && !StorytellingQuestionKinds.AsksAnotherDeed(asked, StorytellingIntentResolver.NormalizeText(phrase)) && AsksWhy(phrase) == AsksWhy(asked))))
                .Where(candidate => candidate.Score > 0)
                .OrderByDescending(candidate => candidate.Score)
                .Select(candidate => candidate.Item).FirstOrDefault();
        }

        return null;
    }

    /// <summary>
    /// Câu của chính truyện nói việc làm hoặc cảm xúc được hỏi, theo thứ tự truyện. Có nêu nhân vật thì câu phải nhắc nhân vật đó;
    /// không câu nào hợp thì rỗng, không lấy câu khác thay vào.
    /// </summary>
    public static IReadOnlyList<string> OwnSentences(string part, IReadOnlyList<string> sentences, int most)
    {
        if (QuestionAspects.FirstOrDefault(aspect => ContainsAny(part, aspect.Asked)) is not { Asked: { } askedWords } asked) return [];
        var who = NamesIn(part, askedWords);
        var asksDeed = askedWords == QuestionAspects[0].Asked;
        var characters = sentences.SelectMany(StorytellingGroundedAnswerVerifier.NamesInside).ToHashSet(StringComparer.Ordinal);
        // Lời thoại bị cắt giữa ngoặc kép thì đọc lên cụt.
        var whole = sentences.Where(text => text.Count(letter => letter == '“') == text.Count(letter => letter == '”'))
            .Select((text, at) => (Text: text.Trim(), Plain: StorytellingIntentResolver.NormalizeText(text), At: at)).ToList();
        var about = whole.Where(sentence => who.All(name => StorytellingIntentResolver.ContainsPhrase(sentence.Plain, name))).ToList();
        // "Chú cún nhỏ" là Cún Bông Vàng khi trong đoạn không có ai khác cũng tên Cún.
        if (about.Count == 0 && who.Count > 0 && !characters.Any(name => name.Equals(who[0], StringComparison.OrdinalIgnoreCase)))
            about = whole.Where(sentence => ShortTitles.Any(title => StorytellingIntentResolver.ContainsPhrase(sentence.Plain, $"{title} {who[0]}"))).ToList();
        return [.. about
            // Nhân vật được hỏi phải là người làm, tức đứng gần đầu câu: "Thỏ Trắng cười với Nhím Nâu" không nói về Nhím Nâu.
            .Where(sentence => who.Count == 0
                || sentence.Plain[..Math.Max(0, sentence.Plain.IndexOf(who[0], StringComparison.Ordinal))].Count(letter => letter == ' ') <= MaxWordsBeforeTheDoer)
            .Where(sentence => asksDeed ? who.Count > 0 || sentence.Text.Split(' ', ',', '.').Any(characters.Contains)
                : ContainsAny(sentence.Plain, [.. BadFeelingAnswers, .. GoodFeelingAnswers]) && TellsThatFeeling(part, sentence.Text))
            .OrderBy(sentence => StartsWithAHeading(sentence.Text)).Take(most).OrderBy(sentence => sentence.At)
            .Select(sentence => sentence.Text)];
    }

    private static readonly string[] ShortTitles = ["chú", "bạn", "cô", "bác", "bé", "cậu", "chị", "anh", "em"];
    private const int HeadingWords = 5;
    private const int MaxWordsBeforeTheDoer = 4;

    /// <summary>Tên cảnh viết liền vào câu đầu ("Gặp Bạn Thỏ Trắng Nhím Nâu gặp…"): chỉ dùng khi không còn câu nào khác.</summary>
    private static bool StartsWithAHeading(string sentence) =>
        sentence.Split(' ').TakeWhile(word => word.Length > 0 && char.IsUpper(word[0])).Count() >= HeadingWords;

    /// <summary>"Có buồn không" chỉ được trả lời bằng câu nói tới nỗi buồn, lo, sợ; câu "vững vàng hơn" không trả lời điều bé hỏi.</summary>
    private static bool TellsThatFeeling(string asked, string answer)
    {
        if (!asked.EndsWith(" không", StringComparison.Ordinal)) return true;
        var told = StorytellingIntentResolver.NormalizeText(answer);
        if (BadFeelings.Any(feeling => ContainsAny(asked, [feeling]))) return ContainsAny(told, BadFeelingAnswers);
        return !ContainsAny(asked, ["vui"]) || ContainsAny(told, GoodFeelingAnswers);
    }

    /// <summary>
    /// Có nêu nhân vật thì nhân vật đó phải là người làm, tức đứng trước chữ hỏi: "Cú Mèo làm gì để giúp Đom Đóm" không trả lời cho
    /// câu hỏi về Đom Đóm.
    /// </summary>
    private static bool AsksAbout(string phrase, string[] approvedWords, List<string> names)
    {
        var normalized = StorytellingIntentResolver.NormalizeText(phrase);
        return approvedWords.Any(word => StorytellingIntentResolver.ContainsPhrase(normalized, word)
            && (names.Count == 0 || names.All(name => StorytellingIntentResolver.ContainsPhrase(
                normalized[..normalized.IndexOf(word, StringComparison.Ordinal)].Trim(), name))));
    }

    /// <summary>"Có buồn không" hỏi cảm xúc; câu đã duyệt "vì sao cảm thấy buồn" trả lời lý do.</summary>
    private static bool AsksWhy(string question) => StorytellingAnswerFocus.Of(question).Contains(StorytellingAnswerFocus.Reason);

    private static bool ContainsAny(string text, string[] phrases) =>
        phrases.Any(phrase => StorytellingIntentResolver.ContainsPhrase(text, phrase));
}
