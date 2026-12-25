using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public partial class ChildListeningService
{
    private async Task<ListeningAttemptResultDto> AnswerAge10Async(ListeningContext context,
        SubmitListeningAttemptRequestDto request, CancellationToken ct)
    {
        var placements = ValidateAge10Answer(context, request);
        var finished = context.Attempts.Any(a => a.IsMatch == true) || context.Attempts.Count >= ChildListeningContent.MaxChoiceAttempts;
        if (finished)
        {
            var previous = Age10Result(context, context.Attempts[^1], context.Attempts.Count);
            await SignAsync(previous, context.Assets, ct);
            return previous;
        }
        var interaction = context.Interaction;
        if (context.Attempts.Count > 0 && interaction.Type is ListeningInteractionType.CompareTable or
            ListeningInteractionType.ConsequenceChain or ListeningInteractionType.ParallelTracks)
        {
            var old = ReadAge10Placements(context.Attempts[^1]);
            var oldGrades = Age10PlacementGrades(context, old);
            if (old.Any(value => oldGrades.GetValueOrDefault(PlacementIdentity(interaction.Type, value)) &&
                !placements.Any(next => PlacementIdentity(interaction.Type, next) == PlacementIdentity(interaction.Type, value) &&
                    next.SlotKey == value.SlotKey && next.CardOptionId == value.CardOptionId)))
                throw new BadRequestException(AnswerInvalidCode);
        }
        var attempt = new ListeningInteractionAttempt
        {
            ReadingSessionId = context.Session.Id, ChildProfileId = context.Session.ChildProfileId,
            ListeningInteractionId = interaction.Id, AttemptedAt = DateTime.UtcNow,
            IsRedo = context.HasEarlierRound
        };
        if (interaction.Type == ListeningInteractionType.LogicPuzzle)
        {
            var chosen = context.Options.Single(o => o.Id == request.OptionId);
            attempt.SelectedOptionId = chosen.Id;
            attempt.IsMatch = chosen.IsMatch;
        }
        else
        {
            attempt.AnswerText = JsonSerializer.Serialize(placements);
            attempt.OrderedOptionIdsJson = JsonSerializer.Serialize(placements.OrderBy(p => SlotNumber(p.SlotKey!)).Select(p => p.CardOptionId));
            attempt.IsMatch = interaction.Type == ListeningInteractionType.ProblemPlan
                ? GradePlan(context, placements).Valid : Age10PlacementGrades(context, placements).Values.All(x => x);
        }
        await _unitOfWork.Repository<ListeningInteractionAttempt>().AddAsync(attempt, ct);
        var result = Age10Result(context, attempt, context.Attempts.Count + 1);
        await SignAsync(result, context.Assets, ct);
        return result;
    }

    private static string PlacementIdentity(ListeningInteractionType type, PlacementDto placement) =>
        type == ListeningInteractionType.CompareTable ? placement.CardOptionId.ToString(System.Globalization.CultureInfo.InvariantCulture) : placement.SlotKey!;

    private static int SlotNumber(string key) => int.TryParse(key.AsSpan(key.LastIndexOf(':') + 1), out var value) ? value : 0;

    private static IReadOnlyList<PlacementDto> ValidateAge10Answer(ListeningContext context, SubmitListeningAttemptRequestDto request)
    {
        if (request.Answer is not null || request.OrderedOptionIds is not null || request.X.HasValue || request.Y.HasValue ||
            request.Truth.HasValue || request.TargetOptionId.HasValue || request.Speaker is not null || request.Verdict is not null ||
            request.ReasonOptionId.HasValue || request.FreeText is not null || request.FreeVoice || request.SentenceIndex.HasValue || request.KeptOptionIds is not null)
            throw new BadRequestException(AnswerInvalidCode);
        if (context.Interaction.Type == ListeningInteractionType.LogicPuzzle)
        {
            if (request.Placements is not null || !context.Options.Any(o => o.Id == request.OptionId && o.Role == ListeningOptionRole.None))
                throw new BadRequestException(AnswerInvalidCode);
            return [];
        }
        var values = request.Placements;
        var cards = Age10Cards(context);
        if (request.OptionId.HasValue || values is null || values.Count == 0 ||
            values.Any(p => p is null || string.IsNullOrWhiteSpace(p.SlotKey) || p.EdgeIndex != 0 || cards.All(c => c.Id != p.CardOptionId)) ||
            values.Select(p => p.CardOptionId).Distinct().Count() != values.Count)
            throw new BadRequestException(AnswerInvalidCode);
        bool valid;
        if (context.Interaction.Type == ListeningInteractionType.CompareTable)
            valid = values.Count == cards.Length && values.All(p => p.SlotKey is "column:1" or "column:2" or "column:3");
        else if (context.Interaction.Type == ListeningInteractionType.ParallelTracks)
            valid = values.Select(p => p.SlotKey).Order().SequenceEqual(
                ParallelTracksDefinition.TryParse(context.Interaction.LayoutJson)!.CorrectCards.Keys.Order());
        else
        {
            var lengths = context.Interaction.Type == ListeningInteractionType.ConsequenceChain ? new[] { 3 }
                : SentenceOrders.Parse(context.Interaction.AcceptedOrdersJson)!.Select(order => order.Count).Distinct().ToArray();
            valid = lengths.Contains(values.Count) && values.Select(p => p.SlotKey).Order().SequenceEqual(
                Enumerable.Range(1, values.Count).Select(i => $"slot:{i}").Order());
        }
        if (!valid) throw new BadRequestException(AnswerInvalidCode);
        return values;
    }

    private static ListeningInteractionOption[] Age10Cards(ListeningContext context) => Age10Cards(context.Options);

    private static ListeningInteractionOption[] Age10Cards(IReadOnlyList<ListeningInteractionOption> options) =>
        options.Where(o => o.Role == ListeningOptionRole.Card).OrderBy(o => o.SortOrder).ToArray();

    /// <summary>
    /// Lần thử gần nhất của bé ở các loại ghép thẻ, kèm đúng/sai từng ô (cùng cách chấm như lúc trả lời),
    /// để content khoá lại các ô đã đúng khi bé mở lại giữa chừng.
    /// </summary>
    internal static ReadingPreviousAttemptDto? PreviousAttemptFor(ListeningInteraction interaction,
        IReadOnlyList<ListeningInteractionOption> options, IReadOnlyList<ListeningInteractionAttempt> attempts)
    {
        if (attempts.Count == 0 || interaction.Type is not (ListeningInteractionType.RelationshipMap or ListeningInteractionType.CompareTable
            or ListeningInteractionType.ConsequenceChain or ListeningInteractionType.ParallelTracks)) return null;
        var placements = ReadAge10Placements(attempts[^1]);
        if (placements.Count == 0) return null;
        Func<PlacementDto, bool> matched;
        if (interaction.Type == ListeningInteractionType.RelationshipMap)
        {
            var map = RelationMap.TryParse(interaction.RelationsJson);
            if (map is null) return null;
            var cards = options.Where(option => option.Role == ListeningOptionRole.Card).ToArray();
            var grades = map.Grade(placements.ToDictionary(value => value.EdgeIndex,
                value => Array.FindIndex(cards, card => card.Id == value.CardOptionId)));
            matched = value => grades[value.EdgeIndex];
        }
        else
        {
            var grades = Age10PlacementGrades(interaction, options, placements);
            matched = value => grades.GetValueOrDefault(PlacementIdentity(interaction.Type, value));
        }
        return new ReadingPreviousAttemptDto(attempts.Count, placements
            .Select(value => new ReadingPlacementResultDto(value.EdgeIndex, value.SlotKey, value.CardOptionId, matched(value))).ToList());
    }

    private static IReadOnlyList<PlacementDto> ReadAge10Placements(ListeningInteractionAttempt attempt) =>
        JsonSerializer.Deserialize<List<PlacementDto>>(attempt.AnswerText ?? "[]") ?? [];

    private static PlanGrade GradePlan(ListeningContext context, IReadOnlyList<PlacementDto> placements)
    {
        var cards = Age10Cards(context);
        var chosen = placements.OrderBy(p => SlotNumber(p.SlotKey!)).Select(p => Array.FindIndex(cards, card => card.Id == p.CardOptionId) + 1).ToArray();
        return PlanGrader.Grade(SentenceOrders.Parse(context.Interaction.AcceptedOrdersJson)!,
            cards.Select((card, index) => (card, index)).Where(x => x.card.IsMatch).Select(x => x.index + 1).ToHashSet(), chosen);
    }

    private static IReadOnlyDictionary<string, bool> Age10PlacementGrades(ListeningContext context, IReadOnlyList<PlacementDto> placements) =>
        Age10PlacementGrades(context.Interaction, context.Options, placements);

    private static IReadOnlyDictionary<string, bool> Age10PlacementGrades(ListeningInteraction interaction,
        IReadOnlyList<ListeningInteractionOption> options, IReadOnlyList<PlacementDto> placements)
    {
        var cards = Age10Cards(options);
        if (interaction.Type == ListeningInteractionType.CompareTable)
        {
            var grades = CompareGrader.Grade(cards.ToDictionary(c => c.Id, c => c.CorrectOrder!.Value),
                placements.ToDictionary(p => p.CardOptionId, p => SlotNumber(p.SlotKey!)));
            return grades.ToDictionary(x => x.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), x => x.Value);
        }
        if (interaction.Type == ListeningInteractionType.ConsequenceChain)
        {
            var ordered = placements.OrderBy(p => SlotNumber(p.SlotKey!)).ToArray();
            var grade = ChainGrader.Grade(cards.Where(c => c.IsMatch).ToDictionary(c => c.Id, c => c.CorrectOrder!.Value), ordered.Select(p => p.CardOptionId).ToArray());
            return ordered.Select((p, index) => (p, index)).ToDictionary(x => x.p.SlotKey!, x => grade[x.index]);
        }
        return ParallelTracksDefinition.TryParse(interaction.LayoutJson)!.Grade(placements.ToDictionary(p => p.SlotKey!,
            p => Array.FindIndex(cards, card => card.Id == p.CardOptionId) + 1));
    }

    private static ListeningAttemptResultDto Age10Result(ListeningContext context, ListeningInteractionAttempt attempt, int count)
    {
        var interaction = context.Interaction;
        var matched = attempt.IsMatch == true;
        var revealed = !matched && count >= ChildListeningContent.MaxChoiceAttempts;
        var result = new ListeningAttemptResultDto
        {
            InteractionId = interaction.Id, Type = interaction.Type.ToString(), OptionId = attempt.SelectedOptionId,
            Matched = matched, Completed = matched || revealed, CanRetry = !matched && !revealed, Revealed = revealed,
            Feedback = matched ? interaction.MatchFeedback : revealed ? interaction.NoMatchFeedback : ListeningAudioParts.FixedLine(ListeningAudioParts.RetryTry),
            FeedbackAudioUrl = Audio(context, matched ? ListeningAudioParts.Match : revealed ? ListeningAudioParts.NoMatch : ListeningAudioParts.RetryTry)
        };
        string? CardAudio(int id, string key) => ListeningMediaRequirements.FindAudio(context.Assets, interaction.Id, id, key)?.Url;
        if (interaction.Type == ListeningInteractionType.LogicPuzzle)
        {
            if (result.Completed)
            {
                var facts = context.Options.Where(o => o.Role == ListeningOptionRole.Fact).ToArray();
                result.UsedFactOptionIds = PuzzleLayout.TryParse(interaction.LayoutJson)!.UsedFacts.Select(index => facts[index - 1].Id).ToList();
                result.Explanation = interaction.Explanation;
                result.ExplanationAudioUrl = Audio(context, ListeningAudioParts.Explanation);
            }
            if (revealed) result.CorrectOptionId = context.Options.Single(o => o.Role == ListeningOptionRole.None && o.IsMatch).Id;
            return result;
        }
        var placements = ReadAge10Placements(attempt);
        var cards = Age10Cards(context);
        if (interaction.Type == ListeningInteractionType.ProblemPlan)
        {
            var grade = GradePlan(context, placements);
            result.Valid = grade.Valid;
            result.InfeasibleOptionIds = grade.InfeasibleCards.Select(i => cards[i - 1].Id).ToList();
            result.FirstDivergence = grade.FirstDivergence;
            if (result.Completed)
                result.PlanSteps = placements.OrderBy(p => SlotNumber(p.SlotKey!)).Select(p =>
                {
                    var card = cards.Single(c => c.Id == p.CardOptionId);
                    return new PlanStepResultDto(card.Id, card.Feedback!, card.Counterpoint!, CardAudio(card.Id, ListeningAudioParts.Positive), CardAudio(card.Id, ListeningAudioParts.Limitation));
                }).ToList();
            if (revealed) result.ModelPlanOptionIds = PlanGrader.Model(SentenceOrders.Parse(interaction.AcceptedOrdersJson)!).Select(i => cards[i - 1].Id).ToList();
            return result;
        }
        var grades = Age10PlacementGrades(context, placements);
        if (interaction.Type == ListeningInteractionType.CompareTable)
        {
            result.CardResults = cards.Select(card => new CardResultDto(card.Id, grades[card.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                result.Completed ? card.Feedback : null, result.Completed ? CardAudio(card.Id, ListeningAudioParts.Feedback) : null,
                revealed ? card.CorrectOrder : null)).ToList();
            if (revealed) result.ModelPlacements = cards.Select(card => new PlacementDto(0, card.Id) { SlotKey = $"column:{card.CorrectOrder}" }).ToList();
        }
        else
        {
            var slots = placements.Select(p => new SlotResultDto(p.SlotKey!, p.CardOptionId, grades[p.SlotKey!],
                result.Completed ? cards.Single(c => c.Id == p.CardOptionId).Feedback : grades[p.SlotKey!] ? null : result.Feedback,
                result.Completed ? CardAudio(p.CardOptionId, ListeningAudioParts.Feedback) : grades[p.SlotKey!] ? null : result.FeedbackAudioUrl)).ToList();
            if (interaction.Type == ListeningInteractionType.ConsequenceChain)
            {
                result.LinkResults = slots;
                if (result.Completed)
                {
                    result.ChainSentences = cards.Where(c => c.IsMatch).OrderBy(c => c.CorrectOrder).Select(card => new ChainSentenceDto
                        { EffectOptionId = card.Id, Text = card.Feedback!, AudioUrl = CardAudio(card.Id, ListeningAudioParts.Feedback) }).ToList();
                    result.DistractorExplanations = cards.Where(c => !c.IsMatch).Select(card =>
                        new EditorExplanationDto(card.Id, card.Feedback!, CardAudio(card.Id, ListeningAudioParts.Feedback))).ToList();
                }
                if (revealed) result.ModelPlacements = cards.Where(c => c.IsMatch).OrderBy(c => c.CorrectOrder)
                    .Select(card => new PlacementDto(0, card.Id) { SlotKey = $"slot:{card.CorrectOrder}" }).ToList();
            }
            else
            {
                result.SlotResults = slots;
                var layout = ParallelTracksDefinition.TryParse(interaction.LayoutJson)!;
                if (result.Completed)
                {
                    result.CrossExplanation = layout.CrossExplanation;
                    result.CrossExplanationAudioUrl = Audio(context, ListeningAudioParts.Explanation);
                    result.CrossLinks = layout.CrossLinks.Select(link => new ReadingCrossLinkDto(link.FromRow, link.ToRow)).ToList();
                }
                if (revealed) result.ModelPlacements = layout.CorrectCards.Select(pair => new PlacementDto(0, cards[pair.Value - 1].Id) { SlotKey = pair.Key }).ToList();
            }
        }
        return result;
    }
}
