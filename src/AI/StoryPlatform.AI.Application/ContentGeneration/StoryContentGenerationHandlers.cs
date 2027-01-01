using System.Text.Json;
using StoryPlatform.AI.Application.Abstractions.Prompting;
using StoryPlatform.AI.Application.Common;
using StoryPlatform.AI.Domain.Enums;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.AI.Application.ContentGeneration;

public sealed class GenerateStoryContentHandler
{
    private readonly StoryContentGenerationExecutor _executor;
    private readonly IPromptTemplateProvider _prompts;

    public GenerateStoryContentHandler(StoryContentGenerationExecutor executor, IPromptTemplateProvider prompts)
    {
        _executor = executor;
        _prompts = prompts;
    }

    public async Task<GenerateStoryContentResponse> HandleAsync(GenerateStoryContentRequest request, CancellationToken cancellationToken = default)
    {
        ValidateContentRequest(request);
        var template = SnapshotPromptResolver.Resolve(request.Snapshot, PromptType.StoryContent,
            request.Language, request.AgeBand, _prompts);
        var minimumSections = request.Snapshot is null ? 1 : Math.Clamp(request.Snapshot.Config.MinStorySections, 2, 10);
        var maximumSections = request.Snapshot is null ? int.MaxValue : Math.Clamp(request.Snapshot.Config.MaxStorySections, 3, 20);
        if (minimumSections > maximumSections) throw new ArgumentException("Invalid pinned section limits.", nameof(request));
        var prompt = ContentWritingPrompt.Append(PromptComposer.Compose(template, request with { StoryParameters = ContentWritingPrompt.WithoutTopic(request.StoryParameters)! }),
            request.Constraints, request.StoryParameters.RequestedLength, language: request.Language, parameters: request.StoryParameters);
        if (request.Snapshot is not null)
            prompt += $"\nReturn {minimumSections} to {maximumSections} non-empty story sections.";
        var source = ForeignScriptCheck.Source(request.StoryParameters,
            [request.ComprehensionGoal, request.Outline.Opening, request.Outline.Development, request.Outline.Ending]);
        var generated = await _executor.ExecuteAsync(
            prompt, "story_content", GenerationSchemas.StoryContent,
            json => EnsureVietnamese(DeserializeStory(json, minimumSections, maximumSections), request.Language, source), cancellationToken,
            executionBudgetSeconds: request.ExecutionBudgetSeconds,
            // Không tính dàn ý: chữ hỏng trong dàn ý cũ không được lặp lại trong truyện.
            writing: new(request.Language, ForeignScriptCheck.Source(request.StoryParameters, [request.ComprehensionGoal])));
        return new GenerateStoryContentResponse
        {
            RequestId = request.RequestId,
            GenerationId = Guid.NewGuid().ToString("N"),
            Story = generated.Value,
            Metadata = generated.Generation.ToMetadata(template.Version) with { AttemptCount = generated.AttemptCount }
        };
    }

    internal static void ValidateContentRequest(GenerateStoryContentRequest request)
    {
        RequestGuard.Validate(request.RequestId, request.StoryParameters, request.Constraints);
        if (string.IsNullOrWhiteSpace(request.AgeBand) || string.IsNullOrWhiteSpace(request.ReadingLevel) ||
            string.IsNullOrWhiteSpace(request.VocabularyLevel) || string.IsNullOrWhiteSpace(request.Language) ||
            string.IsNullOrWhiteSpace(request.ApprovedOutlineReference) ||
            string.IsNullOrWhiteSpace(request.Outline.Opening) ||
            string.IsNullOrWhiteSpace(request.Outline.Development) ||
            string.IsNullOrWhiteSpace(request.Outline.Ending))
        {
            throw new ArgumentException("A complete approved outline and profile context are required.", nameof(request));
        }
    }

    internal static void ValidateStory(StoryContentDto story)
    {
        if (string.IsNullOrWhiteSpace(story.Title) || string.IsNullOrWhiteSpace(story.Lesson) ||
            story.StorySections.Count == 0 || story.StorySections.Any(item => item.Order <= 0 || string.IsNullOrWhiteSpace(item.Content)) ||
            story.StorySections.Select(item => item.Order).Distinct().Count() != story.StorySections.Count)
        {
            throw new JsonException("Generated story content is incomplete.");
        }
    }

    private static StoryContentDto DeserializeStory(string json, int minimumSections, int maximumSections)
    {
        var story = JsonSerializer.Deserialize<StoryContentDto>(json, JsonDefaults.Options)
                    ?? throw new JsonException("The LLM returned an empty story payload.");
        ValidateStory(story);
        if (story.StorySections.Count < minimumSections || story.StorySections.Count > maximumSections)
            throw new JsonException("Generated story section count is outside pinned limits.");
        return EnsureDescription(story);
    }

    internal static StoryContentDto EnsureVietnamese(StoryContentDto story, string? language, string source)
    {
        ForeignScriptCheck.EnsureVietnamese(language, source, VisibleText(story));
        return story;
    }

    internal static string?[] VisibleText(StoryContentDto story) =>
        [story.Title, story.Description, story.Lesson, story.LessonMessage, .. story.StorySections.SelectMany(item => new[] { item.Heading, item.Content })];

    internal static StoryContentDto EnsureDescription(StoryContentDto story)
    {
        var source = string.IsNullOrWhiteSpace(story.Description)
            ? story.StorySections.OrderBy(item => item.Order).First().Content
            : story.Description;
        var normalized = string.Join(' ', source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        const int max = ContentWritingPrompt.DescriptionMaxLength;
        if (normalized.Length > max)
        {
            var cut = normalized.LastIndexOf(' ', max - 1);
            normalized = normalized[..(cut >= 120 ? cut : max - 1)].TrimEnd() + "…";
        }

        return story with { Description = normalized };
    }
}

public sealed class RefineStoryContentHandler
{
    private readonly StoryContentGenerationExecutor _executor;
    private readonly IPromptTemplateProvider _prompts;

    public RefineStoryContentHandler(StoryContentGenerationExecutor executor, IPromptTemplateProvider prompts)
    {
        _executor = executor;
        _prompts = prompts;
    }

    public async Task<RefineStoryContentResponse> HandleAsync(RefineStoryContentRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RequestId) || request.Reasons.Count == 0)
        {
            throw new ArgumentException("A request id and refinement reasons are required.", nameof(request));
        }
        ValidateRefinementInput(request.Story);
        RequestGuard.Validate(request.RequestId, null, request.Constraints);
        var template = SnapshotPromptResolver.Resolve(request.Snapshot, PromptType.StoryContentRefinement,
            request.Language, request.AgeBand, _prompts);
        var source = ForeignScriptCheck.Source(request.StoryParameters, GenerateStoryContentHandler.VisibleText(request.Story));
        var generated = await _executor.ExecuteAsync(
            ContentWritingPrompt.Append(PromptComposer.Compose(template, request with { StoryParameters = ContentWritingPrompt.WithoutTopic(request.StoryParameters) }), request.Constraints,
                request.TargetLength, request.Feedback, request.Language, request.StoryParameters, refining: true), "refined_story_content", GenerationSchemas.StoryContent,
            json => GenerateStoryContentHandler.EnsureVietnamese(DeserializeRefinedStory(json), request.Language, source), cancellationToken,
            executionBudgetSeconds: request.ExecutionBudgetSeconds,
            writing: new(request.Language, ForeignScriptCheck.Source(request.StoryParameters, [])));
        GenerateStoryContentHandler.ValidateStory(generated.Value);
        return new RefineStoryContentResponse
        {
            RequestId = request.RequestId,
            GenerationId = Guid.NewGuid().ToString("N"),
            Story = generated.Value,
            Metadata = generated.Generation.ToMetadata(template.Version, 1) with { AttemptCount = generated.AttemptCount }
        };
    }

    private static void ValidateRefinementInput(StoryContentDto story)
    {
        if (string.IsNullOrWhiteSpace(story.Title) ||
            story.StorySections.Count == 0 ||
            story.StorySections.Any(item => item.Order <= 0 || string.IsNullOrWhiteSpace(item.Content)) ||
            story.StorySections.Select(item => item.Order).Distinct().Count() != story.StorySections.Count)
        {
            throw new ArgumentException(
                "The story to refine requires a title and valid story sections.",
                nameof(story));
        }
    }

    private static StoryContentDto DeserializeRefinedStory(string json)
    {
        var story = JsonSerializer.Deserialize<StoryContentDto>(json, JsonDefaults.Options)
                    ?? throw new JsonException("The LLM returned an empty refined story payload.");
        GenerateStoryContentHandler.ValidateStory(story);
        return GenerateStoryContentHandler.EnsureDescription(story);
    }
}

public sealed class GenerateVocabularyHandler
{
    private readonly StoryContentGenerationExecutor _executor;
    private readonly IPromptTemplateProvider _prompts;
    public GenerateVocabularyHandler(StoryContentGenerationExecutor executor, IPromptTemplateProvider prompts) => (_executor, _prompts) = (executor, prompts);

    public async Task<GenerateVocabularyResponse> HandleAsync(GenerateVocabularyRequest request, CancellationToken cancellationToken = default)
    {
        ValidateArtifactRequest(request.RequestId, request.Story);
        var template = SnapshotPromptResolver.Resolve(request.Snapshot, PromptType.Vocabulary,
            request.Language, request.AgeBand, _prompts);
        var maxItems = request.Batch?.TargetCount ?? (request.Snapshot is null ? int.MaxValue : Math.Clamp(request.Snapshot.Config.MaxVocabularyItems, 5, 20));
        LearningBatchPrompt.Validate(request.Batch, "vocabulary");
        if (request.Batch is not null && request.Snapshot is not null && maxItems > request.Snapshot.Config.MaxVocabularyItems)
            throw new ArgumentException("Vocabulary batch exceeds pinned limit.");
        var prompt = PromptComposer.Compose(template, request);
        if (request.Batch is not null) prompt += LearningBatchPrompt.Build(request.Batch);
        if (request.Snapshot is not null) prompt += $"\nReturn at most {maxItems} vocabulary items.";
        var generated = await _executor.ExecuteAsync(
            prompt, request.Batch is null ? "story_vocabulary" : "learning_vocabulary", request.Batch is null ? GenerationSchemas.Vocabulary : GenerationSchemas.GroundedVocabulary,
            json =>
            {
                var result = DeserializeVocabulary(json, maxItems);
                // Grounding repairs near-miss quotations to the verbatim story text; persist the repaired list so
                // downstream anchoring is an exact ordinal match.
                if (request.Batch is null) return result;
                var grounded = LearningArtifactGrounding.Vocabulary(request.Story, result.Items, request.Batch, result.ShortfallReason);
                return result with
                {
                    Items = grounded,
                    // Grounding may drop words after the model returned the full count. Core rejects a short list that has
                    // no reason, so the words that are fine would be thrown away and the whole step would fail.
                    ShortfallReason = grounded.Count < result.Items.Count && string.IsNullOrWhiteSpace(result.ShortfallReason)
                        ? DroppedWordsReason : result.ShortfallReason
                };
            }, cancellationToken, request.Batch?.TechnicalAttempts,
            writing: new(request.Language, VietnameseTextCheck.SourceOf(request.Story)));
        return new GenerateVocabularyResponse { RequestId = request.RequestId, Items = generated.Value.Items, ShortfallReason = generated.Value.ShortfallReason, Metadata = generated.Generation.ToMetadata(template.Version) with { AttemptCount = generated.AttemptCount } };
    }

    private const string DroppedWordsReason = "Một số từ vựng AI gợi ý không khớp nguyên văn với truyện nên đã được bỏ.";

    private sealed record VocabularyPayload(IReadOnlyList<GeneratedVocabularyItemDto> Items, string ShortfallReason = "");
    private static VocabularyPayload DeserializeVocabulary(string json, int maxItems)
    {
        var value = JsonSerializer.Deserialize<VocabularyPayload>(json, JsonDefaults.Options)
            ?? throw new JsonException("The LLM returned an empty vocabulary payload.");
        if (value.Items is null || value.Items.Count > maxItems)
            throw new JsonException("LEARNING_BATCH_COUNT_INVALID");
        return value;
    }
    internal static void ValidateArtifactRequest(string requestId, StoryContentDto story)
    {
        if (string.IsNullOrWhiteSpace(requestId)) throw new ArgumentException("requestId is required.", nameof(requestId));
        if (string.IsNullOrWhiteSpace(story.Title) ||
            story.StorySections.Count == 0 || story.StorySections.Any(item => item.Order <= 0 || string.IsNullOrWhiteSpace(item.Content)) ||
            story.StorySections.Select(item => item.Order).Distinct().Count() != story.StorySections.Count)
        {
            throw new JsonException("Story content is incomplete.");
        }
    }
}

public sealed class GenerateQuizHandler
{
    private readonly StoryContentGenerationExecutor _executor;
    private readonly IPromptTemplateProvider _prompts;
    public GenerateQuizHandler(StoryContentGenerationExecutor executor, IPromptTemplateProvider prompts) => (_executor, _prompts) = (executor, prompts);

    public async Task<GenerateQuizResponse> HandleAsync(GenerateQuizRequest request, CancellationToken cancellationToken = default)
    {
        GenerateVocabularyHandler.ValidateArtifactRequest(request.RequestId, request.Story);
        if (request.Vocabulary.Count == 0 && request.Batch?.Kind is not ("quiz_facts" or "quiz_reasoning"))
            throw new ArgumentException("Validated vocabulary is required.", nameof(request));
        if (request.ReadingLevel is < 1 or > 5) throw new ArgumentException("Reading level must be between 1 and 5.");
        LearningBatchPrompt.Validate(request.Batch, "quiz_facts", "quiz_reasoning", "quiz_vocabulary");
        var template = SnapshotPromptResolver.Resolve(request.Snapshot, PromptType.Quiz,
            request.Language, request.AgeBand, _prompts);
        var maxItems = request.Batch?.TargetCount ?? (request.Snapshot is null ? int.MaxValue : Math.Clamp(request.Snapshot.Config.MaxQuizItems, 3, 40));
        if (request.Batch is not null && request.Snapshot is not null && maxItems > request.Snapshot.Config.MaxQuizItems)
            throw new ArgumentException("Quiz batch exceeds pinned limit.");
        var prompt = PromptComposer.Compose(template, request);
        if (request.Batch is not null) prompt += LearningBatchPrompt.Build(request.Batch);
        if (request.Snapshot is not null) prompt += $"\nReturn at most {maxItems} quiz items.";
        var generated = await _executor.ExecuteAsync(
            prompt, request.Batch is null ? "story_quiz" : "learning_quiz", request.Batch is null ? GenerationSchemas.Quiz : GenerationSchemas.GroundedQuiz,
            json =>
            {
                var result = DeserializeQuiz(json, maxItems);
                return request.Batch is null ? result : result with
                {
                    Items = LearningArtifactGrounding.Quiz(request.Story, result.Items, request.Batch, result.ShortfallReason, request.Vocabulary)
                };
            }, cancellationToken, request.Batch?.TechnicalAttempts,
            writing: new(request.Language, VietnameseTextCheck.SourceOf(new { request.Story, request.Vocabulary })));
        return new GenerateQuizResponse { RequestId = request.RequestId, Items = generated.Value.Items, ShortfallReason = generated.Value.ShortfallReason, Metadata = generated.Generation.ToMetadata(template.Version) with { AttemptCount = generated.AttemptCount } };
    }

    private sealed record QuizPayload(IReadOnlyList<QuizItemDto> Items, string ShortfallReason = "");
    private static QuizPayload DeserializeQuiz(string json, int maxItems)
    {
        var value = JsonSerializer.Deserialize<QuizPayload>(json, JsonDefaults.Options)
            ?? throw new JsonException("The LLM returned an empty quiz payload.");
        if (value.Items is null || value.Items.Count > maxItems)
            throw new JsonException("LEARNING_BATCH_COUNT_INVALID");
        return value;
    }
}

public sealed class EvaluateContentSafetyHandler
{
    private readonly StoryContentGenerationExecutor _executor;
    private readonly IPromptTemplateProvider _prompts;
    public EvaluateContentSafetyHandler(StoryContentGenerationExecutor executor, IPromptTemplateProvider prompts) => (_executor, _prompts) = (executor, prompts);

    public async Task<EvaluateContentSafetyResponse> HandleAsync(
        EvaluateContentSafetyRequest request, CancellationToken cancellationToken = default)
    {
        GenerateVocabularyHandler.ValidateArtifactRequest(request.RequestId, request.Story);
        var template = SnapshotPromptResolver.Resolve(request.Snapshot, PromptType.ContentSafety,
            request.Language, request.AgeBand, _prompts);
        var generated = await _executor.ExecuteAsync(
            StoryPlatform.Contracts.AI.Models.ContentSafetyScoring.Instruction + "\n" + PromptComposer.Compose(template, request), "content_safety", GenerationSchemas.ContentSafety,
            json => JsonSerializer.Deserialize<SafetyPayload>(json, JsonDefaults.Options), cancellationToken,
            executionBudgetSeconds: request.ExecutionBudgetSeconds);
        var response = new EvaluateContentSafetyResponse
        {
            RequestId = request.RequestId,
            RiskLevel = generated.Value.RiskLevel, SafetyScore = generated.Value.SafetyScore, Evidence = generated.Value.Evidence,
            ScoreRuleVersion = StoryPlatform.Contracts.AI.Models.ContentSafetyScoring.Version,
            IsAllowed = generated.Value.IsAllowed,
            CanRefine = generated.Value.IsAllowed || generated.Value.CanRefine,
            ReasonCode = string.IsNullOrWhiteSpace(generated.Value.ReasonCode)
                ? generated.Value.IsAllowed ? "CONTENT_SAFETY_ALLOWED" : "CONTENT_SAFETY_BLOCKED"
                : generated.Value.ReasonCode,
            Violations = generated.Value.Violations,
            Metadata = generated.Generation.ToMetadata(template.Version) with { AttemptCount = generated.AttemptCount }
        };
        StoryPlatform.Contracts.AI.Models.ContentSafetyScoring.Validate(response, StoryPlatform.Contracts.AI.Models.ContentSafetyScoring.SourceText(request.Story));
        return response;
    }

    private sealed record SafetyPayload(bool IsAllowed, bool CanRefine, string ReasonCode, IReadOnlyList<string> Violations,
        string RiskLevel, double SafetyScore, IReadOnlyList<string> Evidence);
}
