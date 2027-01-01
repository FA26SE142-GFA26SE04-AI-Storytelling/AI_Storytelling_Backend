using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>
/// Đổi kế hoạch thành request cho AI và đổi response về draft để mapper và rules P1 xử lý.
/// Không kiểm tra gì ở đây: trường thiếu để null, rules sẽ báo lỗi.
/// </summary>
public static class ListeningInteractionAiMapper
{
    public static GenerateListeningInteractionRequest BuildRequest(
        string requestId, ListeningInteractionType type, int count, AgeBand ageBand, string language, string title, string lesson,
        IReadOnlyList<StoryTextBlock> blocks, IReadOnlyCollection<string> dialogueBlockIds, IReadOnlyCollection<int> occupiedAnchorOffsets,
        IReadOnlyList<IReadOnlyList<string>> allowedBlockIds, IReadOnlyList<string> vocabularyTerms,
        IReadOnlyList<ListeningValidationError> previousErrors, int? targetAge = null, CheckpointKind? kind = null) => new()
    {
        RequestId = requestId,
        TargetAge = targetAge,
        CheckpointKind = kind?.ToString(),
        AllowedLetters = type == ListeningInteractionType.CharacterLetter ? VietnameseLetterUnits.BaseLetters.ToArray() : [],
        InteractionType = type.ToString(),
        Count = count,
        AgeBand = ageBand.ToString(),
        Language = language,
        Story = new ListeningStoryInfoDto { Title = title, Lesson = lesson },
        Blocks = blocks.Select(b => new ListeningBlockDto(b.BlockId, b.Text.TrimEnd())).ToArray(),
        LastBlockId = blocks.Count == 0 ? string.Empty : blocks[^1].BlockId,
        OccupiedBlockIds = blocks.Where(b => occupiedAnchorOffsets.Contains(b.EndOffset)).Select(b => b.BlockId).ToArray(),
        // Từ vựng gợi ý chọn câu cho FillBlank và ReadAloud, đoạn có thoại cho RolePlay.
        VocabularyTerms = type is ListeningInteractionType.FillBlank or ListeningInteractionType.ReadAloud ? vocabularyTerms.ToArray() : [],
        DialogueBlockIds = type is ListeningInteractionType.RolePlay or ListeningInteractionType.WhoSaidIt or ListeningInteractionType.AlternateReading ? dialogueBlockIds.ToArray() : [],
        AllowedBlockIds = allowedBlockIds,
        AllowedSentences = type switch
        {
            ListeningInteractionType.SentenceBuilder => SentenceCandidates(blocks, allowedBlockIds),
            ListeningInteractionType.InferenceQuestion => PassageCandidates(blocks, allowedBlockIds),
            _ => []
        },
        PreviousErrors = previousErrors.Select(e => new ListeningPreviousErrorDto(e.Code, e.ItemIndex, e.Field)).ToArray()
    };

    /// <summary>
    /// Câu ghép thẻ hợp lệ: nguyên văn, 3–8 chữ, không thoại, nằm từ đầu truyện tới hết vùng neo (bé đã nghe trước điểm dừng).
    /// AI chỉ được chọn trong danh sách này nên không phải tự cắt câu dài cho vừa giới hạn.
    /// Truyện toàn câu dài thì lấy vế mở đầu đủ ngắn của câu ("Thỏ Bông bỗng đứng lại" rồi…); vẫn không có thì danh sách rỗng.
    /// </summary>
    internal static IReadOnlyList<ListeningSentenceDto> SentenceCandidates(
        IReadOnlyList<StoryTextBlock> blocks, IReadOnlyList<IReadOnlyList<string>> allowedBlockIds)
    {
        var zone = allowedBlockIds.SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
        var lastIndex = -1;
        for (var i = 0; i < blocks.Count; i++)
            if (zone.Contains(blocks[i].BlockId)) lastIndex = i;
        var narration = blocks.Take(lastIndex + 1)
            .SelectMany(block => SentenceSplitter.Split(block.Text).Select(sentence => new ListeningSentenceDto(block.BlockId, sentence)))
            .Where(x => x.Text.IndexOfAny(['"', '“', '”']) < 0).ToArray();
        var whole = narration.Where(FitsCards).ToArray();
        return whole.Length > 0 ? whole
            : narration.Select(x => x with { Text = OpeningClause.Match(x.Text).Value }).Where(FitsCards).ToArray();
    }

    /// <summary>
    /// Đoạn trích hợp lệ cho câu hỏi suy luận, lấy trong vùng neo của từng mục; vùng không có đoạn nào vừa thì lấy ở các đoạn đã nghe trước đó.
    /// AI hay đếm sai giới hạn 40 chữ nên chỉ chọn trong danh sách này.
    /// </summary>
    private static IReadOnlyList<ListeningSentenceDto> PassageCandidates(
        IReadOnlyList<StoryTextBlock> blocks, IReadOnlyList<IReadOnlyList<string>> allowedBlockIds)
    {
        return allowedBlockIds.SelectMany(zone =>
        {
            var inZone = From(blocks.Where(b => zone.Contains(b.BlockId)));
            return inZone.Length > 0 ? inZone : From(blocks.TakeWhile(b => !zone.Contains(b.BlockId)));
        }).Distinct().ToArray();

        static ListeningSentenceDto[] From(IEnumerable<StoryTextBlock> source) => source
            .SelectMany(b => ListeningInteractionRules.PassagesIn(b.Text).Select(text => new ListeningSentenceDto(b.BlockId, text))).ToArray();
    }

    // AI vẫn chép quá dài: giữ phần dài nhất vừa giới hạn mà còn đủ mọi manh mối; không có thì để nguyên cho luật báo lỗi.
    private static string? FitPassage(string? passage, IReadOnlyList<string> clues)
    {
        if (string.IsNullOrWhiteSpace(passage)) return passage;
        var fitting = ListeningInteractionRules.PassagesIn(passage);
        return fitting.Contains(passage.Trim()) ? passage
            : fitting.Where(text => ClueSpans.Find(text, clues) is not null).MaxBy(ListeningInteractionRules.CountWords) ?? passage;
    }

    private static bool FitsCards(ListeningSentenceDto sentence) =>
        ListeningInteractionRules.CountWords(sentence.Text) is >= 3 and <= ListeningInteractionRules.SentenceMaxWords;

    // Vế mở đầu trọn ý: đứng trước từ nối, không có dấu phẩy và không bắt đầu bằng từ mở vế phụ ("Vì trời mưa" chưa thành câu).
    private static readonly System.Text.RegularExpressions.Regex OpeningClause = new(
        @"^(?!(?:vì|do|bởi|nhờ|khi|sau|trước|nếu|để|dù|tuy|càng|từ|trong|trên)\s)[^,;:]+?(?=\s+(?:rồi|nhưng|để|vì|nên)\s)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Kết quả AI đổi sang draft; lời nói với bé luôn gọi bé là "Bé" dù AI có lỡ viết "Con".</summary>
    public static IReadOnlyList<ListeningInteractionDraft> ToDrafts(GenerateListeningInteractionResponse response, ListeningInteractionType type) =>
        MapDrafts(response, type).Select(ChildVoice).ToArray();

    // "Con" đầu câu hoặc sau dấu phẩy + một từ chỉ hành động/khen dành cho bé ("Con giỏi quá", "Con đã tìm ra") thì đổi thành "Bé".
    // Không đụng "Con vật", "Con thỏ"… vì từ đi sau không nằm trong danh sách.
    private static readonly System.Text.RegularExpressions.Regex LeadingCon = new(
        @"(?<=^|[.!?…,;:]\s+)(?<c>[Cc])on (?<next>\p{L}+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly HashSet<string> ChildWords = new(StringComparer.Ordinal)
    {
        "đã", "rất", "thật", "giỏi", "hay", "đang", "vừa", "sẽ", "biết", "hiểu", "nhận", "nhớ", "tìm", "chọn", "đoán", "nghe", "đọc",
        "suy", "quan", "lắng", "làm", "nối", "ghép", "xếp", "kéo", "thử", "nhìn", "thấy", "cảm", "nói", "trả", "phát", "kể", "tập",
        "chú", "dũng", "thông", "khéo", "tinh", "cẩn", "đúng", "vẫn", "cứ", "hãy", "cùng", "chưa", "không", "có", "cố", "nghĩ", "ngoan", "tuyệt", "khám", "giữ", "xem", "kiên", "vui", "mạnh", "tự", "lắng", "theo", "hỏi", "giúp"
    };

    private static string? AddressChild(string? text) => string.IsNullOrEmpty(text) ? text
        : LeadingCon.Replace(text, match => ChildWords.Contains(match.Groups["next"].Value)
            ? (match.Groups["c"].Value == "C" ? "Bé " : "bé ") + match.Groups["next"].Value : match.Value);

    private static ListeningInteractionDraft ChildVoice(ListeningInteractionDraft draft) => draft with
    {
        Hint = AddressChild(draft.Hint), Explanation = AddressChild(draft.Explanation), MatchFeedback = AddressChild(draft.MatchFeedback),
        NoMatchFeedback = AddressChild(draft.NoMatchFeedback), WaitFeedback = AddressChild(draft.WaitFeedback),
        Options = draft.Options.Select(option => option with { Feedback = AddressChild(option.Feedback), Counterpoint = AddressChild(option.Counterpoint) }).ToArray()
    };

    private static IReadOnlyList<ListeningInteractionDraft> MapDrafts(GenerateListeningInteractionResponse response, ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.Checkpoint => (response.Checkpoints ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type,
            AnchorBlockId = x.AfterBlockId ?? string.Empty,
            Kind = ParseKind(x.Kind),
            Prompt = x.Question,
            SourceQuote = x.SourceQuote,
            Explanation = x.Explanation,
            NoMatchFeedback = x.OtherFeedback,
            Options = (x.Options ?? []).Select(o => new ListeningOptionDraft
            {
                Text = o.Text ?? string.Empty, Feedback = o.Feedback, IsMatch = o.IsMatch,
                ImageDescription = ParseKind(x.Kind) == CheckpointKind.Literal ? o.ImageDescription : null
            }).ToArray()
        }).ToArray(),
        ListeningInteractionType.RolePlay => (response.RolePlays ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type,
            AnchorBlockId = x.AfterBlockId ?? string.Empty,
            CharacterName = x.CharacterName,
            SourceQuote = x.LineQuote,
            MatchFeedback = x.PraiseFeedback
        }).ToArray(),
        ListeningInteractionType.FillBlank => (response.FillBlanks ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type,
            AnchorBlockId = x.AfterBlockId ?? string.Empty,
            SourceQuote = x.SentenceQuote,
            HiddenWord = x.HiddenWord,
            Hint = x.Hint,
            MatchFeedback = x.MatchFeedback,
            NoMatchFeedback = x.SuggestFeedback,
            Options = (x.AcceptedAnswers ?? []).Select(a => new ListeningOptionDraft { Text = a ?? string.Empty }).ToArray()
        }).ToArray(),
        ListeningInteractionType.EventOrdering => (response.EventOrderings ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty,
            MatchFeedback = x.MatchFeedback,
            NoMatchFeedback = x.RetryFeedback,
            Options = (x.Events ?? []).Select(e => new ListeningOptionDraft
            {
                Text = e.Text ?? string.Empty, CorrectOrder = e.Order, BlockId = e.BlockId, SourceQuote = e.SourceQuote
            }).ToArray()
        }).ToArray(),
        ListeningInteractionType.PicturePrediction => (response.PicturePredictions ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type,
            AnchorBlockId = x.AfterBlockId ?? string.Empty,
            RevealBlockId = x.RevealBlockId,
            Prompt = x.Question,
            SourceQuote = x.SourceQuote,
            WaitFeedback = x.WaitFeedback,
            Options = (x.Options ?? []).Select(o => new ListeningOptionDraft
            {
                Text = o.Label ?? string.Empty, ImageDescription = o.ImageDescription, Feedback = o.Feedback, IsMatch = o.IsMatch
            }).ToArray()
        }).ToArray(),
        ListeningInteractionType.ReadAloud => (response.ReadAloudPassages ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type,
            SourceBlockId = x.BlockId,
            SourceQuote = x.PassageQuote,
            MatchFeedback = x.PraiseFeedback
        }).ToArray(),
        ListeningInteractionType.CharacterLetter => (response.CharacterLetters ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, CharacterName = x.CharacterName,
            BlankIndex = x.BlankIndex, MatchFeedback = x.PraiseFeedback,
            Options = (x.Options ?? []).Select(o => new ListeningOptionDraft { Text = o.Text ?? string.Empty, IsMatch = o.IsMatch, ImageDescription = o.IsMatch ? x.ImageDescription : null }).ToArray()
        }).ToArray(),
        ListeningInteractionType.WhoSaidIt => (response.WhoSaidIts ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, SourceQuote = x.SourceQuote ?? x.LineQuote,
            MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            Options = (x.Speakers ?? []).Select(o => new ListeningOptionDraft { Text = o.Name, IsMatch = o.IsMatch, ImageDescription = o.ImageDescription }).ToArray()
        }).ToArray(),
        ListeningInteractionType.PictureSearch => (response.PictureSearches ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, SourceQuote = x.SourceQuote,
            TargetLabel = x.TargetLabel, Prompt = x.Question, MatchFeedback = x.MatchFeedback,
            NoMatchFeedback = x.RetryFeedback
        }).ToArray(),
        ListeningInteractionType.TrueFalse => (response.TrueFalses ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty,
            MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            Options = (x.Statements ?? []).Select(s => new ListeningOptionDraft
            { Text = s.Text, IsMatch = s.IsTrue, ImageDescription = s.EvidenceLabel }).ToArray()
        }).ToArray(),
        ListeningInteractionType.FollowAction => (response.FollowActions ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, CharacterName = x.CharacterName,
            Prompt = x.Question, MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            Options = (x.Items ?? []).Select(s => new ListeningOptionDraft
            { Text = s.Name, IsMatch = s.IsCorrect, ImageDescription = s.ImageDescription, Role = ListeningOptionRole.Item })
                .Concat(x.Target is null ? [] : [new ListeningOptionDraft
                { Text = x.Target.Name, ImageDescription = x.Target.ImageDescription, Role = ListeningOptionRole.Target }])
                .Concat(FollowActionResult(x)).ToArray()
        }).ToArray(),
        ListeningInteractionType.SentenceBuilder => (response.SentenceBuilders ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, SourceQuote = x.SentenceQuote,
            AcceptedOrdersJson = System.Text.Json.JsonSerializer.Serialize(x.AcceptedOrders),
            MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            Options = (x.Cards ?? []).Select((card, index) => new ListeningOptionDraft
            { Text = card, CorrectOrder = index + 1 }).ToArray()
        }).ToArray(),
        ListeningInteractionType.AlternateReading => (response.AlternateReadings ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, MatchFeedback = x.PraiseFeedback,
            Options = (x.Lines ?? []).Select((line, index) => new ListeningOptionDraft
            { Text = line.Text ?? string.Empty, Speaker = line.Speaker, CorrectOrder = index + 1 }).ToArray()
        }).ToArray(),
        ListeningInteractionType.InferenceQuestion => (response.InferenceQuestions ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, Prompt = x.Question,
            SourceQuote = FitPassage(x.Passage, (x.Clues ?? []).Select(c => c ?? string.Empty).ToArray()),
            Explanation = x.Explanation, MatchFeedback = x.MatchFeedback,
            Options = (x.Answers ?? []).Select(a => new ListeningOptionDraft { Text = a.Text ?? string.Empty, IsMatch = a.IsCorrect })
                .Concat((x.Clues ?? []).Select(c => new ListeningOptionDraft { Text = c ?? string.Empty, Role = ListeningOptionRole.Clue })).ToArray()
        }).ToArray(),
        ListeningInteractionType.CauseEffect => (response.CauseEffects ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, MatchFeedback = x.MatchFeedback,
            Options = (x.Pairs ?? []).Select((p, index) => new ListeningOptionDraft
                { Text = p.Effect?.Text ?? string.Empty, SourceQuote = p.Effect?.SourceQuote, Role = ListeningOptionRole.Item, CorrectOrder = index + 1 })
                .Concat((x.Pairs ?? []).Select((p, index) => new ListeningOptionDraft
                { Text = p.Cause?.Text ?? string.Empty, SourceQuote = p.Cause?.SourceQuote, Role = ListeningOptionRole.Target, CorrectOrder = index + 1 })).ToArray()
        }).ToArray(),
        ListeningInteractionType.SceneTitle => (response.SceneTitles ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, Explanation = x.Explanation, MatchFeedback = x.MatchFeedback,
            Options = (x.Titles ?? []).Select(t => new ListeningOptionDraft { Text = t.Text ?? string.Empty, IsMatch = t.IsCorrect, Feedback = t.Feedback }).ToArray()
        }).ToArray(),
        ListeningInteractionType.ThoughtBubble => (response.ThoughtBubbles ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId ?? string.Empty, CharacterName = x.CharacterName, Prompt = x.Question,
            SourceQuote = x.SourceQuote, MatchFeedback = x.MatchFeedback,
            Options = (x.Bubbles ?? []).Select(b => new ListeningOptionDraft { Text = b.Text ?? string.Empty, IsMatch = b.IsCorrect, Emotion = b.Emotion }).ToArray()
        }).ToArray(),
        ListeningInteractionType.CharacterTrial => (response.CharacterTrials ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, Prompt = x.Situation, SourceQuote = x.DecisionQuote,
            MatchFeedback = x.MatchFeedback,
            Options = x.Reasons.Select(reason => new ListeningOptionDraft
                { Text = reason.Text, Feedback = reason.Positive, Counterpoint = reason.Limitation }).ToArray()
        }).ToArray(),
        ListeningInteractionType.FindWrongDetail => (response.FindWrongDetails ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, SourceQuote = x.OriginalQuote, Prompt = x.Retold,
            HiddenWord = x.WrongDetail, Explanation = x.Explanation, MatchFeedback = x.MatchFeedback,
            Options = x.Choices.Select(choice => new ListeningOptionDraft
                { Text = choice.Text, IsMatch = choice.IsCorrect }).ToArray()
        }).ToArray(),
        ListeningInteractionType.RelationshipMap => (response.RelationshipMaps ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, MatchFeedback = x.MatchFeedback,
            RelationsJson = System.Text.Json.JsonSerializer.Serialize(new { edges = x.Relations }),
            Options = x.Characters.Select(character => new ListeningOptionDraft
                { Text = character.Name, ImageDescription = character.ImageDescription, Role = ListeningOptionRole.Node })
                .Concat(x.Cards.Select(card => new ListeningOptionDraft { Text = card, Role = ListeningOptionRole.Card })).ToArray()
        }).ToArray(),
        ListeningInteractionType.StoryEditor => (response.StoryEditors ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, SourceQuote = x.Passage, MatchFeedback = x.MatchFeedback,
            Options = x.Sentences.Select((sentence, index) => new ListeningOptionDraft
                { Text = sentence.Text, IsMatch = sentence.IsMain, Feedback = sentence.IsMain ? sentence.WhyImportant : null,
                    CorrectOrder = index + 1 }).ToArray()
        }).ToArray(),
        ListeningInteractionType.WhatIf => (response.WhatIfs ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, SourceQuote = x.DecisionQuote,
            Prompt = x.Question, MatchFeedback = x.MatchFeedback,
            Options = x.Outcomes.Select(outcome => new ListeningOptionDraft
                { Text = outcome.Text, Feedback = outcome.Because }).ToArray()
        }).ToArray(),
        ListeningInteractionType.LogicPuzzle => (response.LogicPuzzles ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, Prompt = x.Question, Explanation = x.Explanation,
            MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            LayoutJson = System.Text.Json.JsonSerializer.Serialize(new { usedFacts = x.UsedFacts }),
            Options = x.Facts.Select(f => new ListeningOptionDraft { Text = f.Text, SourceQuote = f.SourceQuote, Role = ListeningOptionRole.Fact })
                .Concat(x.Answers.Select(a => new ListeningOptionDraft { Text = a.Text, IsMatch = a.IsMatch })).ToArray()
        }).ToArray(),
        ListeningInteractionType.CompareTable => (response.CompareTables ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, Prompt = x.Question, MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            Options = x.Subjects.Select(n => new ListeningOptionDraft { Text = n.Name, ImageDescription = n.ImageDescription, Role = ListeningOptionRole.Node })
                .Concat(x.Cards.Select(c => new ListeningOptionDraft { Text = c.Text, CorrectOrder = c.Column,
                    SourceQuote = c.SourceQuote, Feedback = c.Feedback, Role = ListeningOptionRole.Card })).ToArray()
        }).ToArray(),
        ListeningInteractionType.ProblemPlan => (response.ProblemPlans ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, Prompt = x.Problem, MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            AcceptedOrdersJson = System.Text.Json.JsonSerializer.Serialize(x.AcceptedOrders),
            Options = x.Cards.Select(c => new ListeningOptionDraft { Text = c.Text, IsMatch = c.IsFeasible,
                Feedback = c.Positive, Counterpoint = c.Limitation, Role = ListeningOptionRole.Card }).ToArray()
        }).ToArray(),
        ListeningInteractionType.ConsequenceChain => (response.ConsequenceChains ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, Prompt = x.Question, SourceQuote = x.StartQuote,
            MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            Options = x.Cards.Select(c => new ListeningOptionDraft { Text = c.Text, IsMatch = c.IsMatch, CorrectOrder = c.Order,
                SourceQuote = string.IsNullOrWhiteSpace(c.SourceQuote) ? null : c.SourceQuote, Feedback = c.Feedback, Role = ListeningOptionRole.Card }).ToArray()
        }).ToArray(),
        ListeningInteractionType.ParallelTracks => (response.ParallelTracks ?? []).Select(x => new ListeningInteractionDraft
        {
            Type = type, AnchorBlockId = x.AfterBlockId, Prompt = x.Question, MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.RetryFeedback,
            LayoutJson = System.Text.Json.JsonSerializer.Serialize(x.Layout, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            Options = x.Subjects.Select(n => new ListeningOptionDraft { Text = n.Name, ImageDescription = n.ImageDescription, Role = ListeningOptionRole.Node })
                .Concat(x.Cards.Select(c => new ListeningOptionDraft { Text = c.Text, SourceQuote = c.SourceQuote,
                    Feedback = c.Feedback, Role = ListeningOptionRole.Card })).ToArray()
        }).ToArray(),
        _ => []
    };

    // Chỉ nhận đúng tên kiểu ("Emotion"), không nhận số; sai thì để null cho rules báo SCHEMA_INVALID.
    /// <summary>Ảnh kết quả của Làm theo lời (đích đã có đúng vật); không có mô tả thì không tạo, bé thấy cách hiện cũ.</summary>
    private static IEnumerable<ListeningOptionDraft> FollowActionResult(FollowActionItemDto item)
    {
        var description = item.Target?.ResultImageDescription;
        var correct = (item.Items ?? []).FirstOrDefault(s => s.IsCorrect);
        if (item.Target is null || correct is null || string.IsNullOrWhiteSpace(description)) yield break;
        yield return new ListeningOptionDraft
        {
            Text = $"{item.Target.Name} có {correct.Name}", ImageDescription = description.Trim(), Role = ListeningOptionRole.Result
        };
    }

    private static CheckpointKind? ParseKind(string? kind) =>
        Enum.GetValues<CheckpointKind>().Cast<CheckpointKind?>()
            .FirstOrDefault(k => string.Equals(k.ToString(), kind, StringComparison.OrdinalIgnoreCase));
}
