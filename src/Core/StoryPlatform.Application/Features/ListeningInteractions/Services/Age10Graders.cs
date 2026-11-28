namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

public sealed record PlanGrade(bool Valid, IReadOnlyList<int> InfeasibleCards, int? FirstDivergence);

public static class PlanGrader
{
    public static PlanGrade Grade(IReadOnlyList<IReadOnlyList<int>> accepted, IReadOnlySet<int> feasible, IReadOnlyList<int> chosen)
    {
        int? divergence = null;
        for (var i = 0; i < chosen.Count; i++)
            if (!accepted.Any(order => order.Count > i && order.Take(i + 1).SequenceEqual(chosen.Take(i + 1))))
            { divergence = i; break; }
        var infeasible = chosen.Where(card => !feasible.Contains(card)).Distinct().ToArray();
        return new(infeasible.Length == 0 && chosen.Distinct().Count() == chosen.Count &&
            accepted.Any(order => order.SequenceEqual(chosen)), infeasible, divergence);
    }

    public static IReadOnlyList<int> Model(IReadOnlyList<IReadOnlyList<int>> accepted) => accepted.FirstOrDefault() ?? [];
}

public static class ChainGrader
{
    public static IReadOnlyList<bool> Grade(IReadOnlyDictionary<int, int> chainOrderByCard, IReadOnlyList<int> placedCards) =>
        placedCards.Select((card, index) => chainOrderByCard.TryGetValue(card, out var position) && position == index + 1).ToArray();
}

public static class CompareGrader
{
    public static IReadOnlyDictionary<int, bool> Grade(IReadOnlyDictionary<int, int> columnByCard, IReadOnlyDictionary<int, int> placedColumnByCard) =>
        columnByCard.ToDictionary(x => x.Key, x => placedColumnByCard.TryGetValue(x.Key, out var column) && x.Value == column);
}
