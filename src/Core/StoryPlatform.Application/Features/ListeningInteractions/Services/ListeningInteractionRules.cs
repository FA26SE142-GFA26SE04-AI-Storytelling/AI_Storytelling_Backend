using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>
/// Luật cố định cho tương tác lúc nghe (spec mục 5.3). Phase 4, duyệt và kiểm tra trước khi duyệt cùng dùng.
/// Mã lỗi và tên field khớp JSON của AI để gửi lại qua previousErrors.
/// </summary>
public static partial class ListeningInteractionRules
{
    public static readonly IReadOnlyList<string> DefaultGradingWords = ["sai", "chưa đúng", "không đúng"];
    public const int RolePlayMaxWords = 12;
    public const int FillBlankMaxWords = 15;
    public const int EventMaxWords = 10;
    public const int ReadAloudMinWords = 5;

    public static int ReadAloudMaxWords(AgeBand ageBand) => ageBand == AgeBand.Age_6_8 ? 15 : 25;

    /// <summary>Loại đặt sau đoạn cuối, không chiếm chỗ dừng giữa truyện.</summary>
    public static bool IsEndOfStory(ListeningInteractionType type, int? targetAge = null) =>
        type == ListeningInteractionType.ReadAloud || type == ListeningInteractionType.EventOrdering && targetAge != 7;

    /// <summary>Lý do bằng tiếng Việt cho người duyệt, từ mã lỗi và tên trường.</summary>
    public static string Reason(string code, string? field, ListeningInteractionType? type) => code switch
    {
        "GRADING_WORD" => "không dùng từ chê như \"sai\", \"chưa đúng\"",
        "FEEDBACK_MISSING" => "thiếu lời phản hồi",
        "NOT_GROUNDED" => "phải nhắc tới chi tiết có trong truyện",
        "UNSAFE_CONTENT" => "có nội dung bị chặn",
        "TRUEFALSE_TRIVIAL" => "câu không đúng phải đổi một chi tiết, không chỉ thêm chữ \"không\"",
        "SCHEMA_INVALID" when field == "question" && type == ListeningInteractionType.FollowAction => "câu yêu cầu cho bé phải bắt đầu bằng \"Bé giúp\"",
        "SCHEMA_INVALID" when field == "question" => "câu hỏi hoặc yêu cầu chưa đúng mẫu của loại này",
        "OPTION_COUNT_INVALID" => "các lựa chọn phải khác nhau và đủ số lượng",
        "STALE_ANCHOR" => "đoạn truyện liên quan đã thay đổi",
        "LISTENING_MISSING" => "chưa có tương tác loại này",
        "LISTENING_NOT_IN_PLAN" => "loại này không còn trong kế hoạch của truyện",
        "COUNT_MISMATCH" => "chưa đúng số lượng cần có",
        "QUOTE_NOT_FOUND" or "QUOTE_AFTER_ANCHOR" => "câu trích không khớp với đoạn truyện",
        _ when code == "LENGTH_LIMIT" || code.EndsWith("_TOO_LONG", StringComparison.Ordinal) => "có câu quá dài",
        _ => "chưa đúng luật của loại này"
    };

    public static IReadOnlyList<ListeningValidationError> Validate(
        IReadOnlyList<ListeningInteractionDraft> items, ListeningRuleContext context)
    {
        var errors = new List<ListeningValidationError>();
        if (items.Count != context.Count) errors.Add(new("COUNT_MISMATCH"));
        var seenAnchors = new HashSet<int>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Type is >= ListeningInteractionType.LogicPuzzle and <= ListeningInteractionType.ParallelTracks &&
                (context.TargetAge != 10 || context.AgeBand != AgeBand.Age_9_10))
                errors.Add(new("SCHEMA_INVALID", i, "targetAge"));
            if (item.Type != context.Type) errors.Add(new("SCHEMA_INVALID", i, "type"));
            ValidateFields(item, i, errors);
            ValidateAnchor(item, i, context, seenAnchors, errors);
            switch (item.Type)
            {
                case ListeningInteractionType.Checkpoint: ValidateCheckpoint(item, i, errors); break;
                case ListeningInteractionType.RolePlay: ValidateRolePlay(item, i, context, errors); break;
                case ListeningInteractionType.FillBlank: ValidateFillBlankStructure(item, i, errors); break;
                case ListeningInteractionType.EventOrdering: ValidateOrdering(item, i, errors); if (context.TargetAge == 7) ValidateEventOrderingAge7(item, i, errors); break;
                case ListeningInteractionType.PictureSearch: ValidatePictureSearch(item, i, context, errors); break;
                case ListeningInteractionType.TrueFalse: ValidateTrueFalse(item, i, context, errors); break;
                case ListeningInteractionType.FollowAction: ValidateFollowAction(item, i, context, errors); break;
                case ListeningInteractionType.SentenceBuilder: ValidateSentenceBuilder(item, i, context, errors); break;
                case ListeningInteractionType.AlternateReading: ValidateAlternateReading(item, i, context, errors); break;
                case ListeningInteractionType.InferenceQuestion: ValidateInferenceQuestion(item, i, context, errors); break;
                case ListeningInteractionType.CauseEffect: ValidateCauseEffect(item, i, context, errors); break;
                case ListeningInteractionType.SceneTitle: ValidateSceneTitle(item, i, context, errors); break;
                case ListeningInteractionType.ThoughtBubble: ValidateThoughtBubble(item, i, context, errors); break;
                case ListeningInteractionType.CharacterTrial: ValidateCharacterTrial(item, i, context, errors); break;
                case ListeningInteractionType.FindWrongDetail: ValidateFindWrongDetail(item, i, context, errors); break;
                case ListeningInteractionType.RelationshipMap: ValidateRelationshipMap(item, i, context, errors); break;
                case ListeningInteractionType.StoryEditor: ValidateStoryEditor(item, i, context, errors); break;
                case ListeningInteractionType.WhatIf: ValidateWhatIf(item, i, context, errors); break;
                case ListeningInteractionType.LogicPuzzle: ValidateLogicPuzzle(item, i, context, errors); break;
                case ListeningInteractionType.CompareTable: ValidateCompareTable(item, i, context, errors); break;
                case ListeningInteractionType.ProblemPlan: ValidateProblemPlan(item, i, context, errors); break;
                case ListeningInteractionType.ConsequenceChain: ValidateConsequenceChain(item, i, context, errors); break;
                case ListeningInteractionType.ParallelTracks: ValidateParallelTracks(item, i, context, errors); break;
                case ListeningInteractionType.PicturePrediction when context.TargetAge == 6: ValidatePictureAge6(item, i, errors); break;
                case ListeningInteractionType.CharacterLetter: ValidateCharacterLetter(item, i, context, errors); break;
                case ListeningInteractionType.WhoSaidIt: ValidateWhoSaidIt(item, i, context, errors); break;
                case ListeningInteractionType.PicturePrediction: ValidatePicture(item, i, errors); break;
                case ListeningInteractionType.ReadAloud: ValidateReadAloud(item, i, context, errors); break;
            }
            errors.AddRange(ValidateText(item, i, context));
        }
        if (context.Type == ListeningInteractionType.Checkpoint && context.TargetAge == 6)
        {
            if (items.Any(x => x.Kind != CheckpointKind.Literal)) errors.Add(new("KIND_LIMIT"));
        }
        else if (context.Type == ListeningInteractionType.Checkpoint)
        {
            var kinds = items.Where(x => x.Kind is not null).GroupBy(x => x.Kind!.Value).ToArray();
            if (kinds.Any(g => g.Count() > 2) ||
                (items.Count > 0 && !items.Any(x => x.Kind is CheckpointKind.Emotion or CheckpointKind.Opinion)))
                errors.Add(new("KIND_LIMIT"));
        }
        return errors.Distinct().ToArray();
    }

    /// <summary>Luật về chữ: dùng cả khi người duyệt sửa một tương tác (P4).</summary>
    public static IReadOnlyList<ListeningValidationError> ValidateText(
        ListeningInteractionDraft item, int index, ListeningRuleContext context)
    {
        var errors = new List<ListeningValidationError>();
        foreach (var (field, value) in RequiredFeedback(item))
            if (string.IsNullOrWhiteSpace(value)) errors.Add(new("FEEDBACK_MISSING", index, field));

        var gradable = TextFields(item).Where(x => x.Value is not null && x.Field != "explanation" &&
            !(x.Field == "matchFeedback" && item.Type is ListeningInteractionType.FillBlank or ListeningInteractionType.EventOrdering));
        foreach (var (field, value) in gradable)
            if (ContainsGradingWord(value!, context.GradingWords)) errors.Add(new("GRADING_WORD", index, field));

        foreach (var (field, value) in TextFields(item))
            if (value is not null && !context.IsSafe(value)) errors.Add(new("UNSAFE_CONTENT", index, field));

        // Chỉ xét câu hỏi: thẻ cảm xúc ("Thỏ đang sợ") hay hình đoán sai ("Một bạn sóc nhỏ") vốn không có trong truyện;
        // sự kiện đã được bám truyện bằng câu trích nguyên văn.
        // Bong bóng suy nghĩ: câu hỏi chỉ là "{tên} đang nghĩ gì?"; căn cứ là tên nhân vật và câu trích tình huống (đã kiểm riêng).
        // Đoán tranh: câu hỏi vốn mở ("Con đoán xem chuyện gì xảy ra?"); căn cứ là câu trích, mapper đã kiểm nguyên văn.
        if (item.Type is not (ListeningInteractionType.PictureSearch or ListeningInteractionType.PicturePrediction or ListeningInteractionType.ThoughtBubble or
            ListeningInteractionType.CharacterTrial or ListeningInteractionType.FindWrongDetail or ListeningInteractionType.WhatIf) && item.Prompt is not null &&
            !AsksTheChild(item) &&
            !LearningArtifactGrounding.HasRelevantTerm(item.Prompt, context.GroundingSource))
            errors.Add(new("NOT_GROUNDED", index, "question"));

        if (item.Type == ListeningInteractionType.EventOrdering)
            for (var j = 0; j < item.Options.Count; j++)
                if (CountWords(item.Options[j].Text) > EventMaxWords) errors.Add(new("LENGTH_LIMIT", index, $"events[{j}].text"));

        if (item.Type == ListeningInteractionType.FillBlank && item.HiddenWord is { Length: > 0 } hidden)
        {
            if (item.Hint is not null && item.Hint.Contains(hidden, StringComparison.OrdinalIgnoreCase))
                errors.Add(new("BLANK_INVALID", index, "hint"));
            if (!item.Options.Any(o => Normalize(o.Text) == Normalize(hidden)))
                errors.Add(new("BLANK_INVALID", index, "acceptedAnswers"));
        }
        return errors;
    }

    /// <summary>
    /// Câu dừng hỏi cảm xúc, ý kiến hoặc phỏng đoán của chính bé ("Bé có vui không?") không cần trùng từ với truyện:
    /// căn cứ là câu trích, mapper đã kiểm nguyên văn. Câu hỏi chi tiết (Literal) vẫn phải nhắc tới truyện.
    /// </summary>
    private static bool AsksTheChild(ListeningInteractionDraft item) =>
        item.Type == ListeningInteractionType.Checkpoint && item.Kind is CheckpointKind.Emotion or CheckpointKind.Opinion or CheckpointKind.Prediction &&
        Syllables(item.Prompt!).Any(word => word is "con" or "bé" or "em");

    /// <summary>Nội dung version đổi sau khi lưu: neo phải vẫn là cuối một đoạn, câu trích phải vẫn đúng vị trí.</summary>
    public static IReadOnlyList<ListeningValidationError> CheckStale(
        ListeningInteractionDraft item, int index, string content, IReadOnlyList<StoryTextBlock> blocks)
    {
        var ends = blocks.Select(b => b.EndOffset).ToHashSet();
        var stale = item.AnchorOffset is not { } anchor || !ends.Contains(anchor) || !LastBlockRuleHolds(item, anchor, blocks) ||
                    (item.RevealOffset is { } reveal && !ends.Contains(reveal)) ||
                    !QuoteAt(content, item.SourceQuote, item.SourceStart, item.SourceEnd) ||
                    item.Options.Any(o => !QuoteAt(content, o.SourceQuote, o.SourceStart, o.SourceEnd));
        return stale ? [new("STALE_ANCHOR", index)] : [];
    }

    public static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(token => token.Any(char.IsLetterOrDigit));

    /// <summary>So theo nguyên tiếng, không phân biệt hoa thường: "sai" chặn "Sai rồi" nhưng không chặn "Sải".</summary>
    public static bool ContainsGradingWord(string text, IReadOnlyCollection<string> words)
    {
        var syllables = Syllables(text);
        foreach (var word in words)
        {
            var target = Syllables(word);
            if (target.Length == 0) continue;
            for (var i = 0; i + target.Length <= syllables.Length; i++)
                if (syllables.AsSpan(i, target.Length).SequenceEqual(target)) return true;
        }
        return false;
    }

    private static string[] Syllables(string text) =>
        new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static string Normalize(string value) =>
        string.Join(' ', value.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool QuoteAt(string content, string? quote, int? start, int? end) =>
        quote is null || (start is { } s && end is { } e && s >= 0 && e <= content.Length && s < e && content[s..e] == quote);

    private static void ValidateAnchor(ListeningInteractionDraft item, int index, ListeningRuleContext context,
        HashSet<int> seen, List<ListeningValidationError> errors)
    {
        if (item.AnchorOffset is not { } anchor) return; // mapper đã báo ANCHOR_INVALID
        var isBlockEnd = context.Blocks.Any(b => b.EndOffset == anchor);
        if (!isBlockEnd || !LastBlockRuleHolds(item, anchor, context.Blocks) ||
            (!IsEndOfStory(item.Type, context.TargetAge) && context.OccupiedAnchorOffsets.Contains(anchor)) || !seen.Add(anchor))
            errors.Add(new("ANCHOR_INVALID", index, "afterBlockId"));
        // Mỗi mục một lỗi neo: chỉ xét vùng khi neo đã hợp lệ theo luật chung.
        else if (index < context.Zones.Count && !context.Zones[index].Contains(item.AnchorBlockId))
            errors.Add(new("ANCHOR_OUT_OF_ZONE", index, "afterBlockId"));
    }

    // Sắp xếp và Luyện đọc to phải đặt sau đoạn cuối (trẻ đã nghe hết truyện).
    private static bool LastBlockRuleHolds(ListeningInteractionDraft item, int anchor, IReadOnlyList<StoryTextBlock> blocks) =>
        (anchor == blocks[^1].EndOffset) == IsEndOfStory(item.Type, item.TargetAge);

    private static void ValidateReadAloud(ListeningInteractionDraft item, int index, ListeningRuleContext context,
        List<ListeningValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(item.SourceQuote))
        {
            errors.Add(new("SCHEMA_INVALID", index, "passageQuote"));
            return;
        }
        var words = CountWords(item.SourceQuote);
        if (words < ReadAloudMinWords || words > ReadAloudMaxWords(context.AgeBand))
            errors.Add(new("LENGTH_LIMIT", index, "passageQuote"));
    }

    private static void ValidateCheckpoint(ListeningInteractionDraft item, int index, List<ListeningValidationError> errors)
    {
        var count = item.Options.Count;
        var countOk = item.Kind == CheckpointKind.Emotion ? count == 4 : count is >= 2 and <= 3;
        if (!countOk || HasDuplicateText(item)) errors.Add(new("OPTION_COUNT_INVALID", index, "options"));
        var matches = item.Options.Count(o => o.IsMatch);
        if (item.Kind == CheckpointKind.Opinion ? matches != 0 : matches != 1) errors.Add(new("MATCH_RULE_INVALID", index, "options"));
        if (item.SourceEnd is { } end && item.AnchorOffset is { } anchor && end > anchor)
            errors.Add(new("QUOTE_AFTER_ANCHOR", index, "sourceQuote"));
        // Tuổi 6: mỗi đáp án là tranh kèm chữ, nên đáp án nào cũng phải có mô tả tranh.
        if (item.Kind == CheckpointKind.Literal)
            for (var j = 0; j < item.Options.Count; j++)
                if (string.IsNullOrWhiteSpace(item.Options[j].ImageDescription))
                    errors.Add(new("SCHEMA_INVALID", index, $"options[{j}].imageDescription"));
    }

    private static void ValidatePicture(ListeningInteractionDraft item, int index, List<ListeningValidationError> errors)
    {
        if (item.Options.Count is < 2 or > 3 || HasDuplicateText(item)) errors.Add(new("OPTION_COUNT_INVALID", index, "options"));
        if (item.Options.Count(o => o.IsMatch) != 1) errors.Add(new("MATCH_RULE_INVALID", index, "options"));
        for (var j = 0; j < item.Options.Count; j++)
            if (string.IsNullOrWhiteSpace(item.Options[j].ImageDescription))
                errors.Add(new("SCHEMA_INVALID", index, $"options[{j}].imageDescription"));
        if (item.RevealOffset is { } reveal && item.AnchorOffset is { } anchor && reveal <= anchor)
            errors.Add(new("REVEAL_BLOCK_INVALID", index, "revealBlockId"));
        if (item.SourceEnd is { } end && item.AnchorOffset is { } a && end > a)
            errors.Add(new("QUOTE_AFTER_ANCHOR", index, "sourceQuote"));
    }

    private static void ValidateRolePlay(ListeningInteractionDraft item, int index, ListeningRuleContext context,
        List<ListeningValidationError> errors)
    {
        if (!context.DialogueBlockIds.Contains(item.AnchorBlockId)) errors.Add(new("DIALOGUE_BLOCK_INVALID", index, "afterBlockId"));
        if (string.IsNullOrWhiteSpace(item.CharacterName)) errors.Add(new("SCHEMA_INVALID", index, "characterName"));
        if (item.SourceQuote is not null && CountWords(item.SourceQuote) > RolePlayMaxWords)
            errors.Add(new("LENGTH_LIMIT", index, "lineQuote"));
    }

    private static void ValidateFillBlankStructure(ListeningInteractionDraft item, int index, List<ListeningValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(item.HiddenWord) || item.SourceQuote is null ||
            !item.SourceQuote.Contains(item.HiddenWord, StringComparison.OrdinalIgnoreCase))
            errors.Add(new("BLANK_INVALID", index, "hiddenWord"));
        if (item.SourceQuote is not null && CountWords(item.SourceQuote) > FillBlankMaxWords)
            errors.Add(new("LENGTH_LIMIT", index, "sentenceQuote"));
    }

    private static void ValidateOrdering(ListeningInteractionDraft item, int index, List<ListeningValidationError> errors)
    {
        var events = item.Options.OrderBy(o => o.CorrectOrder).ToArray();
        var starts = events.Select(o => o.SourceStart).ToArray();
        var blocks = events.Select(o => o.BlockId).ToArray();
        var ok = events.Length == 3 &&
                 events.Select(o => o.CorrectOrder).SequenceEqual([1, 2, 3]) &&
                 starts.All(s => s is not null) &&
                 starts[0] < starts[1] && starts[1] < starts[2] &&
                 blocks.Distinct().Count() == 3 &&
                 item.Options.Select(o => o.SourceStart).SequenceEqual(starts); // thứ tự AI trả = thứ tự truyện
        if (!ok) errors.Add(new("EVENT_ORDER_INVALID", index, "events"));
    }

    private static bool HasDuplicateText(ListeningInteractionDraft item) =>
        item.Options.Select(o => Normalize(o.Text)).Distinct().Count() != item.Options.Count;

    private static string OptionField(ListeningInteractionDraft item, int j, string name) =>
        item.Type == ListeningInteractionType.EventOrdering ? $"events[{j}].{name}" :
        item.Type == ListeningInteractionType.PicturePrediction && name == "text" ? $"options[{j}].label" : $"options[{j}].{name}";

    // Các trường chữ của tương tác và option, kèm tên field JSON.
    private static IEnumerable<(string Field, string? Value)> TextFields(ListeningInteractionDraft item)
    {
        if (item.Type == ListeningInteractionType.ParallelTracks && ParallelTracksDefinition.TryParse(item.LayoutJson) is { } layout)
        {
            yield return ("layout.crossExplanation", layout.CrossExplanation);
            foreach (var track in layout.Tracks ?? [])
                foreach (var entry in track?.Events ?? [])
                    yield return ("layout.events.sourceQuote", entry?.SourceQuote);
        }
        yield return ("question", item.Prompt);
        yield return ("targetLabel", item.TargetLabel);
        yield return ("characterName", item.CharacterName);
        yield return ("hint", item.Hint);
        yield return ("explanation", item.Explanation);
        yield return ("matchFeedback", item.MatchFeedback);
        yield return ("noMatchFeedback", item.NoMatchFeedback);
        yield return ("waitFeedback", item.WaitFeedback);
        for (var j = 0; j < item.Options.Count; j++)
        {
            yield return (OptionField(item, j, "text"), item.Options[j].Text);
            yield return (OptionField(item, j, "feedback"), item.Options[j].Feedback);
            yield return (OptionField(item, j, "counterpoint"), item.Options[j].Counterpoint);
            yield return (OptionField(item, j, "imageDescription"), item.Options[j].ImageDescription);
        }
    }

    private static IEnumerable<(string Field, string? Value)> RequiredFeedback(ListeningInteractionDraft item)
    {
        switch (item.Type)
        {
            case ListeningInteractionType.Checkpoint:
                yield return ("otherFeedback", item.NoMatchFeedback);
                for (var j = 0; j < item.Options.Count; j++) yield return ($"options[{j}].feedback", item.Options[j].Feedback);
                break;
            case ListeningInteractionType.RolePlay:
            case ListeningInteractionType.AlternateReading:
            case ListeningInteractionType.ReadAloud:
            case ListeningInteractionType.CharacterLetter:
                yield return ("praiseFeedback", item.MatchFeedback);
                break;
            case ListeningInteractionType.FillBlank:
                yield return ("matchFeedback", item.MatchFeedback);
                yield return ("suggestFeedback", item.NoMatchFeedback);
                break;
            case ListeningInteractionType.LogicPuzzle:
            case ListeningInteractionType.CompareTable:
            case ListeningInteractionType.ProblemPlan:
            case ListeningInteractionType.ConsequenceChain:
            case ListeningInteractionType.ParallelTracks:
            case ListeningInteractionType.WhoSaidIt:
            case ListeningInteractionType.EventOrdering:
            case ListeningInteractionType.PictureSearch:
            case ListeningInteractionType.TrueFalse:
            case ListeningInteractionType.FollowAction:
            case ListeningInteractionType.SentenceBuilder:
                yield return ("matchFeedback", item.MatchFeedback);
                yield return ("retryFeedback", item.NoMatchFeedback);
                break;
            case ListeningInteractionType.InferenceQuestion:
            case ListeningInteractionType.CauseEffect:
            case ListeningInteractionType.ThoughtBubble:
                yield return ("matchFeedback", item.MatchFeedback);
                break;
            case ListeningInteractionType.SceneTitle:
                yield return ("matchFeedback", item.MatchFeedback);
                for (var j = 0; j < item.Options.Count; j++) yield return ($"options[{j}].feedback", item.Options[j].Feedback);
                break;
            case ListeningInteractionType.PicturePrediction:
                yield return ("waitFeedback", item.WaitFeedback);
                for (var j = 0; j < item.Options.Count; j++) yield return ($"options[{j}].feedback", item.Options[j].Feedback);
                break;
            case ListeningInteractionType.CharacterTrial:
            case ListeningInteractionType.WhatIf:
                for (var j = 0; j < item.Options.Count; j++)
                    yield return ($"options[{j}].feedback", item.Options[j].Feedback);
                break;
            case ListeningInteractionType.FindWrongDetail:
            case ListeningInteractionType.RelationshipMap:
            case ListeningInteractionType.StoryEditor:
                yield return ("matchFeedback", item.MatchFeedback);
                break;
        }
    }

    // Cột không thuộc Type phải để trống (spec mục 3.1).
    private static void ValidateFields(ListeningInteractionDraft item, int index, List<ListeningValidationError> errors)
    {
        var t = item.Type;
        void Forbid(bool present, string field)
        {
            if (present) errors.Add(new("SCHEMA_INVALID", index, field));
        }
        Forbid(item.Kind is not null && t != ListeningInteractionType.Checkpoint, "kind");
        Forbid(item.Prompt is not null && t is not (ListeningInteractionType.Checkpoint or ListeningInteractionType.PicturePrediction or ListeningInteractionType.PictureSearch or ListeningInteractionType.FollowAction or ListeningInteractionType.InferenceQuestion or ListeningInteractionType.SceneTitle or ListeningInteractionType.ThoughtBubble or ListeningInteractionType.CharacterTrial or ListeningInteractionType.FindWrongDetail or ListeningInteractionType.WhatIf or ListeningInteractionType.LogicPuzzle or ListeningInteractionType.CompareTable or ListeningInteractionType.ProblemPlan or ListeningInteractionType.ConsequenceChain or ListeningInteractionType.ParallelTracks), "question");
        Forbid(item.TargetLabel is not null && t != ListeningInteractionType.PictureSearch, "targetLabel");
        Forbid(item.AcceptedOrdersJson is not null && t is not (ListeningInteractionType.SentenceBuilder or ListeningInteractionType.ProblemPlan), "acceptedOrders");
        Forbid(item.LayoutJson is not null && t is not (ListeningInteractionType.LogicPuzzle or ListeningInteractionType.ParallelTracks), "layout");
        Forbid(item.RelationsJson is not null && t != ListeningInteractionType.RelationshipMap, "relations");
        Forbid(item.SourceQuote is not null && t is ListeningInteractionType.EventOrdering or ListeningInteractionType.CharacterLetter or ListeningInteractionType.TrueFalse or ListeningInteractionType.FollowAction or ListeningInteractionType.AlternateReading or ListeningInteractionType.CauseEffect or ListeningInteractionType.SceneTitle, "sourceQuote");
        Forbid(item.CharacterName is not null && t is not (ListeningInteractionType.RolePlay or ListeningInteractionType.CharacterLetter or ListeningInteractionType.FollowAction or ListeningInteractionType.ThoughtBubble), "characterName");
        Forbid(item.BlankIndex is not null && t != ListeningInteractionType.CharacterLetter, "blankIndex");
        Forbid(item.HiddenWord is not null && t is not (ListeningInteractionType.FillBlank or ListeningInteractionType.FindWrongDetail), "hiddenWord");
        Forbid(item.Hint is not null && t is not (ListeningInteractionType.FillBlank or ListeningInteractionType.LogicPuzzle), "hint");
        Forbid(item.RevealOffset is not null && t != ListeningInteractionType.PicturePrediction, "revealBlockId");
        Forbid(item.Explanation is not null && t is not (ListeningInteractionType.Checkpoint or ListeningInteractionType.InferenceQuestion or ListeningInteractionType.SceneTitle or ListeningInteractionType.FindWrongDetail or ListeningInteractionType.LogicPuzzle), "explanation");
        Forbid(item.MatchFeedback is not null && t is ListeningInteractionType.Checkpoint or ListeningInteractionType.PicturePrediction, "matchFeedback");
        Forbid(item.NoMatchFeedback is not null && t is ListeningInteractionType.RolePlay or ListeningInteractionType.PicturePrediction or ListeningInteractionType.ReadAloud or ListeningInteractionType.CharacterLetter or ListeningInteractionType.AlternateReading or ListeningInteractionType.InferenceQuestion or ListeningInteractionType.CauseEffect or ListeningInteractionType.SceneTitle or ListeningInteractionType.ThoughtBubble, "noMatchFeedback");
        Forbid(item.WaitFeedback is not null && t != ListeningInteractionType.PicturePrediction, "waitFeedback");
        Forbid(item.Options.Count > 0 && t is ListeningInteractionType.RolePlay or ListeningInteractionType.ReadAloud or ListeningInteractionType.PictureSearch, "options");
        Forbid(t == ListeningInteractionType.Checkpoint && item.Kind is null, "kind");
        Forbid(t is ListeningInteractionType.Checkpoint or ListeningInteractionType.PicturePrediction or ListeningInteractionType.PictureSearch or ListeningInteractionType.FollowAction or ListeningInteractionType.InferenceQuestion or ListeningInteractionType.ThoughtBubble && string.IsNullOrWhiteSpace(item.Prompt), "question");
        for (var j = 0; j < item.Options.Count; j++)
        {
            var o = item.Options[j];
            Forbid(o.Feedback is not null && t is ListeningInteractionType.FillBlank or ListeningInteractionType.EventOrdering or ListeningInteractionType.CharacterLetter or ListeningInteractionType.WhoSaidIt or ListeningInteractionType.TrueFalse or ListeningInteractionType.FollowAction or ListeningInteractionType.SentenceBuilder or ListeningInteractionType.AlternateReading or ListeningInteractionType.InferenceQuestion or ListeningInteractionType.CauseEffect or ListeningInteractionType.ThoughtBubble, OptionField(item, j, "feedback"));
            Forbid(o.IsMatch && t is ListeningInteractionType.FillBlank or ListeningInteractionType.EventOrdering or ListeningInteractionType.AlternateReading or ListeningInteractionType.CauseEffect, OptionField(item, j, "isMatch"));
            Forbid(o.CorrectOrder is not null && t is not (ListeningInteractionType.EventOrdering or ListeningInteractionType.SentenceBuilder or ListeningInteractionType.AlternateReading or ListeningInteractionType.CauseEffect or ListeningInteractionType.StoryEditor or ListeningInteractionType.CompareTable or ListeningInteractionType.ConsequenceChain), OptionField(item, j, "order"));
            Forbid(o.Role != ListeningOptionRole.None && t is not (ListeningInteractionType.FollowAction or ListeningInteractionType.CauseEffect or ListeningInteractionType.InferenceQuestion or ListeningInteractionType.RelationshipMap or ListeningInteractionType.LogicPuzzle or ListeningInteractionType.CompareTable or ListeningInteractionType.ProblemPlan or ListeningInteractionType.ConsequenceChain or ListeningInteractionType.ParallelTracks), OptionField(item, j, "role"));
            Forbid(o.Speaker is not null && t != ListeningInteractionType.AlternateReading, OptionField(item, j, "speaker"));
            Forbid(o.Emotion is not null && t != ListeningInteractionType.ThoughtBubble, OptionField(item, j, "emotion"));
            Forbid(o.SourceQuote is not null && t is not (ListeningInteractionType.EventOrdering or ListeningInteractionType.CauseEffect or ListeningInteractionType.LogicPuzzle or ListeningInteractionType.CompareTable or ListeningInteractionType.ConsequenceChain or ListeningInteractionType.ParallelTracks), OptionField(item, j, "sourceQuote"));
            var optionHasPicture = t is ListeningInteractionType.PicturePrediction or ListeningInteractionType.WhoSaidIt or ListeningInteractionType.CharacterLetter or ListeningInteractionType.FollowAction or ListeningInteractionType.TrueFalse or ListeningInteractionType.RelationshipMap or ListeningInteractionType.CompareTable or ListeningInteractionType.ParallelTracks ||
                t == ListeningInteractionType.Checkpoint && item.Kind == CheckpointKind.Literal;
            Forbid(o.ImageDescription is not null && !optionHasPicture, OptionField(item, j, "imageDescription"));
            Forbid(o.Counterpoint is not null && t is not (ListeningInteractionType.CharacterTrial or ListeningInteractionType.ProblemPlan), OptionField(item, j, "counterpoint"));
            Forbid(string.IsNullOrWhiteSpace(o.Text), OptionField(item, j, "text"));
        }
    }
}
