using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Domain.Enums;
using AiQuizItem = StoryPlatform.Contracts.AI.Models.QuizItemDto;
using QuizItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.QuizItemDto;
using VocabularyItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.VocabularyItemDto;

namespace StoryPlatform.Application.Features.ContentGeneration.Services;

public sealed record LearningItemSource(string Title, string? Lesson, string Content, string AgeBand, int? ReadingLevel, string Language,
    string? ComprehensionGoal, IReadOnlyList<string> BlockedTerms, bool AllowShortAnswer = true);

/// <summary>
/// Sinh từ vựng và câu đố ngay trong request, cùng số lượng và cùng yêu cầu dẫn chứng như luồng tạo truyện chính.
/// Chỉ gọi AI và chuẩn hoá kết quả; nơi gọi tự kiểm quyền và lưu.
/// </summary>
public sealed class LearningItemGenerator(IAIStoryGenerationClient ai, LearningBatchOptions options,
    ILearningRequestGate? gate = null, ILogger<LearningItemGenerator>? logger = null)
{
    private const int MaxAttempts = 2;

    /// <summary>Hạn chờ của cả thao tác, phải ngắn hơn giới hạn request của tunnel.</summary>
    public TimeSpan TimeBudget { get; init; } = TimeSpan.FromSeconds(85);

    internal static bool IsOlderBand(string? ageBand) => ageBand is "9-10" or "Age_9_10";

    /// <summary>Danh sách rỗng khi AI không trả mục nào dùng được.</summary>
    public async Task<IReadOnlyList<VocabularyItemDto>> VocabularyAsync(LearningItemSource source, CancellationToken ct)
    {
        using var budget = new Budget(TimeBudget, ct);
        var request = new GenerateVocabularyRequest
        {
            RequestId = Guid.NewGuid().ToString("N"), Story = Story(source), AgeBand = source.AgeBand, Language = source.Language,
            ReadingLevel = source.ReadingLevel?.ToString() ?? string.Empty, VocabularyLevel = source.ReadingLevel?.ToString() ?? string.Empty,
            Batch = new() { Kind = "vocabulary", TargetCount = Profile(source).VocabularyTarget }
        };
        var result = await RunAsync("vocabulary", async (code, token) => (await ai.GenerateVocabularyAsync(
            code is null ? request : request with { Batch = request.Batch! with { ValidationErrorCode = code } }, token)).Items, budget);
        if (result.Error is not null) throw ToUserError(result.Error);

        return result.Items.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Term) && !string.IsNullOrWhiteSpace(x.Definition))
            .Select(x =>
            {
                var quote = Quote(source.Content, x.SourceQuote);
                // Câu trích phải chứa chính từ đó, nếu không thì bỏ câu trích chứ không bỏ từ.
                if (quote is { } q && !LearningArtifactGrounding.ContainsTerm(q.Text, x.Term)) quote = null;
                return new VocabularyItemDto
                {
                    Term = x.Term.Trim(), Definition = x.Definition.Trim(), SourceQuote = quote?.Text, SourceStart = quote?.Start,
                    SourceEnd = quote?.End, Example = Quote(source.Content, x.Example)?.Text
                };
            })
            .Where(x => LearningSafetyText.IsAllowed($"{x.Term} {x.Definition} {x.SourceQuote} {x.Example}", source.BlockedTerms))
            .DistinctBy(x => x.Term, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Chia câu đố thành các phần chạy song song. Một phần hỏng thì vẫn trả các phần còn lại.</summary>
    public async Task<IReadOnlyList<QuizItemDto>> QuizAsync(LearningItemSource source,
        IReadOnlyList<GeneratedVocabularyItemDto> vocabulary, CancellationToken ct)
    {
        using var budget = new Budget(TimeBudget, ct);
        var target = Profile(source).QuizTarget;
        (string Kind, int Count)[] parts = vocabulary.Count > 0
            ? [("quiz_facts", (target + 2) / 3), ("quiz_reasoning", (target + 1) / 3), ("quiz_vocabulary", target / 3)]
            : [("quiz_facts", (target + 1) / 2), ("quiz_reasoning", target / 2)];
        var results = await Task.WhenAll(parts.Where(x => x.Count > 0).Select(part =>
        {
            var request = new GenerateQuizRequest
            {
                RequestId = Guid.NewGuid().ToString("N"), Story = Story(source), Vocabulary = vocabulary, AgeBand = source.AgeBand,
                ReadingLevel = source.ReadingLevel, Language = source.Language, ComprehensionGoal = source.ComprehensionGoal,
                Batch = new()
                {
                    Kind = part.Kind, TargetCount = part.Count,
                    RequiredQuestionTypes = LearningBatchSpec.QuizTypesForBatch(part.Kind, part.Count)
                        .Where(type => source.AllowShortAnswer || type != "short_answer").ToArray()
                }
            };
            return RunAsync(part.Kind, async (code, token) => (await ai.GenerateQuizAsync(
                code is null ? request : request with { Batch = request.Batch! with { ValidationErrorCode = code } }, token)).Items, budget);
        }));
        if (results.All(x => x.Error is not null)) throw ToUserError(results[0].Error!);

        return results.SelectMany(x => x.Items).Select(x => Normalize(x, source)).OfType<QuizItemDto>()
            .DistinctBy(x => LearningArtifactGrounding.Key(x.Question)).ToList();
    }

    private LearningGenerationProfile Profile(LearningItemSource source) =>
        options.Profile(IsOlderBand(source.AgeBand) ? "9-10" : "6-8", readingLevel: source.ReadingLevel);

    private static StoryContentDto Story(LearningItemSource source) => new()
    {
        Title = source.Title, Lesson = source.Lesson ?? string.Empty,
        StorySections = [new StorySectionDto(1, string.Empty, source.Content)]
    };

    private static (string Text, int Start, int End)? Quote(string content, string? quote) =>
        LearningArtifactGrounding.TryAnchor(content, quote, out var range) ? (content[range.Start..range.End], range.Start, range.End) : null;

    /// <summary>
    /// Đưa câu hỏi AI về đúng định dạng Core kiểm: trắc nghiệm lấy đáp án theo option (hoặc correctOptionIndex),
    /// đúng/sai quy về "true"/"false"; câu vẫn không hợp lệ thì trả null để bỏ riêng câu đó.
    /// </summary>
    private static QuizItemDto? Normalize(AiQuizItem? item, LearningItemSource source)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Question)) return null;
        var type = item.Type?.Trim().ToLowerInvariant() switch
        {
            "true_false" or "truefalse" => QuizType.TrueFalse,
            "short_answer" or "shortanswer" => QuizType.ShortAnswer,
            _ => QuizType.MultipleChoice
        };
        if (type == QuizType.ShortAnswer && !source.AllowShortAnswer) return null;

        var options = (item.Options ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        var answer = item.CorrectAnswer?.Trim();
        var indexed = item.CorrectOptionIndex >= 0 && item.CorrectOptionIndex < options.Count ? options[item.CorrectOptionIndex] : null;
        answer = type switch
        {
            QuizType.MultipleChoice => options.FirstOrDefault(x => string.Equals(x, answer, StringComparison.OrdinalIgnoreCase)) ?? indexed,
            QuizType.TrueFalse => TrueFalse(answer) ?? TrueFalse(indexed),
            _ => answer
        };
        if (string.IsNullOrWhiteSpace(answer) || type == QuizType.MultipleChoice && options.Count < 2) return null;

        var feedback = item.OptionFeedback is { Count: > 0 } list && list.Count == options.Count ? list.ToList() : null;
        var text = $"{item.Question} {answer} {item.Explanation} {item.Hint} {string.Join(' ', options)} {string.Join(' ', feedback ?? [])}";
        if (!LearningSafetyText.IsAllowed(text, source.BlockedTerms)) return null;
        var quote = Quote(source.Content, item.SourceQuote);
        return new QuizItemDto
        {
            Type = type.ToString(), Question = item.Question.Trim(), CorrectAnswer = answer, Choices = options.Count > 0 ? options : null,
            SourceQuote = quote?.Text, SourceStart = quote?.Start, SourceEnd = quote?.End,
            Explanation = NullIfBlank(item.Explanation), Hint = NullIfBlank(item.Hint), LearningGoal = NullIfBlank(item.LearningGoal),
            OptionFeedback = feedback
        };
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? TrueFalse(string? raw) => raw?.Trim().Normalize().ToLowerInvariant() switch
    {
        "true" or "đúng" or "dung" or "yes" or "có" => "true",
        "false" or "sai" or "no" or "không" => "false",
        _ => null
    };

    private sealed class Budget : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private readonly DateTime _endsAt;
        public Budget(TimeSpan length, CancellationToken caller)
        {
            Caller = caller;
            _endsAt = DateTime.UtcNow.Add(length);
            _source = CancellationTokenSource.CreateLinkedTokenSource(caller);
            _source.CancelAfter(length);
        }
        public CancellationToken Caller { get; }
        public CancellationToken Token => _source.Token;
        public TimeSpan Remaining => _endsAt - DateTime.UtcNow;
        public void Dispose() => _source.Dispose();
    }

    private async Task<(IReadOnlyList<T> Items, Exception? Error)> RunAsync<T>(string kind,
        Func<string?, CancellationToken, Task<IReadOnlyList<T>>> call, Budget budget)
    {
        string? validationCode = null;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var permit = gate is null ? null : await gate.EnterAsync(budget.Token);
                return (await call(validationCode, budget.Token) ?? [], null);
            }
            catch (Exception ex) when (!budget.Caller.IsCancellationRequested)
            {
                var failed = ex as AIServiceRequestException;
                // Chỉ log mã cố định, không log nội dung truyện hay câu hỏi.
                logger?.LogWarning("Learning item generation failed Kind={Kind} Attempt={Attempt} ErrorType={ErrorType} StatusCode={StatusCode} ErrorCode={ErrorCode} ValidationCode={ValidationCode}",
                    kind, attempt, ex.GetType().Name, failed?.StatusCode, failed?.ErrorCode,
                    failed is null ? LearningValidationFeedback.Normalize((ex as JsonException)?.Message) : failed.ValidationCode);
                var delay = RetryDelay(ex);
                if (ex is AIServiceRequestException { StatusCode: 429 }) gate?.Defer(delay);
                if (attempt >= MaxAttempts || !Retryable(ex) || budget.Token.IsCancellationRequested || delay >= budget.Remaining) return ([], ex);
                validationCode = ex switch
                {
                    AIServiceRequestException remote => remote.ValidationCode,
                    JsonException json => LearningValidationFeedback.Normalize(json.Message),
                    _ => null
                };
                try { await Task.Delay(delay, budget.Token); }
                catch (OperationCanceledException) when (!budget.Caller.IsCancellationRequested) { return ([], ex); }
            }
        }
    }

    private static bool Retryable(Exception ex) => ex switch
    {
        AIServiceRequestException { ErrorCode: "AI_OUTPUT_TRUNCATED" or "AI_PROVIDER_CONFIGURATION_REJECTED" } => false,
        AIServiceRequestException remote => remote.StatusCode is 408 or 429 or >= 500,
        _ => ex is JsonException or HttpRequestException or TimeoutException or OperationCanceledException
    };

    private TimeSpan RetryDelay(Exception ex)
    {
        var delay = TimeSpan.FromSeconds(Math.Max(0, options.BaseRetryDelaySeconds));
        if (ex is not AIServiceRequestException remote) return delay;
        if (remote.RetryAfter is { } after && after > delay) delay = after;
        // 429 không kèm thời gian chờ: hạn mức vẫn đang đóng, gọi lại ngay chỉ tốn thêm lượt.
        var floor = TimeSpan.FromSeconds(Math.Max(0, options.QuotaRetryFloorSeconds));
        return remote.ErrorCode == "AI_PROVIDER_429" && floor > delay ? floor : delay;
    }

    private static Exception ToUserError(Exception ex) => ex switch
    {
        OperationCanceledException or TimeoutException => new AssistanceException("AI_TIMEOUT", 504),
        JsonException => new AssistanceException("AI_OUTPUT_INVALID", 502),
        _ => ex
    };
}
