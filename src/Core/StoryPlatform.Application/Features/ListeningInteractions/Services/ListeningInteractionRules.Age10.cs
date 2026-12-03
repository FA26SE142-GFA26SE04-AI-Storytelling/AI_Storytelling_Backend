using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

public static partial class ListeningInteractionRules
{
    private static void ValidateLogicPuzzle(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var facts = item.Options.Where(x => x.Role == ListeningOptionRole.Fact).ToArray();
        var answers = item.Options.Where(x => x.Role == ListeningOptionRole.None).ToArray();
        // Mỗi nhánh có mã riêng để biết chính xác luật nào trượt (mã cố định, không chứa nội dung truyện).
        if (facts.Length is < 3 or > 4) errors.Add(new("PUZZLE_FACT_COUNT_INVALID", index, "facts"));
        if (facts.Any(x => string.IsNullOrWhiteSpace(x.Text) || CountWords(x.Text) > 12)) errors.Add(new("PUZZLE_FACT_TEXT_TOO_LONG", index, "facts.text"));
        if (facts.Any(x => x.IsMatch || x.CorrectOrder.HasValue)) errors.Add(new("PUZZLE_FACTS_INVALID", index, "facts"));
        if (facts.Any(x => string.IsNullOrWhiteSpace(x.SourceQuote) || PositionBefore(context.Content, x.SourceQuote, item.AnchorOffset) < 0))
            errors.Add(new("PUZZLE_FACT_QUOTE_INVALID", index, "facts.sourceQuote"));
        if (PuzzleLayout.TryParse(item.LayoutJson)?.IsValid(facts.Length) != true) errors.Add(new("PUZZLE_USED_FACTS_INVALID", index, "usedFacts"));
        if (facts.Length + answers.Length != item.Options.Count || answers.Length is < 3 or > 4)
            errors.Add(new("PUZZLE_ANSWER_COUNT_INVALID", index, "answers"));
        if (answers.Any(x => string.IsNullOrWhiteSpace(x.Text) || CountWords(x.Text) > 6)) errors.Add(new("PUZZLE_ANSWER_TOO_LONG", index, "answers.text"));
        if (HasDuplicateText(item)) errors.Add(new("PUZZLE_DUPLICATE_TEXT", index, "options.text"));
        if (answers.Count(x => x.IsMatch) != 1) errors.Add(new("MATCH_RULE_INVALID", index, "answers"));
        if (string.IsNullOrWhiteSpace(item.Prompt) || !item.Prompt.TrimEnd().EndsWith('?') || string.IsNullOrWhiteSpace(item.Explanation))
            errors.Add(new("PUZZLE_QUESTION_INVALID", index, "question"));
    }

    private static void ValidateCompareTable(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var nodes = item.Options.Where(x => x.Role == ListeningOptionRole.Node).ToArray();
        var cards = item.Options.Where(x => x.Role == ListeningOptionRole.Card).ToArray();
        // Mỗi nhánh có mã riêng để biết chính xác luật nào trượt (mã cố định, không chứa nội dung truyện).
        if (nodes.Length != 2 || nodes.Select(x => Normalize(x.Text)).Distinct().Count() != 2 ||
            nodes.Any(x => string.IsNullOrWhiteSpace(x.ImageDescription) || !AppearsBefore(context.Content, x.Text, item.AnchorOffset)))
            errors.Add(new("COMPARE_SUBJECTS_INVALID", index, "subjects"));
        if (cards.Length is < 6 or > 8 || nodes.Length + cards.Length != item.Options.Count)
            errors.Add(new("COMPARE_CARD_COUNT_INVALID", index, "cards"));
        if (cards.Any(x => x.CorrectOrder is not (1 or 2 or 3)) ||
            !cards.Select(x => x.CorrectOrder).Distinct().Order().SequenceEqual(new int?[] { 1, 2, 3 }))
            errors.Add(new("COMPARE_COLUMNS_INVALID", index, "cards.column"));
        if (cards.Any(x => string.IsNullOrWhiteSpace(x.Text) || CountWords(x.Text) > 10))
            errors.Add(new("COMPARE_CARD_TEXT_TOO_LONG", index, "cards.text"));
        if (cards.Select(x => Normalize(x.Text)).Distinct().Count() != cards.Length)
            errors.Add(new("COMPARE_CARD_DUPLICATE", index, "cards.text"));
        if (cards.Any(x => string.IsNullOrWhiteSpace(x.Feedback)))
            errors.Add(new("COMPARE_CARD_FEEDBACK_MISSING", index, "cards.feedback"));
        if (cards.Any(x => string.IsNullOrWhiteSpace(x.SourceQuote) || PositionBefore(context.Content, x.SourceQuote, item.AnchorOffset) < 0))
            errors.Add(new("COMPARE_CARD_QUOTE_INVALID", index, "cards.sourceQuote"));
        if (nodes.Length == 2 && cards.Any(card => card.CorrectOrder is 1 or 3 &&
                !LearningArtifactGrounding.ContainsTerm(card.SourceQuote ?? "", nodes[card.CorrectOrder == 1 ? 0 : 1].Text)))
            errors.Add(new("COMPARE_CARD_SUBJECT_MISSING", index, "cards.sourceQuote"));
    }

    private static void ValidateProblemPlan(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var orders = SentenceOrders.Parse(item.AcceptedOrdersJson);
        var feasible = item.Options.Select((x, i) => (x, i)).Where(x => x.x.IsMatch).Select(x => x.i + 1).ToHashSet();
        // Mỗi nhánh có mã riêng để biết chính xác luật nào trượt (mã cố định, không chứa nội dung truyện).
        if (string.IsNullOrWhiteSpace(item.Prompt) || CountWords(item.Prompt) > 50 ||
            !LearningArtifactGrounding.HasRelevantTerm(item.Prompt, context.GroundingSource))
            errors.Add(new("PLAN_PROBLEM_INVALID", index, "problem"));
        if (item.Options.Count != 6 || item.Options.Any(x => x.Role != ListeningOptionRole.Card))
            errors.Add(new("PLAN_CARD_COUNT_INVALID", index, "cards"));
        if (item.Options.Any(x => string.IsNullOrWhiteSpace(x.Text) || CountWords(x.Text) > 10))
            errors.Add(new("PLAN_CARD_TEXT_TOO_LONG", index, "cards.text"));
        if (HasDuplicateText(item)) errors.Add(new("PLAN_CARD_DUPLICATE", index, "cards.text"));
        if (feasible.Count is < 4 or > 5) errors.Add(new("PLAN_FEASIBLE_COUNT_INVALID", index, "cards.isFeasible"));
        if (orders is not { Count: >= 1 and <= 3 } ||
            orders.Any(order => order is null || order.Count is < 3 or > 4 || order.Distinct().Count() != order.Count ||
                !PlanGrader.Grade([order], feasible, order).Valid) ||
            orders.Select(order => string.Join(',', order)).Distinct().Count() != orders.Count)
            errors.Add(new("PLAN_ORDERS_INVALID", index, "acceptedOrders"));
        if (item.Options.Any(x => string.IsNullOrWhiteSpace(x.Feedback) || string.IsNullOrWhiteSpace(x.Counterpoint)))
            errors.Add(new("TWO_SIDES_MISSING", index, "cards"));
    }

    private static void ValidateConsequenceChain(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var chain = item.Options.Where(x => x.IsMatch).OrderBy(x => x.CorrectOrder).ToArray();
        var limit = item.AnchorOffset ?? 0;
        var prior = ListeningInteractionMapper.FindQuote(context.Content, item.SourceQuote, 0, limit);
        // Mỗi nhánh có mã riêng để biết chính xác luật nào trượt (mã cố định, không chứa nội dung truyện).
        if (prior is null)
            errors.Add(new("CHAIN_START_QUOTE_INVALID", index, "startQuote"));
        if (item.Options.Count is < 5 or > 6)
            errors.Add(new("CHAIN_CARD_COUNT_INVALID", index, "cards"));
        if (item.Options.Any(x => x.Role != ListeningOptionRole.Card || string.IsNullOrWhiteSpace(x.Text) || CountWords(x.Text) > 10))
            errors.Add(new("CHAIN_CARD_TEXT_TOO_LONG", index, "cards.text"));
        if (HasDuplicateText(item))
            errors.Add(new("CHAIN_CARD_DUPLICATE", index, "cards.text"));
        if (item.Options.Any(x => string.IsNullOrWhiteSpace(x.Feedback)))
            errors.Add(new("CHAIN_CARD_FEEDBACK_MISSING", index, "cards.feedback"));
        if (!chain.Select(x => x.CorrectOrder).SequenceEqual(new int?[] { 1, 2, 3 }) || item.Options.Any(x => !x.IsMatch && x.CorrectOrder.HasValue))
            errors.Add(new("CHAIN_ORDER_INVALID", index, "order"));
        var priorEnd = prior?.End ?? 0;
        var quoteInvalid = false;
        var feedbackInvalid = false;
        foreach (var card in chain)
        {
            // Mỗi thẻ chuỗi phải có câu trích nằm sau mắt xích trước và trước điểm neo.
            var span = ListeningInteractionMapper.FindQuote(context.Content, card.SourceQuote, priorEnd, limit);
            quoteInvalid |= span is null;
            feedbackInvalid |= card.Feedback?.TrimStart().StartsWith("Vì", StringComparison.OrdinalIgnoreCase) != true ||
                !card.Feedback.Contains("nên", StringComparison.OrdinalIgnoreCase);
            if (span is { } found) priorEnd = found.End;
        }
        if (quoteInvalid) errors.Add(new("CHAIN_QUOTE_ORDER_INVALID", index, "sourceQuote"));
        if (feedbackInvalid) errors.Add(new("CHAIN_FEEDBACK_INVALID", index, "feedback"));
    }

    private static void ValidateParallelTracks(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var nodes = item.Options.Where(x => x.Role == ListeningOptionRole.Node).ToArray();
        var cards = item.Options.Where(x => x.Role == ListeningOptionRole.Card).ToArray();
        var layout = ParallelTracksDefinition.TryParse(item.LayoutJson);
        // Bố cục sai thì không thể kiểm tiếp các sự kiện, nên dừng sớm như trước.
        if (nodes.Length + cards.Length != item.Options.Count || layout?.IsValid(nodes.Length, cards.Length) != true)
        { errors.Add(new("TRACKS_LAYOUT_INVALID", index, "layout")); return; }
        if (nodes.Select(x => Normalize(x.Text)).Distinct().Count() != 2 ||
            nodes.Any(x => string.IsNullOrWhiteSpace(x.ImageDescription) || !AppearsBefore(context.Content, x.Text, item.AnchorOffset)))
            errors.Add(new("TRACKS_SUBJECTS_INVALID", index, "subjects"));
        if (cards.Any(x => string.IsNullOrWhiteSpace(x.Text) || CountWords(x.Text) > 12)) errors.Add(new("TRACKS_CARD_TEXT_TOO_LONG", index, "cards.text"));
        if (cards.Select(x => Normalize(x.Text)).Distinct().Count() != cards.Length) errors.Add(new("TRACKS_CARD_DUPLICATE", index, "cards.text"));
        if (cards.Any(x => string.IsNullOrWhiteSpace(x.Feedback))) errors.Add(new("TRACKS_CARD_FEEDBACK_MISSING", index, "cards.feedback"));
        if (cards.Any(x => string.IsNullOrWhiteSpace(x.SourceQuote) || PositionBefore(context.Content, x.SourceQuote, item.AnchorOffset) < 0))
            errors.Add(new("TRACKS_CARD_QUOTE_INVALID", index, "cards.sourceQuote"));
        if (!layout.CrossExplanation.TrimStart().StartsWith("Vì", StringComparison.OrdinalIgnoreCase) || !layout.CrossExplanation.Contains("nên", StringComparison.OrdinalIgnoreCase))
            errors.Add(new("TRACKS_CROSS_EXPLANATION_INVALID", index, "crossExplanation"));
        var eventInvalid = false;
        foreach (var track in layout.Tracks)
        foreach (var entry in track.Events)
        {
            var quote = entry.CardIndex is int card ? cards[card - 1].SourceQuote : entry.SourceQuote;
            eventInvalid |= string.IsNullOrWhiteSpace(quote) || PositionBefore(context.Content, quote, item.AnchorOffset) < 0 ||
                !LearningArtifactGrounding.ContainsTerm(quote ?? "", nodes[track.NodeIndex - 1].Text);
        }
        if (eventInvalid) errors.Add(new("TRACKS_EVENT_QUOTE_INVALID", index, "layout.events"));
    }
}
