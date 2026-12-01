using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

/// <summary>Truyện 6 đoạn (P1..P6) dùng chung; P2 có câu thoại.</summary>
internal static class ListeningTestStory
{
    public const string Content =
        "Thỏ con đi lạc vào rừng. Trời bắt đầu tối.\n\n" +
        "Thỏ nghe tiếng sột soạt sau bụi cây. Thỏ hỏi: \"Có ai ở đó không?\"\nBác Gấu đáp: \"Bác đây, đừng sợ nhé!\"\n\n" +
        "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về.\n\n" +
        "Bác Gấu dẫn Thỏ về tới cửa hang.\n\n" +
        "Mẹ Thỏ ôm Thỏ vào lòng.\n\n" +
        "Từ đó Thỏ luôn nhờ người lớn khi bị lạc.";

    public static IReadOnlyList<StoryTextBlock> Blocks { get; } = new StoryBlockParser().Parse(Content);

    public static StoryTextBlock Block(string id) => Blocks.Single(b => b.BlockId == id);

    public static ListeningRuleContext Context(ListeningInteractionType type, int count, AgeBand age = AgeBand.Age_6_8) => new()
    {
        Type = type,
        Count = count,
        AgeBand = age,
        Content = Content,
        Blocks = Blocks,
        DialogueBlockIds = ["P2"],
        GroundingSource = Content
    };

    public static ListeningInteractionDraft Checkpoint(string anchor, CheckpointKind kind, string quote) => new()
    {
        Type = ListeningInteractionType.Checkpoint,
        AnchorBlockId = anchor,
        Kind = kind,
        // Câu hỏi phải có từ ≥ 4 ký tự xuất hiện trong truyện (NOT_GROUNDED).
        Prompt = kind == CheckpointKind.Prediction ? "Tiếng sột soạt đó là của ai?" : "Trong rừng tối, con nghĩ gì về Thỏ?",
        SourceQuote = quote,
        Explanation = "Đoạn sau cho biết đó là bác Gấu.",
        NoMatchFeedback = "Con nghĩ thú vị quá! Cùng nghe tiếp nhé.",
        Options = kind switch
        {
            CheckpointKind.Emotion =>
            [
                new() { Text = "Thỏ đang sợ", Feedback = "Ừ, trời tối Thỏ thấy sợ.", IsMatch = true },
                new() { Text = "Thỏ đang vui", Feedback = "Cũng có thể lắm!" },
                new() { Text = "Thỏ đang buồn ngủ", Feedback = "Ý hay đó!" },
                new() { Text = "Thỏ đang tò mò", Feedback = "Thỏ cũng tò mò lắm!" }
            ],
            CheckpointKind.Opinion =>
            [
                new() { Text = "Con thích bác Gấu", Feedback = "Bác Gấu tốt bụng nhỉ!" },
                new() { Text = "Con muốn giúp Thỏ", Feedback = "Con thật tốt bụng!" }
            ],
            _ =>
            [
                new() { Text = "Một bạn thú tốt bụng", Feedback = "Ý hay đó! Mình cùng nghe tiếp nhé.", IsMatch = true },
                new() { Text = "Một cơn gió mạnh", Feedback = "Cũng có thể lắm! Nghe tiếp xem sao nhé." }
            ]
        }
    };
    /// <summary>
    /// Response AI hợp lệ cho truyện mẫu, đặt chỗ không đụng nhau theo kế hoạch 6-8:
    /// Checkpoint sau P1 và P3, RolePlay sau P2, PicturePrediction sau P4 (đáp án ở P5), EventOrdering sau đoạn cuối.
    /// </summary>
    public static GenerateListeningInteractionResponse AiResponse(ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.Checkpoint => new()
        {
            Checkpoints =
            [
                new()
                {
                    Kind = "Emotion", AfterBlockId = "P1", Question = "Trong rừng tối, con nghĩ gì về Thỏ?",
                    SourceQuote = "Trời bắt đầu tối.", Explanation = "Trời tối nên Thỏ thấy sợ.",
                    OtherFeedback = "Con nghĩ thú vị quá! Cùng nghe tiếp nhé.",
                    Options =
                    [
                        new() { Text = "Thỏ đang sợ", Feedback = "Ừ, trời tối Thỏ thấy sợ.", IsMatch = true },
                        new() { Text = "Thỏ đang vui", Feedback = "Cũng có thể lắm!" },
                        new() { Text = "Thỏ đang buồn ngủ", Feedback = "Ý hay đó!" },
                        new() { Text = "Thỏ đang tò mò", Feedback = "Thỏ cũng tò mò lắm!" }
                    ]
                },
                new()
                {
                    Kind = "Prediction", AfterBlockId = "P3", Question = "Tiếng sột soạt đó là của ai?",
                    SourceQuote = "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về.", Explanation = "Đoạn này cho biết đó là bác Gấu.",
                    OtherFeedback = "Con nghĩ thú vị quá! Cùng nghe tiếp nhé.",
                    Options =
                    [
                        new() { Text = "Bác Gấu tốt bụng", Feedback = "Ý hay đó! Mình cùng nghe tiếp nhé.", IsMatch = true },
                        new() { Text = "Một cơn gió mạnh", Feedback = "Cũng có thể lắm! Nghe tiếp xem sao nhé." }
                    ]
                }
            ]
        },
        ListeningInteractionType.RolePlay => new()
        {
            RolePlays =
            [
                new()
                {
                    AfterBlockId = "P2", CharacterName = "Thỏ", LineQuote = "Có ai ở đó không?",
                    PraiseFeedback = "Con đã thử nói giống Thỏ rồi, giỏi lắm!"
                }
            ]
        },
        ListeningInteractionType.FillBlank => new()
        {
            FillBlanks =
            [
                new()
                {
                    AfterBlockId = "P3", SentenceQuote = "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về.", HiddenWord = "Gấu",
                    AcceptedAnswers = ["Gấu", "bác Gấu"], Hint = "Đó là một con vật to, lông nâu.",
                    MatchFeedback = "Đúng rồi, đó là bác Gấu!", SuggestFeedback = "Từ trong truyện là \"Gấu\" đó. Cùng nghe tiếp nhé!"
                }
            ]
        },
        ListeningInteractionType.EventOrdering => new()
        {
            EventOrderings =
            [
                new()
                {
                    Events =
                    [
                        new() { Order = 1, BlockId = "P1", Text = "Thỏ đi lạc vào rừng", SourceQuote = "Thỏ con đi lạc vào rừng." },
                        new() { Order = 2, BlockId = "P3", Text = "Bác Gấu đến giúp Thỏ", SourceQuote = "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về." },
                        new() { Order = 3, BlockId = "P6", Text = "Thỏ biết nhờ người lớn giúp", SourceQuote = "Từ đó Thỏ luôn nhờ người lớn khi bị lạc." }
                    ],
                    MatchFeedback = "Con nhớ giỏi quá, đúng thứ tự rồi!",
                    RetryFeedback = "Mình cùng nghe lại mấy đoạn này rồi xếp lại nhé."
                }
            ]
        },
        ListeningInteractionType.PicturePrediction => new()
        {
            PicturePredictions =
            [
                new()
                {
                    AfterBlockId = "P4", RevealBlockId = "P5", Question = "Ai đang chờ Thỏ ở cửa hang?",
                    SourceQuote = "Bác Gấu dẫn Thỏ về tới cửa hang.", WaitFeedback = "Con chọn rồi! Mình cùng nghe tiếp xem nhé.",
                    Options =
                    [
                        new() { Label = "Mẹ Thỏ", ImageDescription = "Thỏ mẹ lông trắng đứng trước cửa hang", Feedback = "Đúng là mẹ Thỏ đang chờ đó!", IsMatch = true },
                        new() { Label = "Một bạn sóc nhỏ", ImageDescription = "Sóc nhỏ đuôi xù trên cành cây thấp", Feedback = "Ý hay đó!" }
                    ]
                }
            ]
        },
        ListeningInteractionType.ReadAloud => new()
        {
            ReadAloudPassages =
            [
                new()
                {
                    BlockId = "P6", PassageQuote = "Từ đó Thỏ luôn nhờ người lớn khi bị lạc.",
                    PraiseFeedback = "Con đọc to rõ lắm, con cố gắng giỏi quá!"
                }
            ]
        },
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };
    /// <summary>Truyện AI của phụ huynh đang ContentReview: nội dung = Content, đủ từ vựng/quiz hợp lệ, có ngữ cảnh sinh.</summary>
    public static StoryReviewServiceTests.FakeUnitOfWork SeedReviewStory(string ageBand = "6-8", bool withContext = true)
    {
        var uow = StoryReviewServiceTests.SeedContentReview();
        var story = uow.Items<Story>().Single();
        story.Language = "vi";
        story.ReadingLevel = 2;
        story.AgeBand = ageBand;
        var version = uow.Items<StoryVersion>().Single();
        version.Content = Content;
        version.Lesson = "Nhờ người lớn giúp khi bị lạc";
        version.SafetyScore = 95m;
        string[] terms = ["Thỏ", "rừng", "bác Gấu", "cửa hang", "người lớn"];
        for (var i = 0; i < terms.Length; i++)
            uow.Seed(new StoryVocabulary { Id = i + 1, StoryVersionId = version.Id, Term = terms[i], Definition = "Nghĩa của từ trong truyện" });
        uow.Seed(new QuizItem { Id = 1, StoryVersionId = version.Id, Type = QuizType.MultipleChoice, Question = "Ai giúp Thỏ?", Choices = "[\"Bác Gấu\",\"Mẹ Thỏ\"]", CorrectAnswer = "Bác Gấu" });
        uow.Seed(new QuizItem { Id = 2, StoryVersionId = version.Id, Type = QuizType.TrueFalse, Question = "Thỏ bị lạc trong rừng?", CorrectAnswer = "true" });
        uow.Seed(new QuizItem { Id = 3, StoryVersionId = version.Id, Type = QuizType.ShortAnswer, Question = "Thỏ học được gì?", CorrectAnswer = "Nhờ người lớn" });
        if (withContext)
            uow.Seed(new StoryGenerationRequest
            {
                Id = 1,
                StoryId = story.Id,
                Status = GenerationInputStatus.InputAccepted,
                ContextSnapshotJson = JsonSerializer.Serialize(
                    new AIStoryInputContextSnapshot(1, ageBand, 2, "level_2", "vi", 1000, "always_manual", [], [], [], [],
                        ConsentRecordedAt: DateTime.UtcNow),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
        return uow;
    }

    /// <summary>Client AI giả: trả AiResponse hợp lệ theo loại được hỏi.</summary>
    public static GenerateListeningInteractionResponse Age6AiResponse(ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.Checkpoint => new()
        {
            Checkpoints = [AiResponse(type).Checkpoints[0] with
            {
                Kind = "Literal", Options = AiResponse(type).Checkpoints[0].Options.Take(2)
                    .Select((o, i) => o with { ImageDescription = i == 0 ? "Thỏ con sợ hãi giữa rừng tối" : "Thỏ con vui vẻ giữa rừng" }).ToArray()
            }]
        },
        ListeningInteractionType.CharacterLetter => new()
        {
            CharacterLetters = [new() { AfterBlockId = "P4", CharacterName = "Th\u1ecf", BlankIndex = 0, ImageDescription = "White rabbit",
                PraiseFeedback = "Con thu rat gioi!", Options = [new() { Text = "th", IsMatch = true }, new() { Text = "b" }, new() { Text = "m" }] }]
        },
        ListeningInteractionType.WhoSaidIt => new()
        {
            WhoSaidIts = [new() { AfterBlockId = "P3", SourceQuote = AiResponse(ListeningInteractionType.RolePlay).RolePlays[0].LineQuote,
                MatchFeedback = "Con thu rat gioi!", RetryFeedback = "Minh nghe lai nhe!",
                Speakers = [new("Th\u1ecf", true, "White rabbit"), new("b\u00e1c G\u1ea5u", false, "Brown bear")] }]
        },
        ListeningInteractionType.PicturePrediction => new()
        {
            PicturePredictions = [AiResponse(type).PicturePredictions[0] with { AfterBlockId = "P5", RevealBlockId = null,
                Options = AiResponse(type).PicturePredictions[0].Options.Select(o => o with { IsMatch = false }).ToArray() }]
        },
        _ => AiResponse(type)
    };

    public static GenerateListeningInteractionResponse Age7AiResponse(ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.PictureSearch => new() { PictureSearches = [new()
        { AfterBlockId = "P1", SourceQuote = "Thỏ con đi lạc vào rừng.", TargetLabel = "Thỏ con",
            Question = "Tìm Thỏ con trong tranh", MatchFeedback = "Con tìm giỏi quá!", RetryFeedback = "Nhìn kỹ lại nhé." }] },
        ListeningInteractionType.TrueFalse => new() { TrueFalses = [new()
        { AfterBlockId = "P2", Statements = [new("Thỏ nghe tiếng sột soạt sau bụi cây", true, null),
            new("Thỏ nghe tiếng chuông trên cây", false, null)], MatchFeedback = "Con nghe kỹ quá!", RetryFeedback = "Mình nghe lại nhé." }] },
        ListeningInteractionType.SentenceBuilder => new() { SentenceBuilders = [new()
        { AfterBlockId = "P3", SentenceQuote = "Thỏ con đi lạc vào rừng.", Cards = ["Thỏ con", "đi lạc", "vào", "rừng"],
            AcceptedOrders = [[1, 2, 3, 4]], MatchFeedback = "Con ghép giỏi quá!", RetryFeedback = "Nghe lạ quá, mình thử lại nhé." }] },
        ListeningInteractionType.FollowAction => new() { FollowActions = [new()
        { AfterBlockId = "P4", CharacterName = "Thỏ", Question = "Bé giúp Thỏ nhé: dắt bác Gấu về cửa hang",
            Items = [new("bác Gấu", true, "Bác Gấu nâu trong rừng"), new("bụi cây", false, "Bụi cây xanh trong rừng")],
            Target = new("cửa hang", "Cửa hang trong rừng", "Cửa hang trong rừng có bác Gấu đứng trước"), MatchFeedback = "Con kéo giỏi quá!", RetryFeedback = "Bé thử lại nhé." }] },
        ListeningInteractionType.EventOrdering => new() { EventOrderings = [new()
        { AfterBlockId = "P5", Events = [
            new() { Order = 1, BlockId = "P1", Text = "Thỏ đi lạc vào rừng", SourceQuote = "Thỏ con đi lạc vào rừng." },
            new() { Order = 2, BlockId = "P3", Text = "Bác Gấu đến giúp Thỏ", SourceQuote = "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về." },
            new() { Order = 3, BlockId = "P4", Text = "Bác Gấu dẫn Thỏ về cửa hang", SourceQuote = "Bác Gấu dẫn Thỏ về tới cửa hang." }],
            MatchFeedback = "Con xếp giỏi quá!", RetryFeedback = "Mình nghe lại nhé." }] },
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>Bộ tuổi 8 hợp lệ cho truyện mẫu, đúng vùng của kế hoạch: P1 suy luận, P2 đọc luân phiên, P3 đặt tên cảnh, P4 nối nguyên nhân, P5 bong bóng.</summary>
    public static GenerateListeningInteractionResponse Age8AiResponse(ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.AlternateReading => new() { AlternateReadings = [new()
        { AfterBlockId = "P2", PraiseFeedback = "Con đọc cùng bạn hay quá!",
            Lines = [new("Thỏ", "Có ai ở đó không?"), new("Bác Gấu", "Bác đây, đừng sợ nhé!")] }] },
        ListeningInteractionType.InferenceQuestion => new() { InferenceQuestions = [new()
        { AfterBlockId = "P1", Question = "Vì sao Thỏ con thấy lo trong rừng?", Passage = "Thỏ con đi lạc vào rừng. Trời bắt đầu tối.",
            Clues = ["Thỏ con", "đi lạc vào rừng", "Trời bắt đầu tối"], Explanation = "Thỏ đi lạc và trời bắt đầu tối nên Thỏ lo.",
            MatchFeedback = "Con suy luận giỏi quá!",
            Answers = [new("Vì Thỏ lạc đường lúc trời tối", true), new("Vì Thỏ muốn đi ngủ", false), new("Vì Thỏ đang chơi trốn tìm", false)] }] },
        ListeningInteractionType.SceneTitle => new() { SceneTitles = [new()
        { AfterBlockId = "P3", Explanation = "Cả cảnh kể bác Gấu giúp Thỏ tìm đường về.", MatchFeedback = "Con chọn hay quá!",
            Titles = [new("Bác Gấu giúp Thỏ tìm đường", true, "Tiêu đề này nói về cả cảnh."),
                new("Tiếng sột soạt sau bụi cây", false, "Tiêu đề này chỉ nói về một chi tiết."),
                new("Trời bắt đầu tối", false, "Tiêu đề này chỉ nói về một chi tiết.")] }] },
        ListeningInteractionType.CauseEffect => new() { CauseEffects = [new()
        { AfterBlockId = "P4", MatchFeedback = "Con nối giỏi quá!", Pairs =
            [new(new("Thỏ hỏi có ai ở đó không", "Thỏ hỏi: \"Có ai ở đó không?\""), new("Thỏ nghe tiếng sột soạt", "Thỏ nghe tiếng sột soạt sau bụi cây.")),
             new(new("Bác Gấu giúp Thỏ", "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về."), new("Thỏ bị lạc đường", "Thỏ con đi lạc vào rừng.")),
             new(new("Thỏ về tới cửa hang", "Bác Gấu dẫn Thỏ về tới cửa hang."), new("Bác Gấu dẫn đường", "Hóa ra đó là bác Gấu đến giúp Thỏ")) ] }] },
        ListeningInteractionType.ThoughtBubble => new() { ThoughtBubbles = [new()
        { AfterBlockId = "P5", CharacterName = "Thỏ", Question = "Thỏ đang nghĩ gì?", SourceQuote = "Mẹ Thỏ ôm Thỏ vào lòng.",
            MatchFeedback = "Con đoán đúng rồi!",
            Bubbles = [new("Mình an toàn rồi, vui quá!", true, "vui"), new("Mình còn sợ lắm.", false, "sợ"), new("Mình muốn đi tiếp.", false, "háo hức")] }] },
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static Mock<IAIStoryGenerationClient> AiClient()
    {
        var ai = new Mock<IAIStoryGenerationClient>();
        ai.Setup(x => x.GetListeningPromptSnapshotAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string type, string age, string language, CancellationToken _) =>
                new ListeningPromptSnapshotDto("Listening" + type, "fixture-v1", "Generate {{context}}"));
        ai.Setup(x => x.GenerateListeningInteractionAsync(It.IsAny<GenerateListeningInteractionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GenerateListeningInteractionRequest request, CancellationToken _) =>
                request.TargetAge == 6 ? Age6AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType)) :
                request.TargetAge == 7 ? Age7AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType)) :
                request.TargetAge == 8 ? Age8AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType)) :
                AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType)));
        return ai;
    }

    /// <summary>Sinh và lưu đủ mọi loại trong kế hoạch, như job Phase 4 chạy xong.</summary>
    public static async Task SeedPackageAsync(StoryReviewServiceTests.FakeUnitOfWork uow, params ListeningInteractionType[] only)
    {
        var generator = new ListeningInteractionGenerator(uow, AiClient().Object);
        var scope = await generator.LoadScopeAsync(uow.Items<Story>().Single(), uow.Items<StoryVersion>().Single(x => x.IsCurrent), default, 6);
        foreach (var item in scope.Plan.Items.Where(x => only.Length == 0 || only.Contains(x.Type)))
            await generator.InsertAsync(scope.Version.Id, (await generator.GenerateAsync(scope, item.Type, "seed", default)).Drafts, default);
        if (only.Length == 0)
        {
            var age7 = await generator.LoadScopeAsync(uow.Items<Story>().Single(), uow.Items<StoryVersion>().Single(x => x.IsCurrent), default, 7);
            foreach (var item in age7.Plan.Items)
                await generator.InsertAsync(age7.Version.Id, (await generator.GenerateAsync(age7, item.Type, "seed-age7", default)).Drafts, default);
            var age8 = await generator.LoadScopeAsync(uow.Items<Story>().Single(), uow.Items<StoryVersion>().Single(x => x.IsCurrent), default, 8);
            foreach (var item in age8.Plan.Items)
                await generator.InsertAsync(age8.Version.Id, (await generator.GenerateAsync(age8, item.Type, "seed-age8", default)).Drafts, default);
        }
    }
}
