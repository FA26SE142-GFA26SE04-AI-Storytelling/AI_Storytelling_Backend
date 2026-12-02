using System.Text.Json;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class ListeningInteractionRulesAge10Tests
{
    private static ListeningRuleContext Context(ListeningInteractionType type) => new()
    { Type = type, Count = 1, TargetAge = 10, AgeBand = AgeBand.Age_9_10, Content = Age10TestStory.Content,
        GroundingSource = Age10TestStory.Content, Blocks = Age10TestStory.Blocks };

    [Theory]
    [InlineData(ListeningInteractionType.LogicPuzzle)]
    [InlineData(ListeningInteractionType.CompareTable)]
    [InlineData(ListeningInteractionType.ProblemPlan)]
    [InlineData(ListeningInteractionType.ConsequenceChain)]
    [InlineData(ListeningInteractionType.ParallelTracks)]
    public void SampleResponse_MapsResolvesAndPassesRules(ListeningInteractionType type)
    {
        var drafts = ListeningInteractionAiMapper.ToDrafts(Age10TestStory.Response(type), type).Select(x => x with { TargetAge = 10 }).ToArray();
        var resolved = ListeningInteractionMapper.Resolve(drafts, Age10TestStory.Content, Age10TestStory.Blocks);
        Assert.Empty(resolved.Errors);
        Assert.Empty(ListeningInteractionRules.Validate(resolved.Items, Context(type)));
        var entities = ListeningInteractionMapper.ToEntities(resolved.Items.Single(), 903);
        var roundtrip = ListeningInteractionMapper.ToDraft(entities.Interaction, entities.Options, Age10TestStory.Blocks);
        Assert.Equal(resolved.Items[0].LayoutJson, roundtrip.LayoutJson);
    }

    [Theory]
    [InlineData("{\"usedFacts\":[1]}")]
    [InlineData("{\"usedFacts\":[1,5]}")]
    [InlineData("{\"usedFacts\":[1,1]}")]
    [InlineData("null")]
    public void Puzzle_RejectsBadFactReferences(string layout) =>
        Invalid(Age10TestStory.Draft(ListeningInteractionType.LogicPuzzle) with { LayoutJson = layout }, "PUZZLE_USED_FACTS_INVALID");

    [Fact]
    public void Puzzle_RejectsFactCountUnsupportedQuoteDuplicateAnswersAndWrongMatchCount()
    {
        var draft = Age10TestStory.Draft(ListeningInteractionType.LogicPuzzle);
        Invalid(draft with { Options = draft.Options.Where((_, i) => i != 0).ToArray() }, "PUZZLE_FACT_COUNT_INVALID");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 0 ? x with { SourceQuote = "Nội dung không tồn tại" } : x).ToArray() }, "PUZZLE_FACT_QUOTE_INVALID");
        Invalid(draft with { Options = draft.Options.Select(x => x with { IsMatch = false }).ToArray() }, "MATCH_RULE_INVALID");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 4 ? x with { Text = "Lan" } : x).ToArray() }, "PUZZLE_DUPLICATE_TEXT");
    }

    [Fact]
    public void Compare_RejectsEmptyColumnAndWrongSubjectEvidence()
    {
        var draft = Age10TestStory.Draft(ListeningInteractionType.CompareTable);
        Invalid(draft with { Options = draft.Options.Select(x => x.CorrectOrder == 3 ? x with { CorrectOrder = 2 } : x).ToArray() }, "COMPARE_COLUMNS_INVALID");
        Invalid(draft with { Options = draft.Options.Select(x => x.Role == ListeningOptionRole.Card && x.CorrectOrder == 1 ? x with { SourceQuote = "Minh mặc áo xanh." } : x).ToArray() }, "COMPARE_CARD_SUBJECT_MISSING");
    }

    [Fact]
    public void Plan_RejectsInfeasibleDuplicateAndOutOfRangePlansAndMissingTwoSides()
    {
        var draft = Age10TestStory.Draft(ListeningInteractionType.ProblemPlan);
        foreach (var orders in new[] { "[[1,2,5]]", "[[1,1,2]]", "[[1,2,9]]", "[[1,2]]", "[[1,2,3,4,5]]" })
            Invalid(draft with { AcceptedOrdersJson = orders }, "PLAN_ORDERS_INVALID");
        Invalid(draft with { Options = draft.Options.Take(5).ToArray() }, "PLAN_CARD_COUNT_INVALID");
        Invalid(draft with { Options = draft.Options.Select(x => x with { Counterpoint = null }).ToArray() }, "TWO_SIDES_MISSING");
    }

    [Fact]
    public void Chain_AcceptsQuotesWithWhitespaceCaseAndQuoteStyleDifferences()
    {
        var drafts = ListeningInteractionAiMapper.ToDrafts(Age10TestStory.Response(ListeningInteractionType.ConsequenceChain), ListeningInteractionType.ConsequenceChain)
            .Select(x => x with { TargetAge = 10 }).ToArray();
        var loose = drafts[0] with
        {
            SourceQuote = "lan  đặt tấm ván \t xuống nước.",
            Options = drafts[0].Options.Select((x, i) => i == 0 ? x with { SourceQuote = "Minh kéo  dây giữ ván." } : x).ToArray()
        };
        var resolved = ListeningInteractionMapper.Resolve([loose], Age10TestStory.Content, Age10TestStory.Blocks);
        Assert.Empty(resolved.Errors);
        Assert.Equal("Lan đặt tấm ván xuống nước.", resolved.Items[0].SourceQuote);
        Assert.Empty(ListeningInteractionRules.Validate(resolved.Items, Context(ListeningInteractionType.ConsequenceChain)));
    }

    [Fact]
    public void FindQuote_SearchesAfterPreviousEventWhenPhraseRepeats()
    {
        const string content = "Lan mở cửa. Minh vào nhà. Lan mở cửa. Minh ngồi xuống.";
        var first = ListeningInteractionMapper.FindQuote(content, "Lan mở cửa.", 0, content.Length);
        var second = ListeningInteractionMapper.FindQuote(content, "Lan mở cửa.", first!.Value.End + 1, content.Length);
        Assert.Equal(0, first.Value.Start);
        Assert.Equal(26, second!.Value.Start);
        Assert.Null(ListeningInteractionMapper.FindQuote(content, "Lan mở cửa.", second.Value.End, content.Length));
    }

    [Fact]
    public void Chain_ReportsWhichCardFormatRuleFailed()
    {
        var draft = Age10TestStory.Draft(ListeningInteractionType.ConsequenceChain);
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 3 ? x with { Text = "Minh đội một chiếc mũ rất đẹp khi đi ra bến sông sáng nay" } : x).ToArray() }, "CHAIN_CARD_TEXT_TOO_LONG");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 4 ? x with { Text = "Minh đội mũ" } : x).ToArray() }, "CHAIN_CARD_DUPLICATE");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 4 ? x with { Feedback = " " } : x).ToArray() }, "CHAIN_CARD_FEEDBACK_MISSING");
    }

    [Fact]
    public void Chain_RejectsWrongOrderFutureEvidenceAndDistractorOrder()
    {
        var draft = Age10TestStory.Draft(ListeningInteractionType.ConsequenceChain);
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 0 ? x with { SourceQuote = "Lan cảm ơn bác thợ." } : x).ToArray() }, "CHAIN_QUOTE_ORDER_INVALID");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 0 ? x with { CorrectOrder = 2 } : x).ToArray() }, "CHAIN_ORDER_INVALID");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 4 ? x with { CorrectOrder = 4 } : x).ToArray() }, "CHAIN_ORDER_INVALID");
        Invalid(draft with { Options = draft.Options.Select((x, i) => i == 0 ? x with { Feedback = "Câu không có cấu trúc nhân quả." } : x).ToArray() }, "CHAIN_FEEDBACK_INVALID");
    }

    [Fact]
    public void Tracks_RejectsDuplicateMissingOrUnGroundedSlotsAndUnsafeLayoutText()
    {
        var draft = Age10TestStory.Draft(ListeningInteractionType.ParallelTracks);
        var layout = ParallelTracksDefinition.TryParse(draft.LayoutJson)!;
        string Json(ParallelTracksDefinition definition) => JsonSerializer.Serialize(definition, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Invalid(draft with { LayoutJson = Json(layout with { MeetingCardIndex = 1 }) }, "TRACKS_LAYOUT_INVALID");
        Invalid(draft with { LayoutJson = Json(layout with { Tracks = [layout.Tracks[0]] }) }, "TRACKS_LAYOUT_INVALID");
        Invalid(draft with { LayoutJson = Json(layout with { Tracks = [layout.Tracks[0] with { Events = [new(1, "Minh mặc áo xanh.", null), ..layout.Tracks[0].Events.Skip(1)] }, layout.Tracks[1]] }) }, "TRACKS_EVENT_QUOTE_INVALID");
        var unsafeDraft = draft with { LayoutJson = Json(layout with { CrossExplanation = "Vì không an toàn nên cần kiểm tra." }) };
        Assert.Contains(ListeningInteractionRules.Validate([unsafeDraft], Context(draft.Type) with { IsSafe = text => !text.Contains("không an toàn") }), x => x.Code == "UNSAFE_CONTENT");
    }

    private static void Invalid(ListeningInteractionDraft draft, string code) =>
        Assert.Contains(ListeningInteractionRules.Validate([draft], Context(draft.Type)), error => error.Code == code);
}
