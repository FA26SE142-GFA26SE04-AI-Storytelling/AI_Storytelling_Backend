using StoryPlatform.Application.Features.ListeningInteractions.Services;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class Age10PureFunctionsTests
{
    [Fact]
    public void Plans_RequireCompleteDistinctFeasibleOrder_AndReportPrefixDivergence()
    {
        IReadOnlyList<IReadOnlyList<int>> accepted = [new[] { 1, 2, 3 }, new[] { 1, 3, 4 }];
        var feasible = new HashSet<int> { 1, 2, 3, 4 };
        Assert.True(PlanGrader.Grade(accepted, feasible, [1, 3, 4]).Valid);
        Assert.False(PlanGrader.Grade(accepted, feasible, [1, 3]).Valid);
        Assert.Null(PlanGrader.Grade(accepted, feasible, [1, 3]).FirstDivergence);
        Assert.Equal(1, PlanGrader.Grade(accepted, feasible, [1, 4, 3]).FirstDivergence);
        Assert.Equal(0, PlanGrader.Grade(accepted, feasible, [2, 1, 3]).FirstDivergence);
        Assert.Equal(new[] { 6 }, PlanGrader.Grade(accepted, feasible, [1, 6, 3]).InfeasibleCards);
        Assert.False(PlanGrader.Grade(accepted, feasible, [1, 2, 3, 4]).Valid);
        Assert.False(PlanGrader.Grade(accepted, feasible, [1, 1, 3]).Valid);
        Assert.Equal(accepted[0], PlanGrader.Model(accepted));
    }

    [Fact]
    public void Chains_GradeEachSlot_AndDistractorsNeverMatch()
    {
        var chain = new Dictionary<int, int> { [10] = 1, [20] = 2, [30] = 3 };
        Assert.Equal(new[] { true, true, true }, ChainGrader.Grade(chain, [10, 20, 30]));
        Assert.Equal(new[] { false, false, true }, ChainGrader.Grade(chain, [20, 10, 30]));
        Assert.Equal(new[] { true, false, true }, ChainGrader.Grade(chain, [10, 40, 30]));
    }

    [Fact]
    public void Compare_GradesUnplacedAndIncorrectCards()
    {
        var grades = CompareGrader.Grade(new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 },
            new Dictionary<int, int> { [1] = 1, [2] = 3 });
        Assert.True(grades[1]); Assert.False(grades[2]); Assert.False(grades[3]);
    }

    [Theory]
    [InlineData("broken")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Puzzle_RejectsMalformedJson(string json) => Assert.Null(PuzzleLayout.TryParse(json));

    [Fact]
    public void Puzzle_RequiresAtLeastTwoDistinctFactReferences()
    {
        Assert.True(new PuzzleLayout([1, 3]).IsValid(3));
        Assert.False(new PuzzleLayout([1]).IsValid(3));
        Assert.False(new PuzzleLayout([1, 1]).IsValid(3));
        Assert.False(new PuzzleLayout([0, 2]).IsValid(3));
        Assert.False(new PuzzleLayout([1, 5]).IsValid(4));
        Assert.False(new PuzzleLayout(null!).IsValid(3));
    }

    public static ParallelTracksDefinition Layout() => new(
        [new(1, [new(1, "Lan đến bến.", null), new(2, null, 1), new(3, "Lan lấy dây.", null), new(4, null, 2), new(5, "Lan về nhà.", null)]),
         new(2, [new(1, "Minh đến bến.", null), new(2, null, 3), new(3, "Minh lấy ván.", null), new(4, null, 4), new(5, "Minh về nhà.", null)])],
        5, "Vì Lan giúp nên Minh qua được suối.", [new(1, 2)]);

    [Fact]
    public void Tracks_ValidateShapeUniqueCardsAndGradeEverySlot()
    {
        var layout = Layout();
        Assert.True(layout.IsValid(2, 6));
        Assert.False(layout.IsValid(2, 5));
        Assert.False((layout with { MeetingCardIndex = 1 }).IsValid(2, 6));
        Assert.False((layout with { MeetingCardIndex = 8 }).IsValid(2, 6));
        Assert.False((layout with { Tracks = [layout.Tracks[0]] }).IsValid(2, 6));
        Assert.False((layout with { Tracks = [layout.Tracks[0] with { Events = [new(1, "Lan đến.", null)] }, layout.Tracks[1]] }).IsValid(2, 6));
        var chosen = layout.CorrectCards.ToDictionary(x => x.Key, x => x.Value);
        Assert.All(layout.Grade(chosen).Values, value => Assert.True(value));
        chosen["meet"] = 6;
        Assert.False(layout.Grade(chosen)["meet"]);
        Assert.Equal(4, layout.Grade(chosen).Values.Count(x => x));
    }
}
