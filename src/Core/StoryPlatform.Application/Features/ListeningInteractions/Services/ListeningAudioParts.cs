using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <param name="Required">
/// False: vẫn tạo audio nhưng thiếu thì không ẩn tương tác, không chặn readiness (truyện cũ tạo trước khi có phần này).
/// </param>
public sealed record ListeningAudioPart(int? OptionId, string PartKey, string Text, bool Required = true);

/// <summary>Các câu cần đọc của tương tác; bỏ qua trường rỗng và option đã xoá.</summary>
public static class ListeningAudioParts
{
    public const string Prompt = "prompt", Wait = "wait", Match = "match", NoMatch = "noMatch",
        Hint = "hint", Text = "text", Feedback = "feedback", Instruction = "instruction";
    public const string Name = "name", Sound = "sound", RetryLook = "retryLook", RetryArrow = "retryArrow", Unclear = "unclear";
    public const string RetryLookClose = "retryLookClose", RetryHear = "retryHear", RetryTry = "retryTry", Sentence = "sentence",
        TruthYes = "truthYes", TruthNo = "truthNo", Explanation = "explanation", Chain = "chain";
    public const string Thanks = "thanks", Positive = "positive", Limitation = "limitation", TooLong = "tooLong";
    public static string RelationKey(int edgeIndex) => $"relation:{edgeIndex}";
    public static string TrackEventKey(int row, int position) => $"track:{row}:{position}";

    /// <summary>
    /// Phần âm thanh cần mốc thời gian từng chữ: câu bé nhìn chữ đi theo giọng đọc ở mức tương tác, và từng lượt thoại
    /// của Đọc luân phiên (mức option).
    /// </summary>
    public static bool NeedsWordTimings(ListeningInteractionType type, int? optionId, string? partKey) =>
        partKey is not null && (optionId is null
            ? HighlightKeys.Contains(partKey) || partKey.StartsWith(Sentence + ":", StringComparison.Ordinal)
            : partKey == Text && OptionTextHighlightTypes.Contains(type) ||
                type == ListeningInteractionType.ConsequenceChain && partKey == Feedback) ||
            type == ListeningInteractionType.ParallelTracks && partKey?.StartsWith("track:", StringComparison.Ordinal) == true;

    /// <summary>Loại có đáp án/thẻ là câu chữ mà app tô theo giọng đọc (trả qua ReadingInteractionOptionDto, ReadingLineDto hoặc ReadingFactDto).</summary>
    private static readonly HashSet<ListeningInteractionType> OptionTextHighlightTypes =
    [
        ListeningInteractionType.AlternateReading, ListeningInteractionType.LogicPuzzle,
        ListeningInteractionType.Checkpoint, ListeningInteractionType.PicturePrediction, ListeningInteractionType.EventOrdering,
        ListeningInteractionType.InferenceQuestion, ListeningInteractionType.SceneTitle, ListeningInteractionType.ThoughtBubble,
        ListeningInteractionType.CharacterTrial, ListeningInteractionType.FindWrongDetail, ListeningInteractionType.StoryEditor,
        ListeningInteractionType.WhatIf, ListeningInteractionType.CompareTable, ListeningInteractionType.ProblemPlan,
        ListeningInteractionType.ConsequenceChain, ListeningInteractionType.ParallelTracks
    ];

    public static string SentenceKey(int orderIndex) => orderIndex == 0 ? Sentence : $"sentence:{orderIndex + 1}";

    /// <summary>Phần âm thanh mà bé nhìn chữ đi theo giọng đọc nên cần mốc thời gian từng chữ.</summary>
    public static IReadOnlyList<string> HighlightKeys { get; } = [Text, Name, Prompt, Sentence];

    public static string FixedLine(string partKey) => partKey switch
    {
        RetryLook => "Bé nhìn lại tranh nhé.",
        RetryArrow => "Đi theo mũi tên nhé.",
        Unclear => "Mình nghe chưa rõ, mình đọc lại nhé.",
        RetryLookClose => "Em hãy nhìn kĩ lại nhé.",
        RetryHear => "Nghe lạ quá, mình thử lại nhé.",
        RetryTry => "Bé thử lại nhé.",
        TooLong => "Đoạn còn dài quá, mình bỏ bớt một câu nữa nhé.",
        TruthYes => "Đúng rồi, truyện kể như vậy đó.",
        TruthNo => "Truyện không kể như vậy đâu, mình cùng xem lại nhé.",
        _ => throw new ArgumentOutOfRangeException(nameof(partKey))
    };

    /// <summary>
    /// Câu hướng dẫn cố định cho loại không có câu hỏi (Prompt), để bé chưa biết chữ nghe được phải làm gì.
    /// Câu do hệ thống viết sẵn, không do AI sinh. Null với loại đã có Prompt hoặc không hiện cho trẻ.
    /// </summary>
    public static string? InstructionFor(ListeningInteraction interaction) => interaction.Type switch
    {
        // Không nêu tên đầy đủ: chữ cần chọn chính là chữ khuyết trong tên, nói tên ra là lộ đáp án.
        ListeningInteractionType.CharacterLetter => "Em hãy nhìn tranh rồi chọn chữ còn thiếu trong tên bạn nhé!",
        ListeningInteractionType.WhoSaidIt => "Em hãy nghe rồi chạm vào bạn đã nói câu này nhé!",
        ListeningInteractionType.RolePlay => string.IsNullOrWhiteSpace(interaction.CharacterName)
            ? "Em hãy nghe mẫu rồi nói theo câu này nhé!"
            : $"Em hãy đóng vai {interaction.CharacterName.Trim()}, nghe mẫu rồi nói theo câu này nhé!",
        ListeningInteractionType.FillBlank => "Em hãy nghe câu rồi điền chữ còn thiếu vào chỗ trống nhé!",
        ListeningInteractionType.EventOrdering => "Em hãy chạm vào các thẻ theo đúng thứ tự chuyện xảy ra trong truyện nhé!",
        ListeningInteractionType.PictureSearch => "Em hãy nghe rồi chạm vào đồ vật trong tranh nhé!",
        ListeningInteractionType.TrueFalse => "Em hãy nghe câu rồi chạm dấu đúng hoặc dấu sai nhé!",
        ListeningInteractionType.FollowAction => "Em hãy kéo đồ vật đến đúng chỗ giúp bạn nhé!",
        ListeningInteractionType.SentenceBuilder => "Em hãy kéo các thẻ chữ thành câu rồi đọc to câu đó nhé!",
        ListeningInteractionType.AlternateReading => "Em hãy chọn một bạn rồi cùng đọc lời của bạn ấy nhé!",
        ListeningInteractionType.InferenceQuestion => "Em hãy nghe đoạn truyện rồi chọn câu trả lời phù hợp nhé!",
        ListeningInteractionType.CauseEffect => "Em hãy kéo nối chuyện đã xảy ra với lí do của nó nhé!",
        ListeningInteractionType.SceneTitle => "Em hãy chọn tiêu đề hợp nhất với cảnh vừa nghe nhé!",
        ListeningInteractionType.ThoughtBubble => "Em hãy chạm vào suy nghĩ hợp nhất với bạn trong tranh nhé!",
        ListeningInteractionType.CharacterTrial => "Em hãy nghe tình huống rồi chọn nhận định và lý do của mình nhé!",
        ListeningInteractionType.FindWrongDetail => "Em hãy tìm câu có chi tiết lạ rồi chọn chi tiết trong truyện nhé!",
        ListeningInteractionType.RelationshipMap => "Em hãy đặt thẻ quan hệ vào các đường nối giữa nhân vật nhé!",
        ListeningInteractionType.StoryEditor => "Em hãy chạm để bỏ những câu chưa cần, giữ lại ba câu quan trọng nhất nhé!",
        ListeningInteractionType.WhatIf => "Em hãy chọn điều có thể xảy ra hoặc chia sẻ ý riêng nhé!",
        ListeningInteractionType.LogicPuzzle => "Em hãy nghe các dữ kiện rồi chọn câu trả lời phù hợp nhé!",
        ListeningInteractionType.CompareTable => "Em hãy chạm thẻ rồi chạm cột, hoặc kéo thẻ vào cột phù hợp nhé!",
        ListeningInteractionType.ProblemPlan => "Em hãy chọn các bước rồi xếp thành kế hoạch giúp bạn nhé!",
        ListeningInteractionType.ConsequenceChain => "Em hãy xếp ba thẻ để kể lại chuyện gì dẫn đến chuyện gì nhé!",
        ListeningInteractionType.ParallelTracks => "Em hãy đặt thẻ vào từng hành trình và điểm gặp nhau nhé!",
        _ => null
    };

    public static IReadOnlyList<ListeningAudioPart> For(
        ListeningInteraction interaction, IReadOnlyList<ListeningInteractionOption> options)
    {
        var parts = new List<ListeningAudioPart>();
        void Add(int? optionId, string key, string? value, bool required = true)
        {
            if (!string.IsNullOrWhiteSpace(value)) parts.Add(new ListeningAudioPart(optionId, key, value, required));
        }

        Add(null, Instruction, InstructionFor(interaction), required: ListeningAgeSets.HasOwnSet(interaction.TargetAge));
        switch (interaction.Type)
        {
            case ListeningInteractionType.LogicPuzzle:
            case ListeningInteractionType.CompareTable:
            case ListeningInteractionType.ProblemPlan:
            case ListeningInteractionType.ConsequenceChain:
            case ListeningInteractionType.ParallelTracks:
                Add(null, Prompt, interaction.Prompt);
                if (interaction.Type == ListeningInteractionType.ConsequenceChain) Add(null, Text, interaction.SourceQuote);
                if (interaction.Type == ListeningInteractionType.LogicPuzzle) Add(null, Explanation, interaction.Explanation);
                if (interaction.Type == ListeningInteractionType.ParallelTracks && ParallelTracksDefinition.TryParse(interaction.LayoutJson) is { } tracks &&
                    tracks.IsValid(options.Count(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted && x.Role == ListeningOptionRole.Node),
                        options.Count(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted && x.Role == ListeningOptionRole.Card)))
                {
                    Add(null, Explanation, tracks.CrossExplanation);
                    foreach (var (track, row) in tracks.Tracks.Select((track, index) => (track, index + 1)))
                        foreach (var entry in track.Events.Where(entry => entry.CardIndex is null))
                            Add(null, TrackEventKey(row, entry.Position), entry.SourceQuote);
                }
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                Add(null, RetryTry, FixedLine(RetryTry));
                break;
            case ListeningInteractionType.ReadAloud:
                Add(null, Text, interaction.SourceQuote);
                Add(null, Match, interaction.MatchFeedback);
                break;
            case ListeningInteractionType.Checkpoint:
                Add(null, Prompt, interaction.Prompt);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                if (interaction.Kind == CheckpointKind.Literal) Add(null, RetryLook, FixedLine(RetryLook));
                break;
            case ListeningInteractionType.RolePlay:
                if (interaction.TargetAge == 6) Add(null, Text, interaction.SourceQuote);
                Add(null, Match, interaction.MatchFeedback);
                if (interaction.TargetAge == 6) Add(null, Unclear, FixedLine(Unclear));
                break;
            case ListeningInteractionType.CharacterLetter:
                Add(null, Name, interaction.CharacterName);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, RetryArrow, FixedLine(RetryArrow));
                Add(null, Unclear, FixedLine(Unclear));
                foreach (var option in options.Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted).OrderBy(x => x.SortOrder))
                    Add(option.Id, Sound, VietnameseLetterUnits.SoundOf(option.Text.Trim()));
                return parts;
            case ListeningInteractionType.WhoSaidIt:
                Add(null, Text, interaction.SourceQuote);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                break;
            case ListeningInteractionType.FillBlank:
                // Đọc nguyên câu ngắn (câu trích ≤ 15 từ) để bé nghe lại câu rồi điền, không phải nghe lại cả đoạn.
                Add(null, Text, interaction.SourceQuote);
                Add(null, Hint, interaction.Hint);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                break;
            case ListeningInteractionType.EventOrdering:
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                break;
            case ListeningInteractionType.PicturePrediction:
                Add(null, Prompt, interaction.Prompt);
                Add(null, Wait, interaction.WaitFeedback);
                break;
            case ListeningInteractionType.PictureSearch:
                Add(null, Prompt, interaction.Prompt);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                Add(null, RetryLookClose, FixedLine(RetryLookClose));
                break;
            case ListeningInteractionType.TrueFalse:
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                Add(null, RetryTry, FixedLine(RetryTry));
                // Sai lần 2 thì nói đáp án của câu: câu này đúng hay không với truyện.
                Add(null, TruthYes, FixedLine(TruthYes));
                Add(null, TruthNo, FixedLine(TruthNo));
                break;
            case ListeningInteractionType.FollowAction:
                Add(null, Prompt, interaction.Prompt);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                Add(null, RetryTry, FixedLine(RetryTry));
                break;
            case ListeningInteractionType.SentenceBuilder:
                Add(null, Match, interaction.MatchFeedback);
                Add(null, NoMatch, interaction.NoMatchFeedback);
                Add(null, RetryHear, FixedLine(RetryHear));
                var orders = SentenceOrders.Parse(interaction.AcceptedOrdersJson);
                var cards = options.Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted)
                    .Where(x => x.CorrectOrder.HasValue)
                    .GroupBy(x => x.CorrectOrder!.Value)
                    .ToDictionary(x => x.Key, x => x.First().Text.Trim());
                if (orders is not null)
                    for (var i = 0; i < orders.Count; i++)
                    {
                        var sentence = i == 0 ? interaction.SourceQuote :
                            string.Join(' ', orders[i].Select(position => cards.GetValueOrDefault(position)).Where(x => x is not null));
                        Add(null, SentenceKey(i), sentence);
                    }
                break;
            case ListeningInteractionType.AlternateReading:
                Add(null, Match, interaction.MatchFeedback);
                Add(null, Unclear, FixedLine(Unclear));
                break;
            case ListeningInteractionType.InferenceQuestion:
                Add(null, Text, interaction.SourceQuote);
                Add(null, Prompt, interaction.Prompt);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, Explanation, interaction.Explanation);
                Add(null, RetryLookClose, FixedLine(RetryLookClose));
                break;
            case ListeningInteractionType.CauseEffect:
                Add(null, Match, interaction.MatchFeedback);
                Add(null, RetryTry, FixedLine(RetryTry));
                var pairCards = options.Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted).ToList();
                foreach (var effect in pairCards.Where(x => x.Role == ListeningOptionRole.Item).OrderBy(x => x.SortOrder))
                {
                    var cause = pairCards.FirstOrDefault(x => CausePairs.Matches(effect, x));
                    if (cause is not null) Add(effect.Id, Chain, CausePairs.Sentence(cause.Text, effect.Text));
                }
                break;
            case ListeningInteractionType.SceneTitle:
                Add(null, Prompt, interaction.Prompt);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, Explanation, interaction.Explanation);
                Add(null, RetryLookClose, FixedLine(RetryLookClose));
                break;
            case ListeningInteractionType.ThoughtBubble:
                Add(null, Prompt, interaction.Prompt);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, RetryLook, FixedLine(RetryLook));
                break;
            case ListeningInteractionType.CharacterTrial:
                Add(null, Text, interaction.Prompt);
                Add(null, Thanks, "Cảm ơn con đã chia sẻ! Mỗi quyết định đều có mặt tốt và mặt cần cân nhắc.");
                break;
            case ListeningInteractionType.FindWrongDetail:
                Add(null, Text, interaction.Prompt);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, Explanation, interaction.Explanation);
                Add(null, RetryLookClose, FixedLine(RetryLookClose));
                break;
            case ListeningInteractionType.RelationshipMap:
                Add(null, Match, interaction.MatchFeedback);
                Add(null, RetryTry, FixedLine(RetryTry));
                var relationMap = RelationMap.TryParse(interaction.RelationsJson);
                if (relationMap is not null)
                    for (var i = 0; i < relationMap.Edges.Count; i++)
                        Add(null, RelationKey(i), relationMap.Edges[i].Explanation);
                break;
            case ListeningInteractionType.StoryEditor:
                Add(null, Text, interaction.SourceQuote);
                Add(null, Match, interaction.MatchFeedback);
                Add(null, RetryHear, FixedLine(RetryHear));
                // Giữ quá ba câu: câu nhắc riêng. Không bắt buộc để truyện tạo media trước khi có phần này không bị ẩn tương tác.
                Add(null, TooLong, FixedLine(TooLong), required: false);
                break;
            case ListeningInteractionType.WhatIf:
                Add(null, Text, interaction.Prompt);
                Add(null, Thanks, "Cảm ơn con đã nghĩ ra điều này! Mình cùng nghe tiếp nhé.");
                break;
        }
        // RolePlay dùng audio segment; đáp án chấp nhận của FillBlank không đọc riêng; ReadAloud không có option.
        if (interaction.Type is ListeningInteractionType.RolePlay or ListeningInteractionType.FillBlank or ListeningInteractionType.ReadAloud) return parts;

        var readsFeedback = interaction.Type is ListeningInteractionType.Checkpoint or ListeningInteractionType.PicturePrediction or
            ListeningInteractionType.SceneTitle or ListeningInteractionType.WhatIf or ListeningInteractionType.StoryEditor or
            ListeningInteractionType.CompareTable or ListeningInteractionType.ConsequenceChain or ListeningInteractionType.ParallelTracks;
        foreach (var option in options.Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted)
                     .OrderBy(x => x.SortOrder))
        {
            if (option.Role == ListeningOptionRole.Clue) continue;   // manh mối chỉ để tô sáng đoạn, không đọc riêng
            if (option.Role == ListeningOptionRole.Result) continue; // ảnh kết quả của Làm theo lời chỉ để hiện, không đọc riêng
            Add(option.Id, Text, option.Text);
            if (readsFeedback && (interaction.Type != ListeningInteractionType.StoryEditor || option.IsMatch))
                Add(option.Id, Feedback, option.Feedback);
            if (interaction.Type is ListeningInteractionType.CharacterTrial or ListeningInteractionType.ProblemPlan)
            {
                Add(option.Id, Positive, option.Feedback);
                Add(option.Id, Limitation, option.Counterpoint);
            }
        }
        return parts;
    }
}
