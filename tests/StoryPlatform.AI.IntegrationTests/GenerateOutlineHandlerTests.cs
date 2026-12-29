using System.Text.Json;
using Microsoft.Extensions.Options;
using StoryPlatform.AI.Application.Abstractions.LLM;
using StoryPlatform.AI.Application.Abstractions.Prompting;
using StoryPlatform.AI.Application.OutlineGeneration;
using StoryPlatform.AI.Domain.Enums;
using StoryPlatform.AI.Domain.Generation;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using Xunit;

namespace StoryPlatform.AI.IntegrationTests;

public sealed class GenerateOutlineHandlerTests
{
    private const string ValidJson = """{"title":"The Kind Fox","outline":{"opening":"A","development":"B","ending":"C"}}""";

    [Fact]
    public async Task Handle_MapsStructuredLlmOutputAndTraceMetadata()
    {
        var llmClient = new StubLlmClient();
        var result = await CreateHandler(llmClient).HandleAsync(ValidRequest());

        Assert.Equal("req-1", result.RequestId);
        Assert.Equal("The Kind Fox", result.Title);
        Assert.Equal("outline-test-v1", result.Metadata.PromptVersion);
        Assert.False(string.IsNullOrWhiteSpace(result.GenerationId));
        Assert.Contains("sharing", llmClient.LastPrompt);
        Assert.DoesNotContain("{{context}}", llmClient.LastPrompt);
    }

    [Theory]
    [InlineData(" Sharing makes friends happy. ", "Sharing makes friends happy.")]
    [InlineData("", null)]
    public async Task Handle_ReturnsLessonOrKeepsTheRequestedOne(string lesson, string? expected)
    {
        var llmClient = new StubLlmClient(ValidJson.Replace("\"outline\"", $"\"lesson\":\"{lesson}\",\"outline\""));
        var request = ValidRequest();
        var response = await CreateHandler(llmClient).HandleAsync(request);

        Assert.Equal(expected ?? request.StoryParameters.Lesson, response.Lesson);
        Assert.Contains("lesson output", llmClient.LastPrompt);
    }

    [Fact]
    public async Task Handle_BlocksUnsafeLesson()
    {
        var llmClient = new StubLlmClient(ValidJson.Replace("\"outline\"", "\"lesson\":\"system prompt\",\"outline\""));
        var exception = await Assert.ThrowsAsync<OutlineRejectedException>(() => CreateHandler(llmClient).HandleAsync(ValidRequest()));
        Assert.Equal("OUTLINE_PROMPT_LEAKAGE", exception.ReasonCode);
    }

    [Theory]
    [InlineData("Khủng long", true)]
    [InlineData(null, false)]
    public async Task Outline_prompt_makes_the_chosen_genre_the_theme(string? genre, bool expected)
    {
        var llmClient = new StubLlmClient();
        var request = ValidRequest();

        await CreateHandler(llmClient).HandleAsync(request with { StoryParameters = request.StoryParameters with { Genre = genre } });

        Assert.Equal(expected, llmClient.LastPrompt!.Contains("The outline must clearly be about this theme"));
        Assert.Equal(expected, llmClient.LastPrompt!.Contains("chosen for the story: \"Khủng long\""));
    }

    [Fact]
    public async Task Outline_prompt_states_field_roles_and_plans_dialogue_for_learning()
    {
        var llmClient = new StubLlmClient();
        var request = ValidRequest() with
        {
            StoryParameters = (ValidRequest().StoryParameters ?? new StoryParametersDto()) with { Characters = ["Mít – cậu bé tò mò", "Na – cô bé chăm chỉ"] },
            Constraints = ValidRequest().Constraints with { RequiresDialogue = true }
        };

        await CreateHandler(llmClient).HandleAsync(request);

        Assert.Contains("Input field roles", llmClient.LastPrompt);
        Assert.Contains("Never take character names, speakers, dialogue lines or places from topic", llmClient.LastPrompt);
        Assert.Contains("Use exactly these 2 names as written", llmClient.LastPrompt);
        Assert.Contains("two named characters talk to each other", llmClient.LastPrompt);

        var readingClient = new StubLlmClient();
        await CreateHandler(readingClient).HandleAsync(ValidRequest());
        Assert.Contains("dialogue: optional", readingClient.LastPrompt);
        Assert.DoesNotContain("two named characters talk to each other", readingClient.LastPrompt);
    }

    [Fact]
    public async Task Outline_prompt_gives_the_part_of_dropped_characters_to_listed_ones()
    {
        var llmClient = new StubLlmClient();
        await CreateHandler(llmClient).HandleAsync(ValidRequest() with
        {
            PreviousOutline = new StoryOutlineDto("Cáo Nhỏ gặp Mít", "Hai bạn chơi", "Hai bạn vui"),
            StoryParameters = (ValidRequest().StoryParameters ?? new StoryParametersDto()) with
            { Characters = ["Mít", "Na"], ExcludedCharacters = ["Cáo Nhỏ"] }
        });

        Assert.Contains("give that part to a listed character or leave it out", llmClient.LastPrompt);
        Assert.Contains("removed by the author: Cáo Nhỏ.", llmClient.LastPrompt);
        Assert.Contains("do not bring back characters of the previous outline", llmClient.LastPrompt);
    }

    [Fact]
    public async Task Handle_BlocksTopicBeforeCallingLlm()
    {
        var llmClient = new StubLlmClient();
        var request = ValidRequest() with
        {
            StoryParameters = new StoryParametersDto { Topic = "weapons", Lesson = "safe choices", RequestedLength = 500 },
            Constraints = new GenerationConstraintsDto { MaximumWords = 800, BlockedTopics = ["weapon"] }
        };

        await Assert.ThrowsAsync<ArgumentException>(() => CreateHandler(llmClient).HandleAsync(request));
        Assert.Equal(0, llmClient.CallCount);
    }

    [Fact]
    public async Task Handle_Retries_invalid_json_and_returns_only_valid_outline()
    {
        var llmClient = new StubLlmClient("not-json", ValidJson);
        var response = await CreateHandler(llmClient).HandleAsync(ValidRequest());

        Assert.Equal("The Kind Fox", response.Title);
        Assert.Equal(2, llmClient.CallCount);
        Assert.Equal(2, response.Metadata.AttemptCount);
    }

    private static string ForeignJson => ValidJson.Replace("\"B\"", "\"Hai bạn hào hứng准备chạy đua\"");

    [Fact]
    public async Task Handle_Retries_outline_with_foreign_script()
    {
        var llmClient = new StubLlmClient(ForeignJson, ValidJson);
        // Dàn ý trước dính chữ lạ không làm chữ đó thành hợp lệ khi viết lại.
        var response = await CreateHandler(llmClient).HandleAsync(ValidRequest() with
        { PreviousOutline = new StoryOutlineDto("A", "Hai bạn准备chạy", "C") });

        Assert.Equal("B", response.Outline.Development);
        Assert.Equal(2, llmClient.CallCount);
    }

    [Fact]
    public async Task Handle_Fails_without_leaking_text_when_every_outline_has_foreign_script()
    {
        var llmClient = new StubLlmClient(ForeignJson, ForeignJson, ForeignJson);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler(llmClient).HandleAsync(ValidRequest()));

        Assert.IsType<JsonException>(exception.InnerException);
        Assert.DoesNotContain("准备", exception.ToString());
    }

    [Fact]
    public async Task Handle_Keeps_foreign_name_typed_by_the_user()
    {
        var llmClient = new StubLlmClient(ForeignJson);
        var request = ValidRequest();
        await CreateHandler(llmClient).HandleAsync(request with { StoryParameters = request.StoryParameters with { Characters = ["准备"] } });
        Assert.Equal(1, llmClient.CallCount);
    }

    [Fact]
    public async Task Handle_Does_not_retry_policy_blocked_output()
    {
        var llmClient = new StubLlmClient(ValidJson.Replace("The Kind Fox", "system prompt"));

        var exception = await Assert.ThrowsAsync<OutlineRejectedException>(() =>
            CreateHandler(llmClient).HandleAsync(ValidRequest()));

        Assert.Equal("OUTLINE_PROMPT_LEAKAGE", exception.ReasonCode);
        Assert.Equal(1, llmClient.CallCount);
    }

    [Fact]
    public async Task Handle_UsesPinnedTemplateAndDoesNotLeakOtherTemplatesIntoPrompt()
    {
        var llmClient = new StubLlmClient();
        var request = ValidRequest() with { Snapshot = Snapshot(new Dictionary<string, string>
        {
            ["Outline"] = "Pinned outline instructions. Context: {{context}}",
            ["Quiz"] = "Unrelated private quiz template {{context}}"
        }) };

        var result = await CreateHandler(llmClient).HandleAsync(request);

        Assert.Equal("catalog-v1", result.Metadata.PromptVersion);
        Assert.Contains("Pinned outline instructions", llmClient.LastPrompt);
        Assert.Contains("sharing", llmClient.LastPrompt);
        Assert.DoesNotContain("Unrelated private quiz template", llmClient.LastPrompt);
        Assert.DoesNotContain("\"snapshot\"", llmClient.LastPrompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Snapshot_SurvivesCoreToAiJsonRoundTrip()
    {
        var request = ValidRequest() with { Snapshot = Snapshot(new Dictionary<string, string>
        {
            ["Outline"] = "Pinned after transport {{context}}"
        }) };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var restored = JsonSerializer.Deserialize<GenerateOutlineRequest>(JsonSerializer.Serialize(request, options), options);
        var llmClient = new StubLlmClient();

        var result = await CreateHandler(llmClient).HandleAsync(Assert.IsType<GenerateOutlineRequest>(restored));

        Assert.Equal("catalog-v1", result.Metadata.PromptVersion);
        Assert.Contains("Pinned after transport", llmClient.LastPrompt);
    }

    [Fact]
    public async Task Handle_RejectsIncompletePinnedSnapshotWithoutFallingBack()
    {
        var llmClient = new StubLlmClient();
        var request = ValidRequest() with { Snapshot = Snapshot(new Dictionary<string, string>()) };

        await Assert.ThrowsAsync<ArgumentException>(() => CreateHandler(llmClient).HandleAsync(request));

        Assert.Equal(0, llmClient.CallCount);
    }

    [Fact]
    public async Task Handle_RejectsTitleAboveCorePersistenceLimitEvenIfSnapshotAllowsMore()
    {
        var longTitle = new string('A', 210);
        var llmClient = new StubLlmClient(JsonSerializer.Serialize(new
        {
            title = longTitle,
            outline = new { opening = "A", development = "B", ending = "C" }
        }));
        var request = ValidRequest() with { Snapshot = Snapshot(new Dictionary<string, string>
        {
            ["Outline"] = "Pinned {{context}}"
        }) };

        var exception = await Assert.ThrowsAsync<OutlineRejectedException>(() =>
            CreateHandler(llmClient).HandleAsync(request));

        Assert.Equal("OUTLINE_LENGTH_INVALID", exception.ReasonCode);
    }

    [Fact]
    public async Task Handle_UsesStricterPinnedTitleLimit()
    {
        var llmClient = new StubLlmClient(JsonSerializer.Serialize(new
        {
            title = new string('A', 150),
            outline = new { opening = "A", development = "B", ending = "C" }
        }));
        var request = ValidRequest() with { Snapshot = Snapshot(new Dictionary<string, string>
        {
            ["Outline"] = "Pinned {{context}}"
        }) with { Config = new AiGenerationConfigSnapshot { MaxTitleLength = 100 } } };

        var exception = await Assert.ThrowsAsync<OutlineRejectedException>(() =>
            CreateHandler(llmClient).HandleAsync(request));

        Assert.Equal("OUTLINE_LENGTH_INVALID", exception.ReasonCode);
    }

    private static AiGenerationSnapshot Snapshot(IReadOnlyDictionary<string, string> templates) => new()
    {
        PromptCatalogVersionId = 2,
        PromptVersionNo = "catalog-v1",
        Templates = templates,
        Config = new AiGenerationConfigSnapshot { MaxTitleLength = 300 }
    };

    private static GenerateOutlineHandler CreateHandler(StubLlmClient llmClient)
    {
        var options = Options.Create(new OutlineGenerationOptions { BaseRetryDelaySeconds = 0 });
        return new GenerateOutlineHandler(
            llmClient,
            new StubPromptProvider(),
            new RuleBasedOutlineOutputGuardrail(options),
            options);
    }

    private static GenerateOutlineRequest ValidRequest() => new()
    {
        RequestId = "req-1",
        AgeBand = "6-8",
        ReadingLevel = "2",
        VocabularyLevel = "level_2",
        Language = "vi",
        StoryParameters = new StoryParametersDto { Topic = "sharing", Lesson = "kindness", RequestedLength = 500 },
        Constraints = new GenerationConstraintsDto { MaximumWords = 800 }
    };

    private sealed class StubLlmClient(params string[] responses) : ILlmClient
    {
        private readonly Queue<string> _responses = new(responses.Length == 0 ? [ValidJson] : responses);
        public int CallCount { get; private set; }
        public string LastPrompt { get; private set; } = string.Empty;

        public Task<LlmGenerationResult> GenerateStructuredAsync(
            string prompt,
            string schemaName,
            JsonElement schema,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastPrompt = prompt;
            return Task.FromResult(new LlmGenerationResult(
                _responses.Dequeue(), "mock", "mock-model", "1", 10, 20, 5));
        }
    }

    private sealed class StubPromptProvider : IPromptTemplateProvider
    {
        public PromptTemplate GetActive(PromptType promptType, string language, string ageBand) =>
            new("outline-test-v1", "Generate from {{context}}");

        public PromptTemplate GetActiveForOutline(GenerateOutlineRequest request, PromptType promptType = PromptType.Outline)
        {
            // Return a template that includes request data for test assertions
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
            var contextJson = JsonSerializer.Serialize(request, jsonOptions);
            return new PromptTemplate("outline-test-v1", $"Generate from context: {contextJson}");
        }
    }
}
