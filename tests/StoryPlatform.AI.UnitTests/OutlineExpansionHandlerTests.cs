using System.Text.Json;
using StoryPlatform.AI.Application.Abstractions.LLM;
using StoryPlatform.AI.Application.CreatorAssistance;
using StoryPlatform.AI.Application.OutlineExpansion;
using StoryPlatform.AI.Domain.Generation;
using StoryPlatform.Contracts.AI.CreatorAssistance;
using StoryPlatform.Contracts.AI.OutlineExpansion;
using Xunit;

namespace StoryPlatform.AI.UnitTests;

public sealed class OutlineExpansionHandlerTests
{
    private static OutlineExpansionAiRequest Request => new("vi", "6-8", 8, "free", new("Truyện", "Thỏ tìm bóng."),
        13, new(null, null, [new("events", "Diễn biến", [new("event", "Sự kiện", "Mất bóng"),
            new("emo", "Cảm xúc", "Buồn")])]), "events", null, new([], []), null);

    [Fact]
    public async Task Returns_validated_section_after_both_stages()
    {
        var llm = new FakeLlm("""{"text":"Thỏ mất bóng nên buồn.","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""");
        var result = await new OutlineExpansionHandler(llm).HandleAsync(Request, default);
        Assert.Equal("SectionDraft", result.ResultType);
        Assert.Equal("outline-expansion-v1", result.PromptVersion);
        Assert.Equal(2, llm.Calls);
        Assert.Contains("OUTLINE_DATA", llm.Prompts[0]);
    }

    [Fact]
    public async Task Rejects_inappropriate_safety_result()
    {
        var llm = new FakeLlm("""{"text":"Thỏ buồn.","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""",
            """{"isAppropriate":false}""");
        var error = await Assert.ThrowsAsync<AssistanceOutputException>(() => new OutlineExpansionHandler(llm).HandleAsync(Request, default));
        Assert.Equal("AI_OUTPUT_REJECTED", error.Code);
    }

    [Fact]
    public async Task Rejects_missing_line_before_safety_stage()
    {
        var llm = new FakeLlm("""{"text":"Thỏ buồn.","coveredLineKeys":["event"],"warnings":[],"assumptions":[]}""");
        var error = await Assert.ThrowsAsync<AssistanceOutputException>(() => new OutlineExpansionHandler(llm).HandleAsync(Request, default));
        Assert.Equal("AI_OUTPUT_INVALID", error.Code);
        Assert.Equal(1, llm.Calls);
    }

    [Fact]
    public async Task Asks_again_once_when_the_words_are_broken_and_sends_Vietnamese_as_typed()
    {
        var llm = new FakeLlm("""{"text":"Thỏ mất búñt nên buồn.","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""",
            """{"text":"Thỏ mất bút nên buồn.","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""");
        // Lần gọi thứ ba là kiểm tra an toàn, bản giả trả lại chữ của lần hai nên bị từ chối ở bước đó.
        await Assert.ThrowsAsync<AssistanceOutputException>(() => new OutlineExpansionHandler(llm).HandleAsync(Request, default));
        Assert.Equal(3, llm.Calls);
        Assert.Contains("Thỏ tìm bóng.", llm.Prompts[0]);
        Assert.Contains("Thỏ mất bút nên buồn.", llm.Prompts[2]);
    }

    private sealed class FakeLlm(string draft, string safety = """{"isAppropriate":true}""") : ILlmClient
    {
        public int Calls { get; private set; }
        public List<string> Prompts { get; } = [];
        public Task<LlmGenerationResult> GenerateStructuredAsync(string prompt, string schemaName, JsonElement schema,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Prompts.Add(prompt);
            return Task.FromResult(new LlmGenerationResult(Calls == 1 ? draft : safety, "fake-provider", "fake-model", "v1", 0, 0, 1));
        }
    }
}
