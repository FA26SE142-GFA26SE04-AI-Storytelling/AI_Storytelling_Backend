using System.Text.Json;
using Microsoft.Extensions.Logging;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class LearningItemGeneratorTests
{
    private const string Content = "Thỏ đi lạc trong rừng.\n\nBác Gấu dắt Thỏ về nhà.";
    private static readonly GeneratedVocabularyItemDto[] Terms = [new("rừng", "Nơi nhiều cây")];
    private readonly Mock<IAIStoryGenerationClient> _ai = new();
    private readonly List<GenerateQuizRequest> _quiz = [];
    private readonly List<GenerateVocabularyRequest> _vocabulary = [];

    private static LearningItemSource Source(string age = "6-8", int? level = 2, bool shortAnswer = true, params string[] blocked) =>
        new("Thỏ con", "Biết ơn", Content, age, level, "vi", null, blocked, shortAnswer);

    private LearningItemGenerator Generator(TimeSpan? budget = null) =>
        new(_ai.Object, new LearningBatchOptions { BaseRetryDelaySeconds = 0 }) { TimeBudget = budget ?? TimeSpan.FromSeconds(30) };

    private void OnQuiz(Func<GenerateQuizRequest, IReadOnlyList<QuizItemDto>> items) =>
        _ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .Returns<GenerateQuizRequest, CancellationToken>(async (request, _) =>
            {
                _quiz.Add(request);
                await Task.CompletedTask;
                return new GenerateQuizResponse { Items = items(request) };
            });

    private void OnVocabulary(params GeneratedVocabularyItemDto[] items) =>
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GenerateVocabularyRequest, CancellationToken>((request, _) => _vocabulary.Add(request))
            .ReturnsAsync(new GenerateVocabularyResponse { Items = items });

    private static QuizItemDto Choice(string question) => new()
    {
        Type = "multiple_choice", Question = question, Options = ["Bác Gấu", "Cáo"], CorrectAnswer = "Bác Gấu", Explanation = "Vì bác dắt Thỏ về.",
        Hint = "Đọc đoạn cuối", LearningGoal = "recall", SourceQuote = "Bác Gấu dắt Thỏ về nhà.", OptionFeedback = ["Đúng rồi", "Chưa đúng"]
    };

    [Theory]
    [InlineData("6-8", 2, 6, 24)]
    [InlineData("6-8", 4, 8, 36)]
    [InlineData("Age_9_10", null, 8, 36)]
    public async Task Requests_the_same_targets_as_the_main_flow(string age, int? level, int vocabulary, int quiz)
    {
        OnVocabulary(Terms);
        OnQuiz(request => [Choice("Câu " + request.Batch!.Kind)]);

        await Generator().VocabularyAsync(Source(age, level), default);
        await Generator().QuizAsync(Source(age, level), Terms, default);

        Assert.Equal(vocabulary, Assert.Single(_vocabulary).Batch!.TargetCount);
        Assert.Equal(["quiz_facts", "quiz_reasoning", "quiz_vocabulary"], _quiz.Select(x => x.Batch!.Kind));
        Assert.All(_quiz, x => Assert.Equal(quiz / 3, x.Batch!.TargetCount));
        Assert.All(_quiz, x => Assert.Equal(["multiple_choice", "true_false", "short_answer"], x.Batch!.RequiredQuestionTypes));
    }

    [Fact]
    public async Task Without_vocabulary_the_quiz_is_split_into_facts_and_reasoning()
    {
        OnQuiz(request => [Choice("Câu " + request.Batch!.Kind)]);

        await Generator().QuizAsync(Source(), [], default);

        Assert.Equal([("quiz_facts", 12), ("quiz_reasoning", 12)], _quiz.Select(x => (x.Batch!.Kind, x.Batch.TargetCount)));
    }

    [Fact]
    public async Task Short_answers_are_neither_required_nor_returned_when_not_allowed()
    {
        OnQuiz(request => [Choice("Câu " + request.Batch!.Kind), new() { Type = "short_answer", Question = "Vì sao " + request.Batch.Kind, CorrectAnswer = "Vì tối" }]);

        var items = await Generator().QuizAsync(Source(shortAnswer: false), Terms, default);

        Assert.All(_quiz, x => Assert.DoesNotContain("short_answer", x.Batch!.RequiredQuestionTypes));
        Assert.Equal(3, items.Count);
        Assert.DoesNotContain(items, x => x.Type == "ShortAnswer");
    }

    [Fact]
    public async Task One_failed_batch_keeps_the_others_and_is_retried_with_the_validation_code()
    {
        OnQuiz(request => request.Batch!.Kind == "quiz_reasoning" ? throw new JsonException("QUIZ_HINT_REQUIRED") : [Choice("Câu " + request.Batch.Kind)]);

        var items = await Generator().QuizAsync(Source(), Terms, default);

        Assert.Equal(2, items.Count);
        Assert.Equal([null, "QUIZ_HINT_REQUIRED"], _quiz.Where(x => x.Batch!.Kind == "quiz_reasoning").Select(x => x.Batch!.ValidationErrorCode));
    }

    [Fact]
    public async Task Failures_are_logged_with_their_codes_but_without_content()
    {
        var logger = new Mock<ILogger<LearningItemGenerator>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AIServiceRequestException(502, "AI_OUTPUT_INVALID", "Thỏ đi lạc", validationCode: "VOCABULARY_EVIDENCE_MISMATCH"));
        var generator = new LearningItemGenerator(_ai.Object, new LearningBatchOptions { BaseRetryDelaySeconds = 0 }, logger: logger.Object);

        await Assert.ThrowsAsync<AIServiceRequestException>(() => generator.VocabularyAsync(Source(), default));

        var lines = logger.Invocations.Where(x => x.Method.Name == "Log").Select(x => x.Arguments[2].ToString()!).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line =>
        {
            Assert.Contains("StatusCode=502 ErrorCode=AI_OUTPUT_INVALID ValidationCode=VOCABULARY_EVIDENCE_MISMATCH", line);
            Assert.DoesNotContain("Thỏ", line);
        });
    }

    [Fact]
    public async Task All_batches_failing_raises_an_error()
    {
        OnQuiz(_ => throw new JsonException("bad"));
        var error = await Assert.ThrowsAsync<AssistanceException>(() => Generator().QuizAsync(Source(), Terms, default));
        Assert.Equal("AI_OUTPUT_INVALID", error.Code);
        Assert.Equal(6, _quiz.Count);
    }

    [Theory]
    [InlineData(502, "AI_OUTPUT_TRUNCATED", 1)]
    [InlineData(400, "BAD_REQUEST", 1)]
    [InlineData(429, "AI_PROVIDER_429", 1)] // hạn mức cần chờ 60 giây, dài hơn thời gian còn lại
    [InlineData(503, "AI_PROVIDER_503", 2)]
    public async Task Only_transient_failures_are_retried(int status, string code, int calls)
    {
        var count = 0;
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => count++).ThrowsAsync(new AIServiceRequestException(status, code, "x"));

        await Assert.ThrowsAsync<AIServiceRequestException>(() => Generator().VocabularyAsync(Source(), default));

        Assert.Equal(calls, count);
    }

    [Fact]
    public async Task Duplicate_questions_across_batches_are_returned_once()
    {
        OnQuiz(_ => [Choice("Ai dắt Thỏ về?")]);
        Assert.Single(await Generator().QuizAsync(Source(), Terms, default));
    }

    [Fact]
    public async Task Details_are_kept_and_quotes_are_anchored_to_the_story()
    {
        OnQuiz(_ => [Choice("Ai dắt Thỏ về?"), Choice("Ai bịa?") with { SourceQuote = "Cáo ăn bánh.", OptionFeedback = ["Thiếu một"] }]);
        OnVocabulary(new GeneratedVocabularyItemDto("rừng", "Nơi nhiều cây") { SourceQuote = "“Thỏ đi lạc trong rừng.”", Example = "Không có câu này." },
            new GeneratedVocabularyItemDto("dắt", "Nắm tay đưa đi") { SourceQuote = "Thỏ đi lạc trong rừng." });

        var quiz = await Generator().QuizAsync(Source(), Terms, default);
        var words = await Generator().VocabularyAsync(Source(), default);

        Assert.Equal(("Vì bác dắt Thỏ về.", "Đọc đoạn cuối", "recall"), (quiz[0].Explanation, quiz[0].Hint, quiz[0].LearningGoal));
        Assert.Equal(["Đúng rồi", "Chưa đúng"], quiz[0].OptionFeedback!);
        Assert.Equal("Bác Gấu dắt Thỏ về nhà.", Content[quiz[0].SourceStart!.Value..quiz[0].SourceEnd!.Value]);
        Assert.Null(quiz[1].SourceQuote);
        Assert.Null(quiz[1].OptionFeedback);
        Assert.Equal("Thỏ đi lạc trong rừng.", words[0].SourceQuote);
        Assert.Equal(0, words[0].SourceStart);
        Assert.Null(words[0].Example);
        Assert.Null(words[1].SourceQuote); // câu trích không chứa từ
    }

    [Theory]
    [InlineData("Có ma quỷ không?")]
    [InlineData("Gọi 0912 345 678 được không?")]
    [InlineData("Gửi tới a@b.com được không?")]
    public async Task Unsafe_items_are_dropped(string question)
    {
        OnQuiz(request => [Choice("Câu " + request.Batch!.Kind), Choice(question)]);
        var items = await Generator().QuizAsync(Source(blocked: "ma quỷ"), Terms, default);
        Assert.Equal(3, items.Count);
        Assert.DoesNotContain(items, x => x.Question == question);
    }

    [Fact]
    public async Task Running_out_of_time_stops_without_retry_and_caller_cancellation_is_respected()
    {
        var calls = 0;
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .Returns<GenerateVocabularyRequest, CancellationToken>(async (_, token) =>
            {
                calls++;
                await Task.Delay(Timeout.Infinite, token);
                return new();
            });

        var timeout = await Assert.ThrowsAsync<AssistanceException>(() => Generator(TimeSpan.FromMilliseconds(50)).VocabularyAsync(Source(), default));
        Assert.Equal(("AI_TIMEOUT", 504, 1), (timeout.Code, timeout.StatusCode, calls));

        using var cancelled = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Generator().VocabularyAsync(Source(), cancelled.Token));
    }
}
