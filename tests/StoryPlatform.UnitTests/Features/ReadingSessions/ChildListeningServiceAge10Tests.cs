using System.Text.Json;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class ChildListeningServiceAge10Tests
{
    private readonly ReadingHarness _h = new();
    private readonly ReadingSession _session;
    private readonly StoryScene _scene;
    public ChildListeningServiceAge10Tests()
    {
        _session = _h.AddSession();
        _h.Children.Single(x => x.Id == ReadingHarness.Child).Age = 10;
        _scene = _h.AddScene(0, Age10TestStory.Content);
    }

    private ListeningInteraction Add(T type)
    {
        var (interaction, options) = Age10TestStory.Entities(type);
        interaction.StoryVersionId = ReadingHarness.Version;
        interaction.StorySceneId = _scene.Id;
        _h.ListeningInteractions.Add(interaction);
        _h.ListeningOptions.AddRange(options);
        _h.AddListeningMedia(interaction);
        return interaction;
    }

    private ListeningInteractionOption[] Cards => _h.ListeningOptions.Where(o => o.Role == ListeningOptionRole.Card).OrderBy(o => o.SortOrder).ToArray();
    private static PlacementDto Place(string key, int id) => new(0, id) { SlotKey = key };
    private List<PlacementDto> Correct(ListeningInteraction interaction) => interaction.Type switch
    {
        T.CompareTable => Cards.Select(c => Place($"column:{c.CorrectOrder}", c.Id)).ToList(),
        T.ProblemPlan => SentenceOrders.Parse(interaction.AcceptedOrdersJson)![0].Select((card, i) => Place($"slot:{i + 1}", Cards[card - 1].Id)).ToList(),
        T.ConsequenceChain => Cards.Where(c => c.IsMatch).OrderBy(c => c.CorrectOrder).Select(c => Place($"slot:{c.CorrectOrder}", c.Id)).ToList(),
        T.ParallelTracks => ParallelTracksDefinition.TryParse(interaction.LayoutJson)!.CorrectCards.Select(p => Place(p.Key, Cards[p.Value - 1].Id)).ToList(),
        _ => []
    };

    private SubmitListeningAttemptRequestDto Answer(ListeningInteraction interaction, bool correct)
    {
        if (interaction.Type == T.LogicPuzzle) return new() { OptionId = _h.ListeningOptions.First(o => o.Role == ListeningOptionRole.None && o.IsMatch == correct).Id };
        var placements = Correct(interaction);
        if (!correct)
        {
            if (interaction.Type == T.CompareTable) placements[0] = Place("column:3", placements[0].CardOptionId);
            else if (interaction.Type == T.ProblemPlan) placements[0] = Place(placements[0].SlotKey!, Cards.First(c => !c.IsMatch).Id);
            else if (interaction.Type == T.ConsequenceChain) placements[0] = Place(placements[0].SlotKey!, Cards.First(c => !c.IsMatch).Id);
            else placements[^1] = Place("meet", Cards[^1].Id);
        }
        return new() { Placements = placements };
    }
    private Task<ListeningAttemptResultDto> Submit(ListeningInteraction interaction, SubmitListeningAttemptRequestDto request, IChildMediaUrlSigner? signer = null) =>
        new ChildListeningService(_h.UnitOfWork.Object, signer).SubmitAttemptAsync(ReadingHarness.Child, _session.Id, interaction.Id, request);

    [Theory]
    [InlineData(T.CompareTable)] [InlineData(T.ConsequenceChain)] [InlineData(T.ParallelTracks)]
    public async Task ReopenedContent_CarriesPreviousAttemptWithPerCellResults(T type)
    {
        var interaction = Add(type);
        Assert.Null(Reopen(interaction).PreviousAttempt);
        await Submit(interaction, Answer(interaction, false));

        var previous = Assert.IsType<ReadingPreviousAttemptDto>(Reopen(interaction).PreviousAttempt);
        Assert.Equal(1, previous.AttemptCount);
        Assert.Equal(Correct(interaction).Count, previous.Placements.Count);
        Assert.Contains(previous.Placements, p => !p.Matched);
        Assert.Contains(previous.Placements, p => p.Matched);
    }

    private ReadingInteractionDto Reopen(ListeningInteraction interaction) => ChildListeningContent.Build(_session.Id, 10, _h.Scenes, [],
        [interaction], _h.ListeningOptions, _h.Assets, _h.ListeningAttempts)[_scene.Id].Interaction;

    [Theory]
    [InlineData(T.LogicPuzzle)] [InlineData(T.CompareTable)] [InlineData(T.ProblemPlan)] [InlineData(T.ConsequenceChain)] [InlineData(T.ParallelTracks)]
    public async Task CorrectAnswer_CompletesAndReplaysWithoutAnotherAttempt(T type)
    {
        var interaction = Add(type);
        var result = await Submit(interaction, Answer(interaction, true));
        Assert.True(result.Completed); Assert.True(result.Matched); Assert.False(result.Revealed); Assert.False(result.CanRetry);
        var replay = await Submit(interaction, Answer(interaction, false));
        Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(replay));
        Assert.Single(_h.ListeningAttempts);
        if (type == T.LogicPuzzle) { Assert.NotEmpty(result.UsedFactOptionIds!); Assert.NotNull(result.ExplanationAudioUrl); }
        if (type == T.ProblemPlan) { Assert.True(result.Valid); Assert.Equal(4, result.PlanSteps!.Count); Assert.All(result.PlanSteps, p => Assert.NotNull(p.LimitationAudioUrl)); }
        if (type == T.ConsequenceChain) { Assert.Equal(3, result.ChainSentences!.Count); Assert.Equal(2, result.DistractorExplanations!.Count); }
        if (type == T.ParallelTracks) { Assert.NotNull(result.CrossExplanation); Assert.NotEmpty(result.CrossLinks!); }
    }

    [Theory]
    [InlineData(T.LogicPuzzle)] [InlineData(T.CompareTable)] [InlineData(T.ProblemPlan)] [InlineData(T.ConsequenceChain)] [InlineData(T.ParallelTracks)]
    public async Task TwoUnmatchedAttempts_RevealOnlyAfterSecondAttempt(T type)
    {
        var interaction = Add(type);
        var first = await Submit(interaction, Answer(interaction, false));
        Assert.True(first.CanRetry); Assert.False(first.Completed); Assert.False(first.Revealed);
        Assert.Null(first.UsedFactOptionIds); Assert.Null(first.CorrectOptionId); Assert.Null(first.ModelPlacements);
        Assert.Null(first.ModelPlanOptionIds); Assert.Null(first.PlanSteps); Assert.Null(first.CrossExplanation); Assert.Null(first.ChainSentences);
        if (first.CardResults is not null) Assert.All(first.CardResults, r => { Assert.Null(r.CorrectColumn); Assert.Null(r.Feedback); });
        var last = await Submit(interaction, Answer(interaction, false));
        Assert.True(last.Revealed); Assert.True(last.Completed); Assert.False(last.CanRetry);
        Assert.Equal(2, _h.ListeningAttempts.Count);
        if (type == T.LogicPuzzle) { Assert.NotNull(last.CorrectOptionId); Assert.NotEmpty(last.UsedFactOptionIds!); }
        if (type == T.ProblemPlan) Assert.Equal(4, last.ModelPlanOptionIds!.Count);
        if (type is T.CompareTable or T.ConsequenceChain or T.ParallelTracks) Assert.NotEmpty(last.ModelPlacements!);
    }

    [Theory]
    [InlineData(T.CompareTable)] [InlineData(T.ConsequenceChain)] [InlineData(T.ParallelTracks)]
    public async Task Retry_KeepsSuccessfulComponentsFixed(T type)
    {
        var interaction = Add(type);
        await Submit(interaction, Answer(interaction, false));
        var correct = Correct(interaction);
        var tampered = correct.ToList();
        if (type == T.CompareTable) tampered[1] = Place("column:2", tampered[1].CardOptionId);
        else (tampered[1], tampered[2]) = (Place(tampered[1].SlotKey!, tampered[2].CardOptionId), Place(tampered[2].SlotKey!, tampered[1].CardOptionId));
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { Placements = tampered }));
        Assert.Single(_h.ListeningAttempts);
        var second = await Submit(interaction, new() { Placements = correct });
        Assert.True(second.Matched); Assert.True(second.Completed);
    }

    [Fact]
    public async Task Plan_AcceptsTheAlternativeFeasiblePlan()
    {
        var interaction = Add(T.ProblemPlan);
        var alternative = SentenceOrders.Parse(interaction.AcceptedOrdersJson)![1].Select((c, i) => Place($"slot:{i + 1}", Cards[c - 1].Id)).ToList();
        var result = await Submit(interaction, new() { Placements = alternative });
        Assert.True(result.Valid); Assert.Null(result.FirstDivergence); Assert.Empty(result.InfeasibleOptionIds!);
    }

    [Theory]
    [InlineData(T.CompareTable)] [InlineData(T.ProblemPlan)] [InlineData(T.ConsequenceChain)] [InlineData(T.ParallelTracks)]
    public async Task Placements_RejectMissingDuplicateForeignAndUnknownSlot_EvenAfterCompletion(T type)
    {
        var interaction = Add(type);
        var values = Correct(interaction);
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { Placements = values.Take(values.Count - 1).ToList() }));
        var duplicate = values.ToList(); duplicate[0] = Place(duplicate[0].SlotKey!, duplicate[1].CardOptionId);
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { Placements = duplicate }));
        var foreign = values.ToList(); foreign[0] = Place(foreign[0].SlotKey!, 987654);
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { Placements = foreign }));
        var unknown = values.ToList(); unknown[0] = Place("unknown", unknown[0].CardOptionId);
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { Placements = unknown }));
        Assert.Empty(_h.ListeningAttempts);
        await Submit(interaction, new() { Placements = values });
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { Placements = foreign }));
        Assert.Single(_h.ListeningAttempts);
    }

    [Fact]
    public async Task Puzzle_RejectsFactsAsAnswers_AndMalformedReplay()
    {
        var interaction = Add(T.LogicPuzzle);
        var fact = _h.ListeningOptions.First(o => o.Role == ListeningOptionRole.Fact);
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { OptionId = fact.Id }));
        await Submit(interaction, Answer(interaction, true));
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { OptionId = fact.Id }));
        await Assert.ThrowsAsync<BadRequestException>(() => Submit(interaction, new() { OptionId = _h.ListeningOptions.First(o => o.IsMatch).Id, FreeVoice = true }));
        Assert.Single(_h.ListeningAttempts);
    }

    [Fact]
    public async Task MalformedLayout_HidesInteractionBeforeAttempts()
    {
        var interaction = Add(T.ParallelTracks);
        interaction.LayoutJson = "{}";
        await Assert.ThrowsAsync<NotFoundException>(() => Submit(interaction, new() { Placements = [] }));
        Assert.Empty(_h.ListeningAttempts);
    }

    [Fact]
    public async Task Result_SignsNewPlanAndTrackAudioUrls()
    {
        var interaction = Add(T.ProblemPlan);
        var signer = new Mock<IChildMediaUrlSigner>();
        signer.Setup(s => s.SignAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string?> _, CancellationToken _) => path => path is null ? null : "signed/" + path);
        var result = await Submit(interaction, Answer(interaction, true), signer.Object);
        Assert.All(result.PlanSteps!, step => { Assert.StartsWith("signed/", step.PositiveAudioUrl); Assert.StartsWith("signed/", step.LimitationAudioUrl); });
    }
}
