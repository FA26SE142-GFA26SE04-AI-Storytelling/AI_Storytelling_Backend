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
        if (facts.Length is < 3 or > 4 || facts.Any(x => CountWords(x.Text) > 12 || x.IsMatch || x.CorrectOrder.HasValue ||
                string.IsNullOrWhiteSpace(x.SourceQuote) || PositionBefore(context.Content, x.SourceQuote, item.AnchorOffset) < 0) ||
            PuzzleLayout.TryParse(item.LayoutJson)?.IsValid(facts.Length) != true)
            errors.Add(new("PUZZLE_FACTS_INVALID", index, "facts"));
        if (facts.Length + answers.Length != item.Options.Count || answers.Length is < 3 or > 4 ||
            answers.Any(x => CountWords(x.Text) > 6) || HasDuplicateText(item)) errors.Add(new("OPTION_COUNT_INVALID", index, "answers"));
        if (answers.Count(x => x.IsMatch) != 1) errors.Add(new("MATCH_RULE_INVALID", index, "answers"));
        if (string.IsNullOrWhiteSpace(item.Prompt) || !item.Prompt.TrimEnd().EndsWith('?') || string.IsNullOrWhiteSpace(item.Explanation))
            errors.Add(new("SCHEMA_INVALID", index, "question"));
    }

    private static void ValidateCompareTable(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var nodes = item.Options.Where(x => x.Role == ListeningOptionRole.Node).ToArray();
        var cards = item.Options.Where(x => x.Role == ListeningOptionRole.Card).ToArray();
        var invalid = nodes.Length != 2 || cards.Length is < 6 or > 8 || nodes.Length + cards.Length != item.Options.Count ||
            nodes.Select(x => Normalize(x.Text)).Distinct().Count() != 2 || cards.Select(x => Normalize(x.Text)).Distinct().Count() != cards.Length ||
            nodes.Any(x => string.IsNullOrWhiteSpace(x.ImageDescription) || !AppearsBefore(context.Content, x.Text, item.AnchorOffset)) ||
            !cards.Select(x => x.CorrectOrder).Distinct().Order().SequenceEqual(new int?[] { 1, 2, 3 });
        foreach (var card in cards)
        {
            invalid |= card.CorrectOrder is not (1 or 2 or 3) || CountWords(card.Text) > 10 || string.IsNullOrWhiteSpace(card.Feedback) ||
                string.IsNullOrWhiteSpace(card.SourceQuote) || PositionBefore(context.Content, card.SourceQuote, item.AnchorOffset) < 0;
            if (nodes.Length == 2 && card.CorrectOrder is 1 or 3)
                invalid |= !LearningArtifactGrounding.ContainsTerm(card.SourceQuote ?? "", nodes[card.CorrectOrder == 1 ? 0 : 1].Text);
        }
        if (invalid) errors.Add(new("COMPARE_TABLE_INVALID", index, "cards"));
    }

    private static void ValidateProblemPlan(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var orders = SentenceOrders.Parse(item.AcceptedOrdersJson);
        var feasible = item.Options.Select((x, i) => (x, i)).Where(x => x.x.IsMatch).Select(x => x.i + 1).ToHashSet();
        if (string.IsNullOrWhiteSpace(item.Prompt) || CountWords(item.Prompt) > 50 ||
            !LearningArtifactGrounding.HasRelevantTerm(item.Prompt, context.GroundingSource) ||
            item.Options.Count != 6 || item.Options.Any(x => x.Role != ListeningOptionRole.Card || CountWords(x.Text) > 10) ||
            HasDuplicateText(item) || feasible.Count is < 4 or > 5 || orders is not { Count: >= 1 and <= 3 } ||
            orders.Any(order => order is null || order.Count is < 3 or > 4 || order.Distinct().Count() != order.Count ||
                !PlanGrader.Grade([order], feasible, order).Valid) ||
            orders.Select(order => string.Join(',', order)).Distinct().Count() != orders.Count)
            errors.Add(new("PLAN_INVALID", index, "acceptedOrders"));
        if (item.Options.Any(x => string.IsNullOrWhiteSpace(x.Feedback) || string.IsNullOrWhiteSpace(x.Counterpoint)))
            errors.Add(new("TWO_SIDES_MISSING", index, "cards"));
    }

    private static void ValidateConsequenceChain(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var chain = item.Options.Where(x => x.IsMatch).OrderBy(x => x.CorrectOrder).ToArray();
        var prior = PositionBefore(context.Content, item.SourceQuote ?? "", item.AnchorOffset);
        var invalid = string.IsNullOrWhiteSpace(item.SourceQuote) || prior < 0 || item.Options.Count is < 5 or > 6 ||
            item.Options.Any(x => x.Role != ListeningOptionRole.Card || string.IsNullOrWhiteSpace(x.Feedback) || CountWords(x.Text) > 10) ||
            HasDuplicateText(item) || !chain.Select(x => x.CorrectOrder).SequenceEqual(new int?[] { 1, 2, 3 }) ||
            item.Options.Any(x => !x.IsMatch && x.CorrectOrder.HasValue);
        var priorEnd = prior + (item.SourceQuote?.Length ?? 0);
        foreach (var card in chain)
        {
            var at = PositionBefore(context.Content, card.SourceQuote ?? "", item.AnchorOffset);
            invalid |= string.IsNullOrWhiteSpace(card.SourceQuote) || at < priorEnd ||
                card.Feedback?.TrimStart().StartsWith("Vì", StringComparison.OrdinalIgnoreCase) != true ||
                !card.Feedback.Contains("nên", StringComparison.OrdinalIgnoreCase);
            priorEnd = at + (card.SourceQuote?.Length ?? 0);
        }
        if (invalid) errors.Add(new("CHAIN_INVALID", index, "cards"));
    }

    private static void ValidateParallelTracks(ListeningInteractionDraft item, int index, ListeningRuleContext context, List<ListeningValidationError> errors)
    {
        var nodes = item.Options.Where(x => x.Role == ListeningOptionRole.Node).ToArray();
        var cards = item.Options.Where(x => x.Role == ListeningOptionRole.Card).ToArray();
        var layout = ParallelTracksDefinition.TryParse(item.LayoutJson);
        if (nodes.Length + cards.Length != item.Options.Count || layout?.IsValid(nodes.Length, cards.Length) != true)
        { errors.Add(new("TRACKS_INVALID", index, "layout")); return; }
        var invalid = nodes.Any(x => string.IsNullOrWhiteSpace(x.ImageDescription) || !AppearsBefore(context.Content, x.Text, item.AnchorOffset)) ||
            nodes.Select(x => Normalize(x.Text)).Distinct().Count() != 2 || cards.Select(x => Normalize(x.Text)).Distinct().Count() != cards.Length ||
            cards.Any(x => string.IsNullOrWhiteSpace(x.Feedback) || CountWords(x.Text) > 12 || string.IsNullOrWhiteSpace(x.SourceQuote) ||
                PositionBefore(context.Content, x.SourceQuote, item.AnchorOffset) < 0) ||
            !layout.CrossExplanation.TrimStart().StartsWith("Vì", StringComparison.OrdinalIgnoreCase) || !layout.CrossExplanation.Contains("nên", StringComparison.OrdinalIgnoreCase);
        foreach (var track in layout.Tracks)
        foreach (var entry in track.Events)
        {
            var quote = entry.CardIndex is int card ? cards[card - 1].SourceQuote : entry.SourceQuote;
            invalid |= string.IsNullOrWhiteSpace(quote) || PositionBefore(context.Content, quote, item.AnchorOffset) < 0 ||
                !LearningArtifactGrounding.ContainsTerm(quote ?? "", nodes[track.NodeIndex - 1].Text);
        }
        if (invalid) errors.Add(new("TRACKS_INVALID", index, "layout"));
    }
}
