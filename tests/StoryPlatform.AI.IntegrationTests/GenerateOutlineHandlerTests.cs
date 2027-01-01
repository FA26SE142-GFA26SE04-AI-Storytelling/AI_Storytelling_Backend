using System.Text.Json;
using Microsoft.Extensions.Logging;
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

    private const string RequestDone = """{"requirements":[{"requirement":"Đổi tên cáo","met":true,"evidence":"present","quote":"Kind Fox","problem":""}],"otherChanges":[],"conflict":"","newCharacters":[]}""";
    private const string RequestSkipped = """{"requirements":[{"requirement":"Kết thúc vui hơn","met":false,"evidence":"present","quote":"","problem":"Kết thúc vẫn buồn"}],"otherChanges":[],"conflict":"","newCharacters":[]}""";

    private static GenerateOutlineRequest RevisionRequest() => ValidRequest() with
    {
        PreviousTitle = "Cáo cũ", PreviousOutline = new StoryOutlineDto("Mở cũ", "Giữa cũ", "Kết cũ"), RevisionInstruction = "Kết thúc vui hơn"
    };

    [Fact]
    public async Task Revision_follows_the_wish_instead_of_writing_a_different_story()
    {
        var llmClient = new StubLlmClient(ValidJson, RequestDone);
        var response = await CreateHandler(llmClient).HandleAsync(RevisionRequest());

        Assert.Equal("The Kind Fox", response.Title);
        Assert.Equal(2, llmClient.CallCount);
        Assert.Contains("Revision request", llmClient.Prompts[0]);
        Assert.Contains("Kết thúc vui hơn", llmClient.Prompts[0]);
        Assert.DoesNotContain("fresh, distinct", llmClient.Prompts[0]);
        // Bộ kiểm so bản cũ với bản mới.
        Assert.Contains("Kết cũ", llmClient.Prompts[1]);
        Assert.Contains("The Kind Fox", llmClient.Prompts[1]);
    }

    [Fact]
    public async Task Revision_that_skips_the_wish_is_written_again_with_the_missing_point()
    {
        var llmClient = new StubLlmClient(ValidJson, RequestSkipped, ValidJson.Replace("The Kind Fox", "Happy Kind Fox"), RequestDone);
        var response = await CreateHandler(llmClient).HandleAsync(RevisionRequest());

        Assert.Equal("Happy Kind Fox", response.Title);
        Assert.Equal(2, response.Metadata.AttemptCount);
        Assert.Contains("Kết thúc vẫn buồn", llmClient.Prompts[2]);
    }

    [Fact]
    public async Task Revision_that_never_follows_the_wish_is_rejected()
    {
        var llmClient = new StubLlmClient(ValidJson, RequestSkipped, ValidJson, RequestSkipped, ValidJson, RequestSkipped);
        var exception = await Assert.ThrowsAsync<OutlineRejectedException>(() => CreateHandler(llmClient).HandleAsync(RevisionRequest()));

        Assert.Equal("OUTLINE_REQUEST_NOT_MET", exception.ReasonCode);
        Assert.Equal(6, llmClient.CallCount);
    }

    [Theory]
    [InlineData(80, 2)]
    [InlineData(81, 1)]
    public async Task Broken_draft_is_not_written_again_when_core_would_stop_waiting(int secondsPerCall, int calls)
    {
        var clock = new ManualClock();
        var llmClient = new StubLlmClient("not-json", ValidJson) { OnCall = _ => clock.Advance(secondsPerCall) };
        var logs = new CaptureLogger();

        var run = CreateHandler(llmClient, logs, clock).HandleAsync(ValidRequest());

        if (calls == 2) Assert.Equal("The Kind Fox", (await run).Title);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        Assert.Equal(calls, llmClient.CallCount);
        Assert.Contains("WillRetry=" + (calls == 2), Assert.Single(logs.Entries).Message);
    }

    [Fact]
    public async Task Every_call_is_stopped_before_core_stops_waiting()
    {
        var clock = new ManualClock();
        var llmClient = new StubLlmClient("not-json", ValidJson)
        {
            OnCall = token => { clock.Advance(75); token.ThrowIfCancellationRequested(); }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler(llmClient, clock: clock).HandleAsync(ValidRequest()));

        Assert.Equal(2, llmClient.CallCount);
    }

    private static string Relation(string problem = "", string part = "") => JsonSerializer.Serialize(
        new[] { "title", "topic", "characters", "lesson" }.ToDictionary(x => x, x => new { fits = x != part, problem = x == part ? problem : "" }));

    private static GenerateOutlineRequest KeepTitleRequest() => ValidRequest() with
    {
        PreviousTitle = "Cáo cũ", PreviousOutline = new StoryOutlineDto("Mở cũ", "Giữa cũ", "Kết cũ"), KeepTitle = true,
        EarlierOutlines = [new StoryOutlineDto("Mở đầu tiên", "Giữa đầu tiên", "Kết đầu tiên")]
    };

    [Fact]
    public async Task Rewrite_keeps_the_title_exactly_and_asks_for_new_events_that_fit_it()
    {
        var llmClient = new StubLlmClient(ValidJson);
        var response = await CreateHandler(llmClient).HandleAsync(KeepTitleRequest());

        // AI trả tên khác vẫn giữ đúng tên người dùng đang có.
        Assert.Equal("Cáo cũ", response.Title);
        Assert.Equal("B", response.Outline.Development);
        Assert.Contains("keeps the title \"Cáo cũ\"", llmClient.Prompts[0]);
        Assert.DoesNotContain("a different title", llmClient.Prompts[0]);
        Assert.Contains("\"earlierOutlines\":[{", llmClient.Prompts[0]);
        Assert.Contains("any outline in earlierOutlines", llmClient.Prompts[0]);
        // Bộ soát nhận tên giữ lại, ý tưởng, bài học và dàn ý mới.
        var check = Assert.Single(llmClient.RelationPrompts);
        Assert.Contains("\"keptTitle\":\"Cáo cũ\"", check);
        Assert.Contains("\"topic\":\"sharing\"", check);
        Assert.Contains("\"lesson\":\"kindness\"", check);
        Assert.Contains("Diễn biến: B", check);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("topic")]
    [InlineData("characters")]
    [InlineData("lesson")]
    public async Task Rewrite_that_drifts_is_written_again_with_the_reason(string part)
    {
        var llmClient = new StubLlmClient(ValidJson, ValidJson.Replace("\"B\"", "\"B2\"")) { Relations = [Relation("Lệch ở đây", part), Relation()] };
        var response = await CreateHandler(llmClient).HandleAsync(KeepTitleRequest());

        Assert.Equal("B2", response.Outline.Development);
        Assert.Equal(2, response.Metadata.AttemptCount);
        Assert.Contains("Lệch ở đây", llmClient.Prompts[1]);
    }

    [Theory]
    [InlineData("title", "OUTLINE_TITLE_NOT_FIT")]
    [InlineData("lesson", "OUTLINE_RELATION_NOT_MET")]
    public async Task Rewrite_that_keeps_drifting_is_rejected_with_its_reason(string part, string code)
    {
        var bad = Relation("Lệch ở đây", part);
        var llmClient = new StubLlmClient(ValidJson, ValidJson, ValidJson) { Relations = [bad, bad, bad] };
        var exception = await Assert.ThrowsAsync<OutlineRejectedException>(() => CreateHandler(llmClient).HandleAsync(KeepTitleRequest()));

        Assert.Equal(code, exception.ReasonCode);
        Assert.Contains("Lệch ở đây", exception.Message);
        Assert.Equal(3, llmClient.CallCount);
    }

    [Fact]
    public async Task Rewrite_without_keeping_the_title_gets_a_new_title_but_is_still_checked()
    {
        // Không giữ tên thì ý kiến của bộ soát về tên không tính.
        var llmClient = new StubLlmClient(ValidJson) { Relations = [Relation("Tên lệch", "title")] };
        var response = await CreateHandler(llmClient).HandleAsync(KeepTitleRequest() with { KeepTitle = false });

        Assert.Equal("The Kind Fox", response.Title);
        Assert.Contains("a different title", llmClient.Prompts[0]);
        Assert.Contains("\"keptTitle\":\"\"", Assert.Single(llmClient.RelationPrompts));
    }

    [Fact]
    public async Task Revision_with_a_wish_is_also_checked_and_the_wish_wins()
    {
        var llmClient = new StubLlmClient(ValidJson, RequestDone.Replace("\"present\",\"quote\":\"Kind Fox\"", "\"whole\",\"quote\":\"\""));
        var response = await CreateHandler(llmClient).HandleAsync(RevisionRequest() with { KeepTitle = true, RevisionInstruction = "Cho Kind Fox vui hơn" });

        Assert.Equal("Cáo cũ", response.Title);
        Assert.Contains("keeps the title", llmClient.Prompts[0]);
        Assert.Contains("\"authorRequest\":\"Cho Kind Fox vui hơn\"", Assert.Single(llmClient.RelationPrompts));
    }

    [Fact]
    public async Task Broken_relation_check_is_asked_once_more_and_never_skipped()
    {
        var llmClient = new StubLlmClient(ValidJson) { Relations = ["{}", Relation()] };
        await CreateHandler(llmClient).HandleAsync(KeepTitleRequest());
        Assert.Equal(2, llmClient.RelationPrompts.Count);

        var broken = new StubLlmClient(ValidJson, ValidJson, ValidJson) { Relations = ["{}", "{}", "{}", "{}", "{}", "{}"] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler(broken).HandleAsync(KeepTitleRequest()));
    }

    [Fact]
    public async Task First_outline_is_not_checked_against_anything()
    {
        var llmClient = new StubLlmClient();
        await CreateHandler(llmClient).HandleAsync(ValidRequest() with { KeepTitle = true });
        Assert.Empty(llmClient.RelationPrompts);
        Assert.DoesNotContain("keeps the title", llmClient.Prompts[0]);
    }

    [Fact]
    public async Task Accepted_rewrite_tells_which_parts_were_checked()
    {
        var kept = KeepTitleRequest();
        async Task<IReadOnlyList<string>?> PartsOf(GenerateOutlineRequest request, params string[] responses) =>
            (await CreateHandler(new StubLlmClient(responses.Length == 0 ? [ValidJson] : responses)).HandleAsync(request)).CheckedParts;

        // Người dùng không nhập nhân vật thì không được nói là đã đúng nhân vật.
        Assert.Equal(["topic", "lesson", "title"], await PartsOf(kept));
        Assert.Equal(["topic", "characters", "lesson", "title"],
            await PartsOf(kept with { StoryParameters = kept.StoryParameters with { Characters = ["Mít"] } }));
        Assert.Equal(["topic", "lesson"], await PartsOf(kept with { KeepTitle = false }));
        Assert.Equal(["request", "topic", "lesson"], await PartsOf(RevisionRequest(), ValidJson, RequestDone));
        Assert.Null(await PartsOf(ValidRequest()));
    }

    [Fact]
    public async Task Rejected_draft_logs_which_part_drifted_and_keeps_the_story_text_at_debug_level()
    {
        var logs = new CaptureLogger();
        var llmClient = new StubLlmClient(ValidJson, ValidJson) { Relations = [Relation("Bé An không có trong\ndàn ý", "characters"), Relation()] };
        await CreateHandler(llmClient, logs).HandleAsync(KeepTitleRequest());

        var warning = Assert.Single(logs.Entries, entry => entry.Level > LogLevel.Debug);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("Attempt=1", warning.Message);
        Assert.Contains("Parts=characters", warning.Message);
        Assert.Contains("WillRetry=True", warning.Message);
        Assert.DoesNotContain("Bé An", warning.Message);
        var reason = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Debug);
        Assert.Contains("Bé An không có trong", reason.Message);
        // Chữ do AI viết không được tự xuống dòng để giả thành một dòng log khác.
        Assert.DoesNotContain("\n", reason.Message);
    }

    [Fact]
    public async Task Every_rejected_draft_is_logged_and_the_last_one_is_marked_final()
    {
        var logs = new CaptureLogger();
        var bad = Relation("Lệch ở đây", "title");
        var llmClient = new StubLlmClient(ValidJson, ValidJson, ValidJson) { Relations = [bad, bad, bad] };
        await Assert.ThrowsAsync<OutlineRejectedException>(() => CreateHandler(llmClient, logs).HandleAsync(KeepTitleRequest()));

        var warnings = logs.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToArray();
        Assert.Equal(3, warnings.Length);
        Assert.All(warnings, message => Assert.Contains("Parts=title", message));
        Assert.Contains("WillRetry=True", warnings[1]);
        Assert.Contains("Attempt=3", warnings[2]);
        Assert.Contains("WillRetry=False", warnings[2]);
    }

    [Fact]
    public async Task Draft_that_skips_the_wish_and_drifts_logs_both_reasons()
    {
        var logs = new CaptureLogger();
        var llmClient = new StubLlmClient(ValidJson, RequestSkipped, ValidJson, RequestDone) { Relations = [Relation("Bài học khác", "lesson"), Relation()] };
        await CreateHandler(llmClient, logs).HandleAsync(RevisionRequest());

        Assert.Contains("Parts=request,lesson", Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Warning).Message);
        var reason = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Debug).Message;
        Assert.Contains("Kết thúc vẫn buồn", reason);
        Assert.Contains("Bài học khác", reason);
    }

    [Fact]
    public async Task Unusable_draft_logs_only_the_error_type_and_an_accepted_one_logs_nothing()
    {
        var logs = new CaptureLogger();
        await CreateHandler(new StubLlmClient("{\"title\":\"Chữ bí mật", ValidJson), logs).HandleAsync(ValidRequest());
        var warning = Assert.Single(logs.Entries);
        Assert.Contains("Attempt=1", warning.Message);
        Assert.Contains("ErrorType=JsonException", warning.Message);
        Assert.DoesNotContain("bí mật", warning.Message);

        var clean = new CaptureLogger();
        await CreateHandler(new StubLlmClient(ValidJson), clean).HandleAsync(KeepTitleRequest());
        Assert.Empty(clean.Entries);
    }

    private static AiGenerationSnapshot Snapshot(IReadOnlyDictionary<string, string> templates) => new()
    {
        PromptCatalogVersionId = 2,
        PromptVersionNo = "catalog-v1",
        Templates = templates,
        Config = new AiGenerationConfigSnapshot { MaxTitleLength = 300 }
    };

    private static GenerateOutlineHandler CreateHandler(StubLlmClient llmClient, ILogger<GenerateOutlineHandler>? logger = null, TimeProvider? clock = null)
    {
        var options = Options.Create(new OutlineGenerationOptions { BaseRetryDelaySeconds = 0 });
        return new GenerateOutlineHandler(
            llmClient,
            new StubPromptProvider(),
            new RuleBasedOutlineOutputGuardrail(options),
            options,
            logger,
            clock);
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

    [Fact]
    public async Task Handle_RewritesBrokenVietnameseInsteadOfReturningIt()
    {
        var broken = """{"title":"Dướì nắng sớm","outline":{"opening":"Cậu vốn yáu thích vẽ.","development":"B","ending":"C"}}""";
        var clean = """{"title":"Dưới nắng sớm","outline":{"opening":"Cậu vốn yêu thích vẽ.","development":"B","ending":"C"}}""";
        var llmClient = new StubLlmClient(broken, clean);

        var response = await CreateHandler(llmClient).HandleAsync(ValidRequest());

        Assert.Equal(2, llmClient.CallCount);
        Assert.Equal("Dưới nắng sớm", response.Title);
        Assert.Contains("Vietnamese spelling", llmClient.LastPrompt);
    }

    [Fact]
    public async Task Handle_NeverReturnsBrokenVietnameseWhenEveryAttemptIsBroken()
    {
        var broken = """{"title":"Hộp búñt màu","outline":{"opening":"A","development":"B","ending":"C"}}""";
        var llmClient = new StubLlmClient(broken, broken, broken);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler(llmClient).HandleAsync(ValidRequest()));

        Assert.Equal("AI_OUTPUT_BROKEN_VIETNAMESE", error.InnerException?.Message);
        Assert.DoesNotContain("búñt", error.ToString());
    }

    /// <summary>Đồng hồ chỉnh tay: tua tới đâu thì hẹn giờ tới hạn chạy tới đó.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _now;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => _now;
        public void Advance(int seconds)
        {
            _now += seconds;
            foreach (var timer in _timers.Where(x => x.Due <= _now).ToArray()) timer.Fire();
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }
        private sealed class ManualTimer(ManualClock clock, Action fire) : ITimer
        {
            public double Due { get; private set; } = double.MaxValue;
            public void Fire() { Due = double.MaxValue; fire(); }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime < TimeSpan.Zero ? double.MaxValue : clock._now + dueTime.TotalSeconds;
                return true;
            }
            public void Dispose() => Due = double.MaxValue;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class CaptureLogger : ILogger<GenerateOutlineHandler>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class StubLlmClient(params string[] responses) : ILlmClient
    {
        private readonly Queue<string> _responses = new(responses.Length == 0 ? [ValidJson] : responses);
        public int CallCount { get; private set; }
        public string LastPrompt { get; private set; } = string.Empty;
        public List<string> Prompts { get; } = [];
        /// <summary>Lượt soát ý tưởng/nhân vật/bài học tính riêng; không khai báo thì coi như khớp.</summary>
        public Queue<string>? RelationQueue { get; private set; }
        public string[] Relations { init => RelationQueue = new(value); }
        public List<string> RelationPrompts { get; } = [];
        public Action<CancellationToken>? OnCall { get; init; }

        public Task<LlmGenerationResult> GenerateStructuredAsync(
            string prompt,
            string schemaName,
            JsonElement schema,
            CancellationToken cancellationToken = default)
        {
            if (schemaName == "outline_relation_check")
            {
                RelationPrompts.Add(prompt);
                return Task.FromResult(new LlmGenerationResult(RelationQueue?.Dequeue() ?? Relation(), "mock", "mock-model", "1", 1, 1, 1));
            }
            CallCount++;
            LastPrompt = prompt;
            Prompts.Add(prompt);
            OnCall?.Invoke(cancellationToken);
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
