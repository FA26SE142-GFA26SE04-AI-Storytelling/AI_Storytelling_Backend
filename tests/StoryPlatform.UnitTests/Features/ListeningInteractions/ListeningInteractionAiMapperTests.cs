using System.Text.Json;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Enums;
using Xunit;
using S = StoryPlatform.UnitTests.Features.ListeningInteractions.ListeningTestStory;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class ListeningInteractionAiMapperTests
{
    [Fact]
    public void Age7_MapsPictureSearchAndSentenceBuilder()
    {
        var search = new StoryPlatform.Contracts.AI.Responses.GenerateListeningInteractionResponse
        {
            PictureSearches = [new StoryPlatform.Contracts.AI.Models.PictureSearchItemDto
            { AfterBlockId = "P1", TargetLabel = "bác Gấu", Question = "Tìm bác Gấu", SourceQuote = "bác Gấu đến.",
                MatchFeedback = "Hay quá!", RetryFeedback = "Mình thử lại nhé." }]
        };
        Assert.Equal("bác Gấu", Assert.Single(ListeningInteractionAiMapper.ToDrafts(search, T.PictureSearch)).TargetLabel);
        var sentence = new StoryPlatform.Contracts.AI.Responses.GenerateListeningInteractionResponse
        {
            SentenceBuilders = [new StoryPlatform.Contracts.AI.Models.SentenceBuilderItemDto
            { AfterBlockId = "P2", SentenceQuote = "Bác Gấu dẫn Thỏ về hang.", Cards = ["Bác Gấu", "dẫn Thỏ", "về hang"],
                AcceptedOrders = [[1, 2, 3], [2, 1, 3]] }]
        };
        var draft = Assert.Single(ListeningInteractionAiMapper.ToDrafts(sentence, T.SentenceBuilder));
        Assert.Equal("[[1,2,3],[2,1,3]]", draft.AcceptedOrdersJson);
        Assert.Equal([1, 2, 3], draft.Options.Select(x => x.CorrectOrder));
    }

    private static StoryPlatform.Contracts.AI.Responses.GenerateListeningInteractionResponse FollowActionResponse(string? resultImage) => new()
    {
        FollowActions = [new StoryPlatform.Contracts.AI.Models.FollowActionItemDto
        {
            AfterBlockId = "P4", CharacterName = "Thỏ", Question = "Bé giúp Thỏ nhé",
            Items = [new("bác Gấu", true, "Bác Gấu"), new("bụi cây", false, "Bụi cây")],
            Target = new("cửa hang", "Cửa hang", resultImage)
        }]
    };

    [Fact]
    public void FollowAction_WithAResultDescription_AddsAResultPictureOption()
    {
        var draft = Assert.Single(ListeningInteractionAiMapper.ToDrafts(FollowActionResponse("Cửa hang có bác Gấu đứng trước"), T.FollowAction));
        var result = Assert.Single(draft.Options, option => option.Role == ListeningOptionRole.Result);
        Assert.Equal("Cửa hang có bác Gấu đứng trước", result.ImageDescription);
        Assert.Equal("cửa hang có bác Gấu", result.Text);
        Assert.False(result.IsMatch);
        Assert.Equal(1, draft.Options.Count(option => option.Role == ListeningOptionRole.Target));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void FollowAction_WithoutAResultDescription_HasNoResultOption(string? description)
    {
        var draft = Assert.Single(ListeningInteractionAiMapper.ToDrafts(FollowActionResponse(description), T.FollowAction));
        Assert.DoesNotContain(draft.Options, option => option.Role == ListeningOptionRole.Result);
    }

    [Theory]
    [InlineData("Con giỏi quá!", "Bé giỏi quá!")]
    [InlineData("Con đã tìm ra chi tiết trong truyện! Con nghe kỹ quá.", "Bé đã tìm ra chi tiết trong truyện! Bé nghe kỹ quá.")]
    [InlineData("Con nhận ra điều đó nhờ các chi tiết.", "Bé nhận ra điều đó nhờ các chi tiết.")]
    [InlineData("Con thỏ chạy rất nhanh.", "Con thỏ chạy rất nhanh.")]
    [InlineData("Con vật nhỏ này là Sóc Bông.", "Con vật nhỏ này là Sóc Bông.")]
    [InlineData("Bé giỏi quá!", "Bé giỏi quá!")]
    [InlineData("Hay lắm, con cố gắng giỏi quá!", "Hay lắm, bé cố gắng giỏi quá!")]
    [InlineData("Thỏ con đã đi lạc trong rừng.", "Thỏ con đã đi lạc trong rừng.")]
    public void ChildFeedback_AlwaysCallsTheChildBe_ButKeepsAnimalNouns(string written, string expected)
    {
        var response = new StoryPlatform.Contracts.AI.Responses.GenerateListeningInteractionResponse
        {
            SceneTitles = [new StoryPlatform.Contracts.AI.Models.SceneTitleItemDto
            {
                AfterBlockId = "P1", MatchFeedback = written, Explanation = written,
                Titles = [new("Tên một", true, written), new("Tên hai", false, written), new("Tên ba", false, written)]
            }]
        };
        var draft = Assert.Single(ListeningInteractionAiMapper.ToDrafts(response, T.SceneTitle));
        Assert.Equal(expected, draft.MatchFeedback);
        Assert.Equal(expected, draft.Explanation);
        Assert.All(draft.Options, option => Assert.Equal(expected, option.Feedback));
    }

    [Fact]
    public void Age7Fixture_PassesAllRules()
    {
        var plan = ListeningInteractionPlanner.Create(7, S.Blocks);
        foreach (var item in plan.Items)
        {
            var drafts = ListeningInteractionAiMapper.ToDrafts(S.Age7AiResponse(item.Type), item.Type)
                .Select(x => x with { TargetAge = 7 }).ToArray();
            var mapped = ListeningInteractionMapper.Resolve(drafts, S.Content, S.Blocks);
            var context = S.Context(item.Type, item.Count) with
            { TargetAge = 7, Zones = item.Zones, OccupiedAnchorOffsets = [] };
            var errors = mapped.Errors.Concat(ListeningInteractionRules.Validate(mapped.Items, context)).ToArray();
            Assert.True(errors.Length == 0, $"{item.Type}: {string.Join(';', errors.Select(x => $"{x.Code}@{x.Field}"))}");
        }
    }

    [Fact]
    public void SentenceBuilder_request_lists_only_heard_verbatim_sentences_of_three_to_eight_words()
    {
        var request = ListeningInteractionAiMapper.BuildRequest("age7", T.SentenceBuilder, 1, AgeBand.Age_6_8, "vi",
            "Story", "Lesson", S.Blocks, ["P2"], [], [["P2", "P3"]], [], [], targetAge: 7);

        // P2 có hai câu thoại (bỏ vì có ngoặc kép); P3 chỉ có câu 12 chữ; P4 trở đi chưa nghe tới vùng này.
        Assert.Equal(
            [("P1", "Thỏ con đi lạc vào rừng."), ("P1", "Trời bắt đầu tối."), ("P2", "Thỏ nghe tiếng sột soạt sau bụi cây.")],
            request.AllowedSentences.Select(x => (x.BlockId, x.Text)));
        Assert.All(request.AllowedSentences, x =>
        {
            Assert.InRange(ListeningInteractionRules.CountWords(x.Text), 3, ListeningInteractionRules.SentenceMaxWords);
            Assert.Contains(x.Text, S.Block(x.BlockId).Text);
        });

        var other = ListeningInteractionAiMapper.BuildRequest("age7", T.TrueFalse, 1, AgeBand.Age_6_8, "vi",
            "Story", "Lesson", S.Blocks, [], [], [["P2"]], [], [], targetAge: 7);
        Assert.Empty(other.AllowedSentences);
    }

    // Đoạn đầu của truyện từng làm AI chép quá 40 chữ hai lượt liền: 12, 14, 14 và 17 chữ.
    private const string LongOpening =
        "Một buổi chiều mùa hạ, bầu trời cao vút và trong xanh. Từng cơn gió mát rượi từ dòng sông thổi qua triền đê đầu làng. " +
        "Thảm cỏ xanh mướt trải dài tít tắp dưới ánh nắng vàng êm dịu. Bìn và Mai rủ nhau mang theo đồ nghề ra bãi cỏ ven đê để làm diều.";

    private static string[] InferencePassages(string content, params string[] zone) =>
        ListeningInteractionAiMapper.BuildRequest("age8", T.InferenceQuestion, 1, AgeBand.Age_6_8, "vi", "Story", "Lesson",
            new StoryPlatform.Application.Features.MediaGeneration.Services.StoryBlockParser().Parse(content), [], [], [zone], [], [], targetAge: 8)
            .AllowedSentences.Select(x => $"{x.BlockId}|{x.Text}").ToArray();

    [Fact]
    public void InferenceQuestion_request_lists_only_passages_that_fit_the_forty_word_limit()
    {
        var passages = InferencePassages(LongOpening + "\n\nMai cười. Bìn cười theo.\n\nHết truyện.", "P1");

        // Ba câu đầu vừa đúng 40 chữ; ba câu sau là 45 chữ nên không có trong danh sách. P2 chưa nghe tới.
        Assert.Equal(
        [
            "P1|Một buổi chiều mùa hạ, bầu trời cao vút và trong xanh. Từng cơn gió mát rượi từ dòng sông thổi qua triền đê đầu làng.",
            "P1|Một buổi chiều mùa hạ, bầu trời cao vút và trong xanh. Từng cơn gió mát rượi từ dòng sông thổi qua triền đê đầu làng. Thảm cỏ xanh mướt trải dài tít tắp dưới ánh nắng vàng êm dịu.",
            "P1|Từng cơn gió mát rượi từ dòng sông thổi qua triền đê đầu làng. Thảm cỏ xanh mướt trải dài tít tắp dưới ánh nắng vàng êm dịu.",
            "P1|Thảm cỏ xanh mướt trải dài tít tắp dưới ánh nắng vàng êm dịu. Bìn và Mai rủ nhau mang theo đồ nghề ra bãi cỏ ven đê để làm diều."
        ], passages);
    }

    [Fact]
    public void InferenceQuestion_request_falls_back_to_earlier_paragraphs_when_the_zone_has_no_fitting_passage() =>
        Assert.Equal(["P1|Mai cười. Bìn cười theo."], InferencePassages("Mai cười. Bìn cười theo.\n\nChỉ một câu thôi.\n\nHết truyện.", "P2"));

    [Fact]
    public void SentenceBuilder_request_offers_short_opening_clauses_only_when_no_whole_sentence_is_short()
    {
        IReadOnlyList<(string, string)> Candidates(string text)
        {
            var blocks = new StoryPlatform.Application.Features.MediaGeneration.Services.StoryBlockParser().Parse(text + "\n\nHết truyện.");
            return ListeningInteractionAiMapper.BuildRequest("age7", T.SentenceBuilder, 1, AgeBand.Age_6_8, "vi",
                    "Story", "Lesson", blocks, [], [], [["P1"]], [], [], targetAge: 7)
                .AllowedSentences.Select(x => (x.BlockId, x.Text)).ToArray();
        }

        const string clause = "Thỏ Bông bỗng đứng lại rồi vươn cao mũi để ngửi thật sâu.";
        Assert.Equal([("P1", "Thỏ Bông bỗng đứng lại")], Candidates(clause));
        Assert.Equal([("P1", "Trời bắt đầu tối.")], Candidates(clause + " Trời bắt đầu tối."));
        // Vế phụ, vế có dấu phẩy, lời thoại và vế quá dài không tự thành câu cho bé ghép.
        Assert.Empty(Candidates("Vì trời đổ mưa rất to nên cả hai bạn phải trú dưới gốc cây."));
        Assert.Empty(Candidates("Sau một hồi, Thỏ đứng lại rồi quay sang nhìn người bạn của mình."));
        Assert.Empty(Candidates("Thỏ Bông nói: “Tớ đứng đây rồi tớ sẽ đi tìm dây rừng thật dai.”"));
        Assert.Empty(Candidates("Đôi tai dài của Thỏ Bông thỉnh thoảng khẽ vẫy vẫy vì vui sướng."));
    }

    [Fact]
    public void Age6_requests_carry_target_kind_and_allowed_letters()
    {
        var request = ListeningInteractionAiMapper.BuildRequest("age6", T.Checkpoint, 1, AgeBand.Age_6_8, "vi",
            "Story", "Lesson", S.Blocks, [], [], [["P1"]], [], [], targetAge: 6, kind: CheckpointKind.Literal);
        Assert.Equal(6, request.TargetAge);
        Assert.Equal("Literal", request.CheckpointKind);
        var letter = ListeningInteractionAiMapper.BuildRequest("age6", T.CharacterLetter, 1, AgeBand.Age_6_8, "vi",
            "Story", "Lesson", S.Blocks, [], [], [["P1"]], [], [], targetAge: 6);
        Assert.Contains("th", letter.AllowedLetters);
    }

    [Fact]
    public void Literal_response_maps_a_picture_for_every_option()
    {
        var literal = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.Age6AiResponse(T.Checkpoint), T.Checkpoint));
        Assert.Equal(CheckpointKind.Literal, literal.Kind);
        Assert.All(literal.Options, o => Assert.False(string.IsNullOrWhiteSpace(o.ImageDescription)));
    }

    [Fact]
    public void NonLiteral_checkpoint_never_carries_pictures()
    {
        var drafts = ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.Checkpoint), T.Checkpoint);
        Assert.NotEmpty(drafts);
        Assert.All(drafts.SelectMany(d => d.Options), o => Assert.Null(o.ImageDescription));
    }

    [Fact]
    public void Age6_response_maps_blank_portrait_and_speakers()
    {
        var letter = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.Age6AiResponse(T.CharacterLetter), T.CharacterLetter));
        Assert.Equal(0, letter.BlankIndex);
        Assert.NotNull(Assert.Single(letter.Options, o => o.IsMatch).ImageDescription);
        var who = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.Age6AiResponse(T.WhoSaidIt), T.WhoSaidIt));
        Assert.Equal(2, who.Options.Count);
        Assert.True(who.Options[0].IsMatch);
        Assert.NotNull(who.SourceQuote);
    }

    [Theory]
    [InlineData(T.Checkpoint, 2, AgeBand.Age_6_8)]
    [InlineData(T.RolePlay, 1, AgeBand.Age_6_8)]
    [InlineData(T.FillBlank, 1, AgeBand.Age_9_10)]
    [InlineData(T.EventOrdering, 1, AgeBand.Age_6_8)]
    [InlineData(T.PicturePrediction, 1, AgeBand.Age_6_8)]
    [InlineData(T.ReadAloud, 1, AgeBand.Age_6_8)]
    [InlineData(T.ReadAloud, 1, AgeBand.Age_9_10)]
    public void ValidAiResponse_PassesMapperAndRules(T type, int count, AgeBand age)
    {
        var mapped = ListeningInteractionMapper.Resolve(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(type), type), S.Content, S.Blocks);
        Assert.Empty(mapped.Errors);
        Assert.Empty(ListeningInteractionRules.Validate(mapped.Items, S.Context(type, count, age)));
    }

    [Fact]
    public void ToDrafts_MapsAiFieldsOntoDraft()
    {
        var checkpoint = ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.Checkpoint), T.Checkpoint)[0];
        Assert.Equal(T.Checkpoint, checkpoint.Type);
        Assert.Equal("P1", checkpoint.AnchorBlockId);
        Assert.Equal(CheckpointKind.Emotion, checkpoint.Kind);
        Assert.Equal("Trong rừng tối, con nghĩ gì về Thỏ?", checkpoint.Prompt);
        Assert.Equal("Bé nghĩ thú vị quá! Cùng nghe tiếp nhé.", checkpoint.NoMatchFeedback);
        Assert.True(checkpoint.Options[0].IsMatch);

        var rolePlay = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.RolePlay), T.RolePlay));
        Assert.Equal("Thỏ", rolePlay.CharacterName);
        Assert.Equal("Có ai ở đó không?", rolePlay.SourceQuote);
        Assert.Equal("Bé đã thử nói giống Thỏ rồi, giỏi lắm!", rolePlay.MatchFeedback);

        var fill = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.FillBlank), T.FillBlank));
        Assert.Equal(["Gấu", "bác Gấu"], fill.Options.Select(o => o.Text));
        Assert.Equal("Từ trong truyện là \"Gấu\" đó. Cùng nghe tiếp nhé!", fill.NoMatchFeedback);

        var ordering = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.EventOrdering), T.EventOrdering));
        Assert.Equal([1, 2, 3], ordering.Options.Select(o => o.CorrectOrder!.Value));
        Assert.Equal(["P1", "P3", "P6"], ordering.Options.Select(o => o.BlockId!));
        Assert.Equal(string.Empty, ordering.AnchorBlockId);
        Assert.Equal("Mình cùng nghe lại mấy đoạn này rồi xếp lại nhé.", ordering.NoMatchFeedback);

        var picture = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.PicturePrediction), T.PicturePrediction));
        Assert.Equal("P4", picture.AnchorBlockId);
        Assert.Equal("P5", picture.RevealBlockId);
        Assert.Equal("Mẹ Thỏ", picture.Options[0].Text);
        Assert.Equal("Thỏ mẹ lông trắng đứng trước cửa hang", picture.Options[0].ImageDescription);
    }

    [Theory]
    [InlineData("Mood")]
    [InlineData("1")]
    [InlineData(null)]
    public void ToDrafts_UnknownKindBecomesNull(string? kind)
    {
        var response = S.AiResponse(T.Checkpoint);
        response = response with { Checkpoints = [response.Checkpoints[0] with { Kind = kind }] };
        Assert.Null(Assert.Single(ListeningInteractionAiMapper.ToDrafts(response, T.Checkpoint)).Kind);
    }

    [Fact]
    public void ToDrafts_ReadsOnlyTheRequestedList()
    {
        var response = S.AiResponse(T.Checkpoint) with { RolePlays = S.AiResponse(T.RolePlay).RolePlays };
        Assert.Equal(2, ListeningInteractionAiMapper.ToDrafts(response, T.Checkpoint).Count);
        Assert.Empty(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.Checkpoint), T.RolePlay));
    }

    [Fact]
    public void BuildRequest_SendsBlocksOccupiedAndOnlyTypeSpecificLists()
    {
        var occupied = new[] { S.Block("P1").EndOffset, S.Block("P3").EndOffset };
        var errors = new[] { new ListeningValidationError("ANCHOR_INVALID", 0, "afterBlockId") };
        var rolePlay = ListeningInteractionAiMapper.BuildRequest("r-1", T.RolePlay, 1, AgeBand.Age_6_8, "vi",
            "Thỏ con lạc đường", "Biết nhờ người lớn", S.Blocks, ["P2"], occupied, [["P2"]], ["Gấu"], errors);

        Assert.Equal("r-1", rolePlay.RequestId);
        Assert.Equal("RolePlay", rolePlay.InteractionType);
        Assert.Equal(1, rolePlay.Count);
        Assert.Equal("Age_6_8", rolePlay.AgeBand);
        Assert.Equal("Thỏ con lạc đường", rolePlay.Story.Title);
        Assert.Equal(["P1", "P2", "P3", "P4", "P5", "P6"], rolePlay.Blocks.Select(b => b.BlockId));
        Assert.Equal("Thỏ con đi lạc vào rừng. Trời bắt đầu tối.", rolePlay.Blocks[0].Text); // bỏ dòng trống cuối đoạn
        Assert.Equal("P6", rolePlay.LastBlockId);
        Assert.Equal(["P1", "P3"], rolePlay.OccupiedBlockIds);
        Assert.Equal(["P2"], rolePlay.DialogueBlockIds);
        Assert.Equal(["P2"], Assert.Single(rolePlay.AllowedBlockIds));
        Assert.Empty(rolePlay.VocabularyTerms);
        Assert.Equal([new ListeningPreviousErrorDto("ANCHOR_INVALID", 0, "afterBlockId")], rolePlay.PreviousErrors);

        var fill = ListeningInteractionAiMapper.BuildRequest("r-2", T.FillBlank, 1, AgeBand.Age_9_10, "vi",
            "Thỏ con lạc đường", "Biết nhờ người lớn", S.Blocks, ["P2"], [], [["P3", "P4"]], ["Gấu"], []);
        Assert.Equal(["Gấu"], fill.VocabularyTerms);
        Assert.Empty(fill.DialogueBlockIds);
        Assert.Empty(fill.OccupiedBlockIds);
        Assert.Empty(fill.PreviousErrors);
    }

    [Fact]
    public void Contract_UsesAiJsonFieldNames()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        string Json(T type) => JsonSerializer.Serialize(S.AiResponse(type), options);

        Assert.All(new[] { "\"checkpoints\"", "\"kind\"", "\"afterBlockId\"", "\"question\"", "\"sourceQuote\"", "\"otherFeedback\"", "\"isMatch\"" },
            field => Assert.Contains(field, Json(T.Checkpoint)));
        Assert.All(new[] { "\"rolePlays\"", "\"characterName\"", "\"lineQuote\"", "\"praiseFeedback\"" },
            field => Assert.Contains(field, Json(T.RolePlay)));
        Assert.All(new[] { "\"fillBlanks\"", "\"sentenceQuote\"", "\"hiddenWord\"", "\"acceptedAnswers\"", "\"hint\"", "\"suggestFeedback\"" },
            field => Assert.Contains(field, Json(T.FillBlank)));
        Assert.All(new[] { "\"eventOrderings\"", "\"events\"", "\"order\"", "\"blockId\"", "\"retryFeedback\"" },
            field => Assert.Contains(field, Json(T.EventOrdering)));
        Assert.DoesNotContain("\"afterBlockId\"", Json(T.EventOrdering));
        Assert.All(new[] { "\"picturePredictions\"", "\"revealBlockId\"", "\"waitFeedback\"", "\"label\"", "\"imageDescription\"" },
            field => Assert.Contains(field, Json(T.PicturePrediction)));
    }
    [Fact]
    public void ReadAloud_RequestSendsVocabularyWithoutZones_AndDraftKeepsSourceBlock()
    {
        var request = ListeningInteractionAiMapper.BuildRequest("r", T.ReadAloud, 1, AgeBand.Age_6_8, "vi", "Thỏ con", "Nhờ người lớn",
            S.Blocks, ["P2"], [], [], ["Thỏ", "rừng"], []);
        Assert.Equal("ReadAloud", request.InteractionType);
        Assert.Equal(new[] { "Thỏ", "rừng" }, request.VocabularyTerms);
        Assert.Empty(request.AllowedBlockIds);
        Assert.Empty(request.DialogueBlockIds);

        var draft = Assert.Single(ListeningInteractionAiMapper.ToDrafts(S.AiResponse(T.ReadAloud), T.ReadAloud));
        Assert.Equal(("P6", "Từ đó Thỏ luôn nhờ người lớn khi bị lạc."), (draft.SourceBlockId, draft.SourceQuote));
        Assert.Equal("Bé đọc to rõ lắm, bé cố gắng giỏi quá!", draft.MatchFeedback);
        Assert.Equal(string.Empty, draft.AnchorBlockId);
    }

}
