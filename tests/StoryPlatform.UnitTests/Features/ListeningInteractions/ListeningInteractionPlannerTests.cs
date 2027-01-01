using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Enums;
using Xunit;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class ListeningInteractionPlannerTests
{
    [Fact]
    public void Age10_UsesFiveDistinctZones_AndTracksLatest()
    {
        var plan = ListeningInteractionPlanner.Create(10, Age10TestStory.Blocks);
        Assert.Equal(10, plan.TargetAge);
        Assert.Equal(new[] { T.LogicPuzzle, T.ConsequenceChain, T.CompareTable, T.ProblemPlan, T.ParallelTracks }, plan.Items.Select(x => x.Type));
        Assert.Equal(5, plan.Items.SelectMany(x => x.Zones).SelectMany(x => x).Distinct().Count());
        Assert.Equal("P5", Assert.Single(Assert.Single(plan.Items.Single(x => x.Type == T.ParallelTracks).Zones)));
        Assert.All(plan.Items, item => Assert.False(ListeningInteractionRules.IsEndOfStory(item.Type, 10)));
    }

    [Fact]
    public void Age10_OneJourneyHasFourActivities()
    {
        var plan = ListeningInteractionPlanner.Create(10, Story(6));
        Assert.Equal(4, plan.Items.Count);
        Assert.DoesNotContain(plan.Items, item => item.Type == T.ParallelTracks);
        Assert.False(ListeningInteractionPlanner.HasTwoJourneys(Story(6)));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    public void Age10_ShortStoryKeepsPriority(int count, int expected)
    {
        var plan = ListeningInteractionPlanner.Create(10, Story(count));
        Assert.Equal(expected, plan.Items.Count);
        Assert.Equal(new[] { T.LogicPuzzle, T.ConsequenceChain, T.CompareTable }.Take(expected), plan.Items.Select(x => x.Type));
        Assert.Empty(ListeningInteractionPlanner.Create(11, Story(count)).Items);
    }
    // 6 đoạn; đoạn đầu nêu tên các nhân vật và có thoại khi withDialogue.
    private static IReadOnlyList<StoryTextBlock> Named(int names, bool withDialogue) =>
        new StoryBlockParser().Parse(string.Join("\n\n", Enumerable.Range(1, 6).Select(i => i == 1
            ? string.Join(" và ", new[] { "Thỏ", "Cáo", "Nai" }.Take(names)) + " đi dạo." + (withDialogue ? " Thỏ hỏi: \"Ai đó?\" Có tiếng đáp: \"Bạn đây!\"" : "")
            : $"Đoạn số {i} kể chuyện.")));

    [Fact]
    public void Age9_RelationshipMapNeedsThreeNamedCharacters_AndTheAdviceSaysSo()
    {
        var two = ListeningInteractionPlanner.Create(9, Named(2, true));
        Assert.DoesNotContain(two.Items, x => x.Type == T.RelationshipMap);
        Assert.Contains("ít nhất 3 nhân vật có tên", two.ShortfallReason);
        Assert.Contains("“Sơ đồ quan hệ nhân vật”", two.ShortfallReason);
        Assert.Contains("không có tương tác này", two.ShortfallReason);

        var three = ListeningInteractionPlanner.Create(9, Named(3, true));
        Assert.Contains(three.Items, x => x.Type == T.RelationshipMap);
        Assert.Null(three.ShortfallReason);
        Assert.Equal(5, three.Items.Sum(x => x.Count));
    }

    [Fact]
    public void Age6_WithoutDialogue_AdviceNamesTheDialogueTypes_AndFullStoryHasNoAdvice()
    {
        var silent = ListeningInteractionPlanner.Create(6, Named(1, false));
        Assert.DoesNotContain(silent.Items, x => x.Type is T.RolePlay or T.WhoSaidIt);
        Assert.Contains("“Nhập vai” và “Ai đã nói câu này”", silent.ShortfallReason);
        Assert.Contains("lời thoại", silent.ShortfallReason);

        var full = ListeningInteractionPlanner.Create(6, Named(2, true));
        Assert.Equal(5, full.Items.Sum(x => x.Count));
        Assert.Null(full.ShortfallReason);
    }

    [Fact]
    public void Age8_WithoutDialogue_StillHasFiveButExplainsHowToGetReadingAlong()
    {
        var plan = ListeningInteractionPlanner.Create(8, Named(2, false));
        Assert.Equal(5, plan.Items.Sum(x => x.Count));
        Assert.DoesNotContain(plan.Items, x => x.Type == T.AlternateReading);
        Assert.Contains("“Đọc luân phiên”", plan.ShortfallReason);
        Assert.Null(ListeningInteractionPlanner.Create(8, Named(2, true)).ShortfallReason);
    }

    [Fact]
    public void Age8_ReadingAlongPrefersTheBlockWithAtLeastFourDialogueLines()
    {
        var story = new StoryBlockParser().Parse(string.Join("\n\n", new[]
        {
            "Minh mang chậu đậu ra sân.",
            "Lan chạy sang xem cây.",
            "Lan hỏi: “Cậu tưới chưa?” Minh đáp: “Mình quên rồi.”",
            "Nhưng Minh mải chơi nên đất khô nứt.",
            "Lan hỏi: “Cây sao thế?” Minh đáp: “Cây khát nước.” Lan nói: “Mình tưới ngay nhé.” Minh gật: “Cảm ơn cậu nhiều.”",
            "Hai bạn tưới nước thật chậm.",
            "Chiều đến lá đậu ngẩng lên."
        }));
        var plan = ListeningInteractionPlanner.Create(8, story);
        var reading = plan.Items.Single(x => x.Type == T.AlternateReading).Zones.Single();
        var fourLines = story.Single(b => ListeningInteractionPlanner.DialogueLineCount(b.Text) >= 4).BlockId;
        Assert.Contains(fourLines, reading);
        Assert.Equal(4, ListeningInteractionPlanner.DialogueLineCount(story.Single(b => b.BlockId == fourLines).Text));
    }

    [Fact]
    public void Age8_ReadingAlongStillWorksWhenNoBlockHasFourDialogueLines()
    {
        var plan = ListeningInteractionPlanner.Create(8, Story(6));
        var reading = plan.Items.Single(x => x.Type == T.AlternateReading).Zones.Single();
        Assert.Contains(reading[0], plan.DialogueBlockIds);
    }

    // Rút gọn từ truyện từng kẹt trên prod: "Đọc luân phiên" luôn rơi vào đoạn 3 dù đoạn đó chỉ có một câu thoại.
    private static IReadOnlyList<StoryTextBlock> KiteStory(string third) => new StoryBlockParser().Parse(string.Join("\n\n",
        "Nam mang diều ra bãi cỏ.", "Lan chạy theo Nam.", third,
        "Nam hỏi: “Diều đâu rồi?” Lan đáp: “Trong bụi hoa kìa.”", "Lan nói: “Cẩn thận nhé.”", "Nam reo: “Thấy rồi!”", "Hai bạn vui vẻ về nhà."));

    [Fact]
    public void Age8_ReadingAlongIsDroppedWhenItsParagraphHasOneLine_WithoutMovingOtherTypes()
    {
        var dropped = ListeningInteractionPlanner.Create(8, KiteStory("Nam nói: “Gió to quá.”"));
        var kept = ListeningInteractionPlanner.Create(8, KiteStory("Nam nói: “Gió to quá.” Lan đáp: “Ừ, to thật.”"));

        Assert.Equal(T.AlternateReading, Assert.Single(dropped.Optional).Type);
        Assert.Equal(4, dropped.Items.Count);
        Assert.Empty(kept.Optional);
        Assert.Equal(["P3"], kept.Items.Single(x => x.Type == T.AlternateReading).Zones.Single());
        Assert.Equal(
            kept.Items.Where(x => x.Type != T.AlternateReading).Select(x => $"{x.Type}:{string.Join("|", x.Zones.SelectMany(z => z))}"),
            dropped.Items.Select(x => $"{x.Type}:{string.Join("|", x.Zones.SelectMany(z => z))}"));
        Assert.Contains("“Đọc luân phiên”", dropped.ShortfallReason);
        Assert.Contains("đoạn 3", dropped.ShortfallReason);
        Assert.Null(kept.ShortfallReason);
    }

    // Rút gọn từ truyện 910 trên local: mọi câu đều dài hơn 8 chữ nên "Ghép câu" lần nào cũng bị loại và truyện kẹt ở bước học liệu.
    private static IReadOnlyList<StoryTextBlock> LongSentenceStory(string first = "", string last = "") => new StoryBlockParser().Parse(string.Join("\n\n",
        first + "Thỏ Bông tung tăng chạy nhảy quanh những gốc cây to lớn râm mát.",
        "Thỏ Bông nói: “Chúng mình cùng sang bờ bên kia hái hoa nhé!”",
        "Dòng suối sâu chắn ngang lối đi khiến hai bạn phải dừng lại.",
        "Gấu Nâu cẩn thận đem thân cây lớn đặt ngang qua dòng nước xiết.",
        "Cả hai bạn cùng bắt tay ngay vào công việc dựng cầu qua suối.",
        "Tiếng cười trong trẻo của đôi bạn vang xa khắp khu rừng xanh." + last));

    [Fact]
    public void Age7_SentenceBuilderIsDroppedWhenNoSentenceIsShortEnough_WithoutMovingOtherTypes()
    {
        var dropped = ListeningInteractionPlanner.Create(7, LongSentenceStory());
        var kept = ListeningInteractionPlanner.Create(7, LongSentenceStory(first: "Hai bạn đi dạo trong rừng. "));

        Assert.Equal(T.SentenceBuilder, Assert.Single(dropped.Optional).Type);
        Assert.Equal(new[] { T.PictureSearch, T.TrueFalse, T.FollowAction, T.EventOrdering }, dropped.Items.Select(x => x.Type));
        Assert.Empty(kept.Optional);
        Assert.Equal(
            kept.Items.Where(x => x.Type != T.SentenceBuilder).Select(x => $"{x.Type}:{string.Join("|", x.Zones.SelectMany(z => z))}"),
            dropped.Items.Select(x => $"{x.Type}:{string.Join("|", x.Zones.SelectMany(z => z))}"));
        Assert.Contains("“Ghép từ thành câu”", dropped.ShortfallReason);
        Assert.Contains("3 đến 8 chữ", dropped.ShortfallReason);
        Assert.Null(kept.ShortfallReason);
    }

    [Fact]
    public void Age7_SentenceBuilderIgnoresAShortSentenceAfterItsZone() =>
        Assert.DoesNotContain(ListeningInteractionPlanner.Create(7, LongSentenceStory(last: " Hai bạn về nhà.")).Items,
            x => x.Type == T.SentenceBuilder);

    // Câu dài nhưng vế đầu đủ ngắn và trọn ý thì vẫn ghép câu được: không bỏ oan hoạt động.
    [Fact]
    public void Age7_SentenceBuilderIsKeptWhenALongSentenceStartsWithAShortClause()
    {
        var plan = ListeningInteractionPlanner.Create(7, LongSentenceStory(first: "Thỏ Bông bỗng đứng lại rồi vươn cao mũi để ngửi thật sâu. "));
        Assert.Contains(plan.Items, x => x.Type == T.SentenceBuilder);
        Assert.Empty(plan.Optional);
    }

    [Fact]
    public void Age8_ReadingAlongIsDroppedWhenItsLinesAreTooLongToReadAloud()
    {
        const string wind = "Gió hôm nay thổi mạnh quá nên mình sợ con diều giấy này sẽ bị rách mất";
        const string calm = "Cậu đừng lo vì mình đã dán thêm mấy lớp giấy thật chắc ở hai bên cánh";

        var dropped = ListeningInteractionPlanner.Create(8, KiteStory($"Nam nói: “{wind}.” Lan đáp: “{calm}.”"));
        Assert.Equal(T.AlternateReading, Assert.Single(dropped.Optional).Type);
        Assert.Contains("câu thoại ngắn", dropped.ShortfallReason);

        // Lượt thoại dài nhưng có một câu đủ ngắn thì vẫn đọc được câu đó.
        Assert.Empty(ListeningInteractionPlanner.Create(8, KiteStory($"Nam nói: “Gió to quá! {wind}.” Lan đáp: “Đừng lo. {calm}.”")).Optional);
    }

    [Fact]
    public void Age8_ReadingAlongCountsDashLines() =>
        Assert.Contains(ListeningInteractionPlanner.Create(8, KiteStory("Nam và Lan nhìn trời.\n- Gió to quá.\n- Ừ, to thật.")).Items,
            x => x.Type == T.AlternateReading);

    [Fact]
    public void Age8_OnlySlotWithOneLine_FallsBackToInferenceInsteadOfAnEmptyPlan()
    {
        var plan = ListeningInteractionPlanner.Create(8, new StoryBlockParser().Parse("Thỏ hỏi: “Ai đó?”\n\nThỏ về nhà."));
        var item = Assert.Single(plan.Items);
        Assert.Equal(T.InferenceQuestion, item.Type);
        Assert.Equal(["P1"], item.Zones.Single());
    }

    [Fact]
    public void Age10_OneJourney_AdviceExplainsTwoJourneysAndShortStoryAdviceNamesSixParagraphs()
    {
        var plan = ListeningInteractionPlanner.Create(10, Story(6));
        Assert.Contains("“Ghép các tuyến truyện”", plan.ShortfallReason);
        Assert.Contains("ít nhất 3 đoạn", plan.ShortfallReason);
        Assert.Contains("viết ít nhất 6 đoạn", ListeningInteractionPlanner.Create(7, Story(4)).ShortfallReason);
    }

    // blockCount đoạn, đoạn đầu có thoại khi withDialogue.
    private static IReadOnlyList<StoryTextBlock> Story(int blockCount, bool withDialogue = true) =>
        new StoryBlockParser().Parse(string.Join("\n\n", Enumerable.Range(1, blockCount)
            .Select(i => i == 1 ? (withDialogue ? "Thỏ hỏi: \"Ai đó?\" Có tiếng đáp: \"Bác đây!\"" : "Thỏ đi dạo trong rừng.") : $"Đoạn số {i} kể chuyện.")));

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void ShortStories_KeepPriorityAndDistinctZones_WithAnExplanation(int age)
    {
        foreach (var count in new[] { 3, 4, 6 })
        foreach (var dialogue in new[] { false, true })
        {
            var plan = ListeningInteractionPlanner.Create(age, Story(count, dialogue));
            Assert.InRange(plan.Items.Sum(x => x.Count), 1, Math.Min(5, count - 1));
            var zones = plan.Items.SelectMany(x => x.Zones).ToArray();
            Assert.Equal(plan.Items.Sum(x => x.Count), zones.Length);
            Assert.All(zones, zone => Assert.NotEmpty(zone));
            Assert.Equal(zones.Sum(x => x.Count), zones.SelectMany(x => x).Distinct().Count());
            Assert.True(plan.Items.Sum(x => x.Count) >= 5 || plan.ShortfallReason is not null);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void WithoutNamedCharacters_OmitsCharacterActivitiesBeforeFillingSlots(int age)
    {
        var blocks = new StoryBlockParser().Parse(string.Join("\n\n", Enumerable.Repeat("Một con vật đi qua khu rừng.", 4)));
        var plan = ListeningInteractionPlanner.Create(age, blocks);
        Assert.DoesNotContain(plan.Items, x => x.Type is T.CharacterLetter or T.RolePlay or T.WhoSaidIt
            or T.FollowAction or T.ThoughtBubble or T.RelationshipMap or T.CharacterTrial);
        Assert.Contains("nhân vật có tên", plan.ShortfallReason);
    }

    private static string DescribeAge6(int blocks, bool dialogue = true) =>
        string.Join(",", ListeningInteractionPlanner.Create(6, Story(blocks, dialogue)).Items
            .Select(x => $"{x.Type}{(x.Kind is { } k ? ":" + k : "")}x{x.Count}"));

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "Checkpoint:Literalx1")]
    [InlineData(3, "Checkpoint:Literalx1,RolePlayx1")]
    [InlineData(4, "Checkpoint:Literalx1,RolePlayx1,CharacterLetterx1")]
    [InlineData(5, "Checkpoint:Literalx1,RolePlayx1,CharacterLetterx1,PicturePredictionx1")]
    [InlineData(6, "Checkpoint:Literalx1,RolePlayx1,CharacterLetterx1,PicturePredictionx1,WhoSaidItx1")]
    [InlineData(12, "Checkpoint:Literalx1,RolePlayx1,CharacterLetterx1,PicturePredictionx1,WhoSaidItx1")]
    public void Age6_FiveDistinctTypes(int blocks, string expected) =>
        Assert.Equal(expected, DescribeAge6(blocks));

    [Fact]
    public void Age6_WithoutDialogue_ReplacesDialogueTypesWithLiteral() =>
        Assert.Equal("Checkpoint:Literalx2,CharacterLetterx1,PicturePredictionx1", DescribeAge6(6, dialogue: false));

    [Fact]
    public void Age6_HasNoEndOfStoryItems() =>
        Assert.DoesNotContain(ListeningInteractionPlanner.Create(6, Story(9)).Items,
            x => ListeningInteractionRules.IsEndOfStory(x.Type));

    [Fact]
    public void Age6_PlanCarriesTargetAge() =>
        Assert.Equal(6, ListeningInteractionPlanner.Create(6, Story(6)).TargetAge);

    [Theory]
    [InlineData(11)]
    public void UnbuiltAge_HasEmptyPlan(int age) =>
        Assert.Empty(ListeningInteractionPlanner.Create(age, Story(6)).Items);

    private static string DescribeAge8(int blocks, bool dialogue = true) =>
        string.Join(",", ListeningInteractionPlanner.Create(8, Story(blocks, dialogue)).Items.Select(x => $"{x.Type}x{x.Count}"));

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "AlternateReadingx1")]
    [InlineData(3, "AlternateReadingx1,InferenceQuestionx1")]
    [InlineData(5, "AlternateReadingx1,InferenceQuestionx1,SceneTitlex1,ThoughtBubblex1")]
    [InlineData(6, "AlternateReadingx1,InferenceQuestionx1,SceneTitlex1,ThoughtBubblex1,CauseEffectx1")]
    [InlineData(12, "AlternateReadingx1,InferenceQuestionx1,SceneTitlex1,ThoughtBubblex1,CauseEffectx1")]
    public void Age8_PrioritizesFiveTypes(int blocks, string expected) => Assert.Equal(expected, DescribeAge8(blocks));

    [Fact]
    public void Age8_WithoutDialogue_AndOneSlot_AsksOneInferenceQuestion() =>
        Assert.Equal("InferenceQuestionx1", DescribeAge8(2, dialogue: false));

    [Fact]
    public void Age8_WithoutDialogue_AsksTwoInferenceQuestionsInsteadOfReadingAlong() =>
        Assert.Equal("InferenceQuestionx2,SceneTitlex1,ThoughtBubblex1,CauseEffectx1", DescribeAge8(6, dialogue: false));

    [Fact]
    public void Age8_UsesDistinctZones_ReadingAlongOnDialogue_ThoughtBubbleLatest()
    {
        var plan = ListeningInteractionPlanner.Create(8, Story(6));
        Assert.Equal(8, plan.TargetAge);
        var zones = plan.Items.SelectMany(x => x.Zones).ToList();
        Assert.Equal(5, zones.Count);
        Assert.Equal(5, zones.SelectMany(z => z).Distinct().Count());   // mỗi tương tác một vùng riêng
        var reading = plan.Items.Single(x => x.Type == T.AlternateReading).Zones.Single();
        Assert.Contains(reading[0], plan.DialogueBlockIds);
        var bubbleZone = plan.Items.Single(x => x.Type == T.ThoughtBubble).Zones.Single();
        Assert.Equal(zones.Max(z => z.Max(id => Story(6).First(b => b.BlockId == id).EndOffset)),
            bubbleZone.Max(id => Story(6).First(b => b.BlockId == id).EndOffset));
        Assert.DoesNotContain(plan.Items, x => ListeningInteractionRules.IsEndOfStory(x.Type, 8));
    }

    [Theory]
    [InlineData(2, "PictureSearchx1")]
    [InlineData(3, "PictureSearchx1,TrueFalsex1")]
    [InlineData(4, "PictureSearchx1,TrueFalsex1,SentenceBuilderx1")]
    [InlineData(5, "PictureSearchx1,TrueFalsex1,SentenceBuilderx1,FollowActionx1")]
    [InlineData(6, "PictureSearchx1,TrueFalsex1,SentenceBuilderx1,FollowActionx1,EventOrderingx1")]
    public void Age7_PrioritizesFiveTypes(int blocks, string expected)
    {
        var plan = ListeningInteractionPlanner.Create(7, Story(blocks));
        Assert.Equal(expected, string.Join(',', plan.Items.Select(item => $"{item.Type}x{item.Count}")));
        Assert.Equal(7, plan.TargetAge);
        Assert.All(plan.Items, item => Assert.Single(item.Zones));
        Assert.DoesNotContain(plan.Items.SelectMany(item => item.Zones).SelectMany(zone => zone),
            id => id == Story(blocks)[^1].BlockId);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "FindWrongDetail")]
    [InlineData(3, "FindWrongDetail,RelationshipMap")]
    [InlineData(4, "FindWrongDetail,RelationshipMap,StoryEditor")]
    [InlineData(6, "FindWrongDetail,RelationshipMap,StoryEditor,CharacterTrial,WhatIf")]
    public void Age9_prioritizes_its_own_five_types(int blocks, string expected)
    {
        // Sơ đồ quan hệ cần 3 nhân vật có tên: dùng truyện có ba nhân vật.
        var story = new StoryBlockParser().Parse(string.Join("\n\n", Enumerable.Range(1, blocks).Select(i => i == 1
            ? "Thỏ, Cáo và Nai đi dạo. Thỏ hỏi: \"Ai đó?\"" : $"Đoạn số {i} kể chuyện.")));
        var plan = ListeningInteractionPlanner.Create(9, story);
        Assert.Equal(expected, string.Join(',', plan.Items.Select(item => item.Type)));
        Assert.Equal(9, plan.TargetAge);
        Assert.All(plan.Items, item => Assert.Single(item.Zones));
        Assert.Equal(plan.Items.Count, plan.Items.SelectMany(item => item.Zones).SelectMany(zone => zone).Distinct().Count());
        Assert.DoesNotContain(plan.Items, item => ListeningInteractionRules.IsEndOfStory(item.Type, 9));
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(8, true)]
    public void HasRoomForFullSet_depends_on_paragraphs_not_on_feasible_types(int blocks, bool expected)
    {
        // Không có thoại nên tuổi 8 thiếu "Đọc luân phiên".
        var story = new StoryBlockParser().Parse(string.Join("\n\n", Enumerable.Range(1, blocks).Select(i => $"Đoạn số {i} kể chuyện.")));
        var plan = ListeningInteractionPlanner.Create(8, story);
        Assert.True(plan.Items.Count < ListeningInteractionPlanner.SetSize(8));
        Assert.Equal(expected, ListeningInteractionPlanner.HasRoomForFullSet(story, plan));
    }
}
