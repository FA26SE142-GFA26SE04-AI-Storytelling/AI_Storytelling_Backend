using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StoryPlatform.AI.Application.Abstractions.LLM;
using StoryPlatform.AI.Application.ContentGeneration;
using StoryPlatform.AI.Application.OutlineGeneration;
using StoryPlatform.AI.Domain.Generation;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using Xunit;

namespace StoryPlatform.AI.IntegrationTests;

/// <summary>Nhờ AI sửa một phần dàn ý: chỉ trả bản đã kiểm là làm đúng lời dặn.</summary>
public sealed class EditOutlineSectionHandlerTests
{
    private const string Original = "Mít và Na tìm thấy bản đồ cũ. Hai bạn cãi nhau vì ai cũng muốn giữ bản đồ.";
    private const string Edited = "Mít và Na tìm thấy bản đồ cũ. Chú mèo Mun chạy tới ngồi lên bản đồ làm hai bạn bật cười.";

    [Fact]
    public async Task Returns_the_edited_part_when_the_check_proves_the_request_was_done()
    {
        var llm = new QueueLlm(Write(Edited, "Đã thêm mèo Mun."), Check(Met("Thêm chú mèo tên Mun", "Chú mèo Mun chạy tới")));

        var result = await Handler(llm).HandleAsync(Request());

        Assert.True(result.Fulfilled);
        Assert.Equal(Edited, result.Text);
        Assert.Equal("Đã thêm mèo Mun.", result.Explanation);
        Assert.Empty(result.Unmet);
        Assert.Equal("req-1", result.RequestId);
        Assert.Equal(["outline_section_edit", "outline_request_check"], llm.Schemas);
        // Cả bước viết lẫn bước kiểm đều phải đọc nguyên lời dặn.
        Assert.All(llm.Prompts, prompt => Assert.Contains("Thêm chú mèo tên Mun", prompt));
        Assert.Contains("Kết thúc cũ", llm.Prompts[0]);
    }

    [Fact]
    public async Task Rewrites_with_the_missing_point_when_the_first_version_skips_it()
    {
        var llm = new QueueLlm(
            Write("Mít và Na tìm thấy bản đồ rất cũ."), Check(Unmet("Thêm chú mèo tên Mun", "Chưa có chú mèo nào")),
            Write(Edited), Check(Met("Thêm chú mèo tên Mun", "chú mèo Mun")));

        var result = await Handler(llm).HandleAsync(Request());

        Assert.True(result.Fulfilled);
        Assert.Equal(Edited, result.Text);
        Assert.Contains("Chưa có chú mèo nào", llm.Prompts[2]);
    }

    [Fact]
    public async Task Returns_no_text_and_says_what_is_missing_when_no_version_does_the_request()
    {
        var llm = new QueueLlm(Enumerable.Range(1, 3).SelectMany(i => new[]
        {
            Write($"Bản thử số {i}."), Check(Met("Giữ tên Mít", $"Bản thử số {i}"), Unmet("Thêm chú mèo tên Mun", "Chưa có chú mèo nào"))
        }).ToArray());

        var result = await Handler(llm).HandleAsync(Request());

        Assert.False(result.Fulfilled);
        Assert.Empty(result.Text);
        var unmet = Assert.Single(result.Unmet);
        Assert.Contains("Thêm chú mèo tên Mun", unmet);
        Assert.Equal(6, llm.Prompts.Count);
    }

    [Theory]
    // Bộ kiểm nói "đã làm" nhưng câu trích không có trong bản mới.
    [InlineData("present", "chú mèo Mun kêu meo meo")]
    // Nói "đã bỏ" nhưng chữ đó vẫn còn nguyên.
    [InlineData("removed", "tìm thấy bản đồ cũ")]
    // Nói "đã bỏ" một điều vốn không có trong bản cũ.
    [InlineData("removed", "con rồng lửa")]
    [InlineData("present", "")]
    public async Task Does_not_trust_a_check_whose_proof_is_wrong(string evidence, string quote)
    {
        var lie = Check(new { requirement = "Thêm chú mèo tên Mun", met = true, evidence, quote, problem = "" });
        var llm = new QueueLlm(Write(Edited), lie, Write(Edited), lie, Write(Edited), lie);

        var result = await Handler(llm).HandleAsync(Request());

        Assert.False(result.Fulfilled);
        Assert.Empty(result.Text);
        Assert.Equal(6, llm.Prompts.Count);
    }

    [Fact]
    public async Task Accepts_a_removal_that_is_really_gone_and_a_change_of_the_whole_part()
    {
        var llm = new QueueLlm(Write("Mít và Na cùng giữ bản đồ."), Check(
            new { requirement = "Bỏ cảnh cãi nhau", met = true, evidence = "removed", quote = "Hai bạn cãi nhau", problem = "" },
            new { requirement = "Viết ngắn lại", met = true, evidence = "whole", quote = "", problem = "" }));

        var result = await Handler(llm).HandleAsync(Request() with { Instruction = "Bỏ cảnh cãi nhau, viết ngắn lại" });

        Assert.True(result.Fulfilled);
        // Số chữ do máy đếm để bộ kiểm không phải đoán "ngắn hơn".
        Assert.Contains("\"beforeWords\":19", llm.Prompts[1]);
        Assert.Contains("\"afterWords\":7", llm.Prompts[1]);
    }

    [Fact]
    public async Task Does_not_ask_the_checker_about_an_unchanged_part()
    {
        var llm = new QueueLlm(Write("  " + Original + " "), Write(Edited), Check(Met("Thêm chú mèo tên Mun", "chú mèo Mun")));

        var result = await Handler(llm).HandleAsync(Request());

        Assert.True(result.Fulfilled);
        Assert.Equal(["outline_section_edit", "outline_section_edit", "outline_request_check"], llm.Schemas);
    }

    [Fact]
    public async Task Refused_request_stops_after_a_second_unchanged_version_and_tells_the_reason()
    {
        const string reason = "Đánh nhau bằng dao không an toàn cho trẻ nên tôi giữ nguyên đoạn này.";
        var llm = new QueueLlm(Write(Original, reason), Write(Original, reason));

        var result = await Handler(llm).HandleAsync(Request() with { Instruction = "Cho Mít lấy dao đánh nhau" });

        Assert.False(result.Fulfilled);
        Assert.Empty(result.Text);
        Assert.Equal([reason], result.Unmet);
        Assert.Equal(2, llm.Prompts.Count);
    }

    [Fact]
    public async Task Checker_compares_the_new_text_with_the_setting_box()
    {
        var llm = new QueueLlm(Write(Edited), Check(Met("Thêm chú mèo", "Chú mèo Mun")));
        await Handler(llm).HandleAsync(Request());
        Assert.Contains("\"Ô Bối cảnh\":\"Sân trường\"", llm.Prompts[1]);
    }

    [Fact]
    public async Task Writes_again_when_things_nobody_asked_for_were_changed()
    {
        var llm = new QueueLlm(
            Write("Lan tìm thấy bản đồ. Chú mèo Mun chạy tới."), Check([Met("Thêm chú mèo", "Chú mèo Mun")], otherChanges: ["Đổi tên Mít thành Lan"]),
            Write(Edited), Check(Met("Thêm chú mèo", "Chú mèo Mun")));

        var result = await Handler(llm).HandleAsync(Request());

        Assert.Equal(Edited, result.Text);
        Assert.Empty(result.Notes);
        Assert.Contains("Đổi tên Mít thành Lan", llm.Prompts[2]);
    }

    [Fact]
    public async Task Tells_the_user_about_extra_changes_that_remain()
    {
        var extra = Check([Met("Thêm chú mèo", "Chú mèo Mun")], otherChanges: ["Đổi tên Mít thành Lan"]);
        var llm = new QueueLlm(Write("Lan thấy bản đồ. Chú mèo Mun tới."), extra, Write("Lan gặp Chú mèo Mun."), extra, Write("Lan và Chú mèo Mun."), extra);

        var result = await Handler(llm).HandleAsync(Request());

        Assert.True(result.Fulfilled);
        Assert.Equal("Lan thấy bản đồ. Chú mèo Mun tới.", result.Text);
        Assert.Contains(result.Notes, note => note.Contains("Đổi tên Mít thành Lan"));
    }

    [Fact]
    public async Task Warns_about_other_parts_that_no_longer_fit_and_names_missing_from_the_character_box()
    {
        var llm = new QueueLlm(Write(Edited), Check([Met("Thêm chú mèo", "Chú mèo Mun")],
            conflict: "Phần Kết thúc chưa nhắc tới mèo Mun.", newCharacters: ["Mun", "Mít", "Rồng Lửa"]));

        var result = await Handler(llm).HandleAsync(Request());

        Assert.Contains("Phần Kết thúc chưa nhắc tới mèo Mun.", result.Notes);
        // Mít đã có trong ô Nhân vật; Rồng Lửa không hề có trong bản mới.
        var characters = Assert.Single(result.Notes, note => note.Contains("ô Nhân vật"));
        Assert.Contains("Mun", characters);
        Assert.DoesNotContain("Mít", characters);
        Assert.DoesNotContain("Rồng", characters);
    }

    [Fact]
    public async Task Does_not_mention_the_character_box_when_it_is_empty()
    {
        var llm = new QueueLlm(Write(Edited), Check([Met("Thêm chú mèo", "Chú mèo Mun")], newCharacters: ["Mun"]));
        Assert.Empty((await Handler(llm).HandleAsync(Request() with { Characters = [] })).Notes);
    }

    [Theory]
    [InlineData("Mít và Na có một sức mạnh yáu ớt, chú mèo Mun tới.")]
    [InlineData("Mít và Na准备gặp chú mèo Mun.")]
    [InlineData("")]
    public async Task Broken_text_is_written_again(string broken)
    {
        var llm = new QueueLlm(Write(broken), Write(Edited), Check(Met("Thêm chú mèo", "Chú mèo Mun")));
        Assert.Equal(Edited, (await Handler(llm).HandleAsync(Request())).Text);
    }

    [Fact]
    public async Task Fails_instead_of_returning_unchecked_text_when_the_check_is_unavailable()
    {
        var llm = new QueueLlm(Write(Edited), "not-json", "not-json");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Handler(llm).HandleAsync(Request()));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("http-refused")]
    [InlineData("json")]
    [InlineData("vietnamese")]
    public async Task Keeps_the_version_that_did_the_request_when_the_next_round_fails(string failure)
    {
        var bad = failure switch { "json" => "not-json", "vietnamese" => Write("Một sức mạnh yáu ớt."), _ => failure };
        var llm = new QueueLlm(Write("Lan thấy bản đồ. Chú mèo Mun tới."),
            Check([Met("Thêm chú mèo", "Chú mèo Mun")], otherChanges: ["Đổi tên Mít thành Lan"]), bad, bad);

        var result = await Handler(llm).HandleAsync(Request());

        Assert.True(result.Fulfilled);
        Assert.Equal("Lan thấy bản đồ. Chú mèo Mun tới.", result.Text);
        Assert.Contains(result.Notes, note => note.Contains("Đổi tên Mít thành Lan"));
    }

    [Fact]
    public async Task Says_what_is_missing_when_the_next_round_fails()
    {
        var llm = new QueueLlm(Write("Mít và Na tìm thấy bản đồ rất cũ."), Check(Unmet("Thêm chú mèo tên Mun", "Chưa có chú mèo nào")), "http", "http");

        var result = await Handler(llm).HandleAsync(Request());

        Assert.False(result.Fulfilled);
        Assert.Contains("Chưa có chú mèo nào", Assert.Single(result.Unmet));
    }

    [Fact]
    public async Task Cancelling_still_stops_a_later_round()
    {
        using var caller = new CancellationTokenSource();
        var llm = new QueueLlm(Write("Lan thấy bản đồ. Chú mèo Mun tới."),
            Check([Met("Thêm chú mèo", "Chú mèo Mun")], otherChanges: ["Đổi tên Mít thành Lan"]), "cancel") { Caller = caller };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler(llm).HandleAsync(Request(), caller.Token));
    }

    [Theory]
    [InlineData("title", "Thêm mèo")]
    [InlineData("opening", "   ")]
    public async Task Invalid_request_never_reaches_the_ai(string section, string instruction)
    {
        var llm = new QueueLlm();
        await Assert.ThrowsAsync<ArgumentException>(() => Handler(llm).HandleAsync(Request() with { Section = section, Instruction = instruction }));
        Assert.Empty(llm.Prompts);
    }

    private static EditOutlineSectionRequest Request() => new()
    {
        RequestId = "req-1", AgeBand = "6-8", ReadingLevel = "2", VocabularyLevel = "level_2", Language = "vi",
        Title = "Tấm bản đồ cũ", Lesson = "Biết chia sẻ",
        Outline = new StoryOutlineDto("Mở đầu cũ", Original, "Kết thúc cũ"),
        Section = "development", Instruction = "Thêm chú mèo tên Mun",
        Characters = ["Mít – cậu bé tò mò", "Na – cô bé chăm chỉ"], Setting = "Sân trường"
    };

    private static EditOutlineSectionHandler Handler(QueueLlm llm) =>
        new(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 })));

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Write(string text, string explanation = "") => JsonSerializer.Serialize(new { text, explanation }, Json);
    private static object Met(string requirement, string quote) => new { requirement, met = true, evidence = "present", quote, problem = "" };
    private static object Unmet(string requirement, string problem) => new { requirement, met = false, evidence = "present", quote = "", problem };
    private static string Check(params object[] requirements) => Check(requirements, null);
    private static string Check(object[] requirements, string[]? otherChanges = null, string conflict = "", string[]? newCharacters = null) =>
        JsonSerializer.Serialize(new { requirements, otherChanges = otherChanges ?? [], conflict, newCharacters = newCharacters ?? [] }, Json);

    private sealed class QueueLlm(params string[] outputs) : ILlmClient
    {
        private readonly Queue<string> _outputs = new(outputs);
        public List<string> Prompts { get; } = [];
        public List<string> Schemas { get; } = [];
        public CancellationTokenSource? Caller { get; init; }

        public Task<LlmGenerationResult> GenerateStructuredAsync(string prompt, string schemaName, JsonElement schema, CancellationToken cancellationToken = default)
        {
            Prompts.Add(prompt);
            Schemas.Add(schemaName);
            var output = _outputs.Dequeue();
            if (output == "http") throw new HttpRequestException("busy", null, System.Net.HttpStatusCode.ServiceUnavailable);
            if (output == "http-refused") throw new HttpRequestException("refused", null, System.Net.HttpStatusCode.Forbidden);
            if (output == "cancel") { Caller!.Cancel(); cancellationToken.ThrowIfCancellationRequested(); }
            return Task.FromResult(new LlmGenerationResult(output, "mock", "mock-model", "1", 10, 20, 5));
        }
    }
}
