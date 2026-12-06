# Parent Outline Expansion Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Sau khi phụ huynh lập xong dàn ý có cấu trúc, AI viết từng đoạn truyện (một section mỗi lần) từ dàn ý đó; phụ huynh xem, sửa và chèn vào bản nháp; giai đoạn 2 tận dụng dàn ý làm ngữ cảnh sinh hình minh hoạ.

**Architecture:** Một luồng riêng, dùng lại hạ tầng của AI hỗ trợ viết hiện tại (access policy, cancellation registry, lease, rate limit, quota, AI client nội bộ, hai-pha generate + safety). Không sửa `StoryAssistanceService*`, `CreatorAssistanceHandler`, `AssistanceValidation`, `AssistanceAiRequest` và các route `assistance-tasks`. Một bảng mới `parent_outline_expansions` (mỗi dòng = một lần sinh một section), một endpoint AI mới `api/ai/outline-expansion`, bộ route mới `api/v1/parent/stories/{storyId}/outline-expansions`.

**Tech Stack:** .NET 10, EF Core + Npgsql (jsonb, snake_case), xUnit + Moq, kiến trúc `StoryPlatform.Api/Application/Domain/Infrastructure` + `src/AI` + `StoryPlatform.Contracts`.

**Spec:** `docs/superpowers/specs/2026-12-03-parent-outline-expansion-design.md`

## Global Constraints

- Mọi nội dung truyện cho trẻ phải được người duyệt (phụ huynh tự kiểm + các cổng hiện có) trước khi tới trẻ; luồng này chỉ trả **bản nháp đề xuất**, không tự lưu vào truyện.
- Guardrail an toàn không được bỏ qua: pha safety (`isAppropriate`) và `ChildPolicy` (blocked/restricted categories) luôn chạy ở AI side; Core kiểm lại kết quả bằng `OutlineExpansionValidation`.
- Không log nội dung phụ huynh (outline, snapshot, text AI).
- Route prefix: `api/v1/parent/stories/{storyId:int}/outline-expansions`; permission `Parent.StoryAuthor`; rate limit `RateLimitPolicies.Ai`.
- Giới hạn outline: ≤ 8 section, ≤ 30 line, `Value` ≤ 500, `Label` ≤ 200, `Key` khớp `^[a-z_]+$`, tổng ≤ 6000 ký tự, 7 `SupportGroup` hợp lệ (`starting_point`, `opening`, `events`, `emotion`, `dialogue`, `transition`, `ending`), không trùng `SupportGroup` (SupportGroup chính là `SectionKey`), không trùng `Key`, line rỗng bị bỏ.
- `MaximumSectionCharacters` mặc định 1500, tối đa 3000. `RemainingWordBudget = ChildPolicy.MaxStoryWords − số từ bản nháp`; ≤ 0 → `STORY_LENGTH_LIMIT_REACHED`.
- Quota: mỗi cặp (story, outline-hash) mỗi ngày (giờ VN) tính 1 lượt `WritingAssistPerDay`; tối đa 3 lần sinh mỗi section mỗi outline mỗi ngày.
- `PromptVersion` AI: `outline-expansion-v1`. Mã lỗi mới: `OUTLINE_INVALID`, `OUTLINE_SECTION_NOT_FOUND`, `OUTLINE_SECTION_EMPTY`, `STORY_LENGTH_LIMIT_REACHED`, và (do quy tắc 3 lần/section ở Task 7) `OUTLINE_SECTION_DRAFT_LIMIT` (429); tái dùng `ASSISTANCE_RATE_LIMIT`, `ASSISTANCE_DAILY_LIMIT`, `EDITOR_CONTEXT_STALE`, `STORY_REVISION_CONFLICT`, `OPERATION_PAYLOAD_CONFLICT`, `AI_TIMEOUT`, `AI_OUTPUT_INVALID`, `AI_OUTPUT_REJECTED`, `TASK_BUSY`, `TASK_REVISION_CONFLICT`.
- Chỉ thay đổi additive: một migration thêm bảng, không đổi schema cũ. Không thêm dependency mới.
- Không commit/push tự động (CLAUDE.md mục 3); plan này không có bước commit.
- Phạm vi ngoài: catalog template dàn ý (sub-project 1), tương tác, TTS, mọi thay đổi ở luồng Creator.

## File Structure

| Việc | Đường dẫn |
|---|---|
| Create | `src/Shared/StoryPlatform.Contracts/AI/OutlineExpansion/OutlineExpansionModels.cs` |
| Create | `src/Shared/StoryPlatform.Contracts/AI/OutlineExpansion/OutlineExpansionValidation.cs` |
| Create | `src/AI/StoryPlatform.AI.Application/OutlineExpansion/OutlineExpansionHandler.cs` |
| Create | `src/AI/StoryPlatform.AI.Api/Controllers/OutlineExpansionController.cs` |
| Create | `src/Core/StoryPlatform.Domain/Entities/ParentOutlineExpansion.cs` |
| Create | `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ParentOutlineExpansionConfiguration.cs` |
| Create | `src/Core/StoryPlatform.Infrastructure/Migrations/20261205100000_AddParentOutlineExpansions.cs` (+ Designer, snapshot do `dotnet ef` sinh) |
| Create | `src/Core/StoryPlatform.Infrastructure/AI/OutlineExpansionAiClient.cs` |
| Create | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/OutlineExpansion/*` (DTOs, `IOutlineExpansionService`, `OutlineExpansionService`) |
| Create | `src/Core/StoryPlatform.Api/Controllers/ParentOutlineExpansionController.cs` |
| Create | `tests/StoryPlatform.UnitTests/OutlineExpansionValidationTests.cs`, `OutlineExpansionServiceTests.cs`, `OutlineExpansionContractTests.cs` |
| Create | `tests/StoryPlatform.AI.UnitTests/OutlineExpansionHandlerTests.cs` |
| Create | `docs/api/outline-expansion-api-test-guide.html` (từ `_template-api-test-guide.html`) |
| Modify | DI: Application, Infrastructure, AI.Application; `ApplicationDbContext`; `CreatorAssistanceOptions`; `PlanUsageService`; `ManualAuthoringService.Assistance.cs`; `AssistanceProvenanceReference`; `ParentAuthoringService.GenerateMediaAsync` (GĐ2); `endpoint-authorization.snapshot.json` |

> Đường dẫn chính xác của các file "Create" phía Core/AI phải khớp thư mục hiện có (xem Step 1 của từng Task); nếu lệch, theo thư mục chứa file cùng loại (ví dụ `StoryAssistanceTaskConfiguration`, `CreatorAssistanceAiClient`, `CreatorAssistanceController`).

---

### Task 1: Contracts — models + `OutlineExpansionValidation`

**Việc này làm gì (nói dễ hiểu):**
Định nghĩa "ngôn ngữ chung" giữa backend chính và dịch vụ AI: dàn ý phụ huynh gửi lên trông thế nào, yêu cầu gửi cho AI gồm gì, AI trả về gì. Đồng thời viết bộ luật kiểm tra: dàn ý có hợp lệ không (không quá dài, không trùng, đúng 7 nhóm), và đoạn văn AI trả về có sạch không (không rò mẫu `{{`, không có email, không lộ lời nhắc hệ thống, có bao phủ mọi ý của phụ huynh).

**Cần thêm / còn thiếu:**
- Đã có: `AssistanceValidation.Boundary/ValidateConstraints`, `AssistanceConstraints`, `ChildPolicy` trong `StoryPlatform.Contracts/AI/CreatorAssistance` (tái dùng, không sửa).
- Cần thêm: các record `OutlineInput/OutlineSection/OutlineLine`, `OutlineExpansionAiRequest/Result`, lớp `OutlineExpansionValidation`.
- Còn thiếu / ngoài phạm vi: gọi AI (Task 2, 4), lưu DB (Task 3), catalog template dàn ý (sub-project 1).

**Files:**
- Create: `src/Shared/StoryPlatform.Contracts/AI/OutlineExpansion/OutlineExpansionModels.cs`
- Create: `src/Shared/StoryPlatform.Contracts/AI/OutlineExpansion/OutlineExpansionValidation.cs`
- Test: `tests/StoryPlatform.UnitTests/OutlineExpansionValidationTests.cs`

**Interfaces:**
- Produces:
  - `record OutlineLine(string Key, string Label, string Value)`
  - `record OutlineSection(string SupportGroup, string Title, OutlineLine[] Lines)`
  - `record OutlineInput(string? TemplateId, string? CatalogVersion, OutlineSection[] Sections)`
  - `record OutlineExpansionAiRequest(string Language, string AgeBand, int? TargetAge, string Purpose, AssistanceSnapshot Snapshot, int CursorIndex, OutlineInput Outline, string SectionKey, string? Goal, AssistanceConstraints Constraints, ChildPolicy? ChildPolicy, int MaximumSectionCharacters = 1500, int RemainingWordBudget = int.MaxValue)`
  - `record OutlineExpansionAiResult(string ResultType, string Text, string[] CoveredLineKeys, string[] Warnings, string[] Assumptions, string Provider, string Model, string PromptVersion)`
  - `static class OutlineExpansionValidation { Outline(OutlineInput) : OutlineInput (đã bỏ line rỗng); Result(OutlineExpansionAiResult, OutlineSection section, int maxChars) : void }` — ném `ArgumentException` với message là mã lỗi (`OUTLINE_INVALID`, `AI_OUTPUT_INVALID`).
- Lưu ý: lấy tên/kiểu thật của `AssistanceSnapshot`, `ChildPolicy`, `AssistanceConstraints` từ `src/Shared/StoryPlatform.Contracts/AI/CreatorAssistance/*.cs` trước khi viết (Step 1).

- [ ] **Step 1: Đọc kiểu cần tái dùng**

Run: `grep -rn "record AssistanceAiRequest\|record AssistanceSnapshot\|record ChildPolicy\|record AssistanceConstraints\|static class AssistanceValidation" src/Shared/StoryPlatform.Contracts/AI`
Expected: in ra chữ ký thật; dùng đúng tên/tham số đó trong `OutlineExpansionAiRequest`.

- [ ] **Step 2: Viết test thất bại**

```csharp
using StoryPlatform.Contracts.AI.OutlineExpansion;
using Xunit;

namespace StoryPlatform.UnitTests;

public class OutlineExpansionValidationTests
{
    private static OutlineInput Valid() => new(null, null, [
        new("starting_point", "Mở đầu", [new("person", "Nhân vật chính là ai?", "Thỏ Bông")]),
        new("events", "Diễn biến", [new("event", "Chuyện gì xảy ra?", "Mất quả bóng"), new("empty", "Trống", "  ")])
    ]);

    [Fact]
    public void Outline_drops_empty_lines_and_keeps_valid_ones()
    {
        var result = OutlineExpansionValidation.Outline(Valid());
        Assert.Equal(2, result.Sections.Length);
        Assert.Single(result.Sections[1].Lines);
    }

    [Theory]
    [InlineData("bad_group")]
    public void Outline_rejects_unknown_group(string group)
    {
        var o = new OutlineInput(null, null, [new(group, "x", [new("a", "l", "v")])]);
        var ex = Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(o));
        Assert.Equal("OUTLINE_INVALID", ex.Message);
    }

    [Fact]
    public void Outline_rejects_duplicate_group_and_duplicate_key()
    {
        var dupGroup = new OutlineInput(null, null, [
            new("events", "a", [new("k1", "l", "v")]), new("events", "b", [new("k2", "l", "v")])]);
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(dupGroup));
        var dupKey = new OutlineInput(null, null, [
            new("events", "a", [new("k1", "l", "v"), new("k1", "l2", "v2")])]);
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(dupKey));
    }

    [Fact]
    public void Outline_rejects_bad_key_long_value_and_too_many_sections()
    {
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(
            new(null, null, [new("events", "a", [new("Bad-Key", "l", "v")])])));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(
            new(null, null, [new("events", "a", [new("k", "l", new string('x', 501))])])));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(new(null, null, [])));
    }

    private static OutlineExpansionAiResult Result(string text, params string[] covered) =>
        new("SectionDraft", text, covered, [], [], "p", "m", "outline-expansion-v1");
    private static OutlineSection Section => new("events", "Diễn biến",
        [new("event", "l", "Mất bóng"), new("emo", "l", "Buồn")]);

    [Fact]
    public void Result_accepts_covering_text() =>
        OutlineExpansionValidation.Result(Result("Thỏ mất bóng và buồn.", "event", "emo"), Section, 1500);

    [Theory]
    [InlineData("")]
    [InlineData("Xin chào {{name}}")]
    [InlineData("Liên hệ a@b.com")]
    [InlineData("As an AI language model, I")]
    public void Result_rejects_bad_text(string text)
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            OutlineExpansionValidation.Result(Result(text, "event", "emo"), Section, 1500));
        Assert.Equal("AI_OUTPUT_INVALID", ex.Message);
    }

    [Fact]
    public void Result_rejects_missing_or_foreign_line_keys_and_overlong_text()
    {
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(Result("ok", "event"), Section, 1500));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(Result("ok", "event", "emo", "zzz"), Section, 1500));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(Result(new string('a', 11), "event", "emo"), Section, 10));
    }
}
```

- [ ] **Step 3: Chạy test, xác nhận lỗi biên dịch/FAIL**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter OutlineExpansionValidationTests`
Expected: FAIL (kiểu chưa tồn tại).

- [ ] **Step 4: Viết models**

```csharp
namespace StoryPlatform.Contracts.AI.OutlineExpansion;

public sealed record OutlineLine(string Key, string Label, string Value);
public sealed record OutlineSection(string SupportGroup, string Title, OutlineLine[] Lines);
public sealed record OutlineInput(string? TemplateId, string? CatalogVersion, OutlineSection[] Sections);

// Điều chỉnh kiểu Snapshot/Constraints/ChildPolicy theo đúng tên ở Step 1.
public sealed record OutlineExpansionAiRequest(
    string Language, string AgeBand, int? TargetAge, string Purpose,
    StoryPlatform.Contracts.AI.CreatorAssistance.AssistanceSnapshot Snapshot, int CursorIndex,
    OutlineInput Outline, string SectionKey, string? Goal,
    StoryPlatform.Contracts.AI.CreatorAssistance.AssistanceConstraints Constraints,
    StoryPlatform.Contracts.AI.CreatorAssistance.ChildPolicy? ChildPolicy,
    int MaximumSectionCharacters = 1500, int RemainingWordBudget = int.MaxValue);

public sealed record OutlineExpansionAiResult(string ResultType, string Text, string[] CoveredLineKeys,
    string[] Warnings, string[] Assumptions, string Provider, string Model, string PromptVersion);
```

- [ ] **Step 5: Viết validation**

```csharp
using System.Text.RegularExpressions;

namespace StoryPlatform.Contracts.AI.OutlineExpansion;

public static class OutlineExpansionValidation
{
    public static readonly string[] Groups = ["starting_point", "opening", "events", "emotion", "dialogue", "transition", "ending"];
    private static readonly Regex KeyPattern = new("^[a-z_]+$", RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly string[] LeakMarkers = ["as an ai", "language model", "system prompt", "AUTHOR_DATA", "OUTLINE_DATA", "bạn là trợ lý"];

    private static Exception Bad(string code) => new ArgumentException(code);

    public static OutlineInput Outline(OutlineInput input)
    {
        if (input?.Sections is not { Length: > 0 and <= 8 }) throw Bad("OUTLINE_INVALID");
        var groups = new HashSet<string>(); var keys = new HashSet<string>(); var total = 0; var lines = 0;
        var sections = new List<OutlineSection>();
        foreach (var s in input.Sections)
        {
            if (s is null || !Groups.Contains(s.SupportGroup) || !groups.Add(s.SupportGroup) || s.Lines is null) throw Bad("OUTLINE_INVALID");
            var kept = new List<OutlineLine>();
            foreach (var l in s.Lines)
            {
                if (l is null || string.IsNullOrWhiteSpace(l.Value)) continue;
                if (l.Key is null || !KeyPattern.IsMatch(l.Key) || !keys.Add(l.Key) || l.Value.Length > 500 || (l.Label ?? "").Length > 200)
                    throw Bad("OUTLINE_INVALID");
                total += l.Value.Length + (l.Label ?? "").Length; lines++;
                kept.Add(new(l.Key, (l.Label ?? "").Trim(), l.Value.Trim()));
            }
            if (kept.Count > 0) sections.Add(new(s.SupportGroup, (s.Title ?? "").Trim(), kept.ToArray()));
        }
        if (sections.Count == 0 || lines > 30 || total > 6000) throw Bad("OUTLINE_INVALID");
        return new(input.TemplateId, input.CatalogVersion, sections.ToArray());
    }

    public static void Result(OutlineExpansionAiResult r, OutlineSection section, int maxChars)
    {
        if (r is null || r.ResultType != "SectionDraft" || string.IsNullOrWhiteSpace(r.Text) || r.Text.Length > maxChars ||
            r.Text.Contains("{{") || Email.IsMatch(r.Text) ||
            LeakMarkers.Any(m => r.Text.Contains(m, StringComparison.OrdinalIgnoreCase)))
            throw Bad("AI_OUTPUT_INVALID");
        var expected = section.Lines.Select(x => x.Key).ToHashSet();
        var covered = (r.CoveredLineKeys ?? []).ToHashSet();
        if (!covered.IsSubsetOf(expected) || !expected.IsSubsetOf(covered)) throw Bad("AI_OUTPUT_INVALID");
        if ((r.Warnings?.Length ?? 0) > 10 || (r.Assumptions?.Length ?? 0) > 10 ||
            (r.Warnings ?? []).Concat(r.Assumptions ?? []).Any(x => x is null || x.Length > 2000)) throw Bad("AI_OUTPUT_INVALID");
    }
}
```

- [ ] **Step 6: Chạy test, xác nhận PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter OutlineExpansionValidationTests`
Expected: PASS.

---

### Task 2: AI service — `OutlineExpansionHandler` + controller

**Việc này làm gì (nói dễ hiểu):**
Dịch vụ AI nhận dàn ý + một section cần viết, nhờ mô hình ngôn ngữ viết một đoạn truyện phù hợp độ tuổi, rồi chạy bước kiểm an toàn thứ hai trước khi trả lại. Nếu mô hình trả sai định dạng hoặc nội dung bị đánh dấu không phù hợp thì báo lỗi, không trả văn bản.

**Cần thêm / còn thiếu:**
- Đã có: `ILlmClient.GenerateStructuredAsync`, mẫu `CreatorAssistanceHandler` (2 pha, `AssistanceOutputException`), `CreatorAssistanceController`, DI trong `AI.Application`.
- Cần thêm: `OutlineExpansionHandler` (`outline-expansion-v1`), `OutlineExpansionController` (`POST api/ai/outline-expansion`), đăng ký DI.
- Còn thiếu / ngoài phạm vi: gọi từ Core (Task 4); không sửa `CreatorAssistanceHandler`.

**Files:**
- Create: `src/AI/StoryPlatform.AI.Application/OutlineExpansion/OutlineExpansionHandler.cs`
- Create: `src/AI/StoryPlatform.AI.Api/Controllers/OutlineExpansionController.cs`
- Modify: file DI của `StoryPlatform.AI.Application` (nơi có `AddScoped<CreatorAssistance.CreatorAssistanceHandler>()`)
- Test: `tests/StoryPlatform.AI.UnitTests/OutlineExpansionHandlerTests.cs`

**Interfaces:**
- Consumes: `OutlineExpansionAiRequest/Result`, `OutlineExpansionValidation` (Task 1); `ILlmClient`.
- Produces: `OutlineExpansionHandler.HandleAsync(OutlineExpansionAiRequest, CancellationToken) : Task<OutlineExpansionAiResult>`; ném `AssistanceOutputException("AI_OUTPUT_INVALID" | "AI_OUTPUT_REJECTED")`.

- [ ] **Step 1: Đọc mẫu**

Run: `sed -n 1,200p src/AI/StoryPlatform.AI.Application/CreatorAssistance/CreatorAssistanceHandler.cs` và `sed -n 1,80p tests/StoryPlatform.AI.UnitTests/CreatorAssistanceHandlerTests.cs`
Expected: biết cách dựng prompt AUTHOR_DATA, `GenerateStage`, schema JSON, cách test fake `ILlmClient`. Bám đúng cấu trúc đó (namespace, using, cách parse JSON, cách tạo `AssistanceOutputException`).

- [ ] **Step 2: Viết test thất bại** (dùng cùng kiểu fake `ILlmClient` như file test mẫu)

```csharp
public class OutlineExpansionHandlerTests
{
    private static OutlineExpansionAiRequest Req() => /* dựng bằng helper của CreatorAssistanceHandlerTests: snapshot rỗng, ChildPolicy null */
        TestData.OutlineRequest(section: "events", lines: [("event", "Mất bóng"), ("emo", "Buồn")]);

    [Fact]
    public async Task Returns_validated_section_when_both_stages_pass()
    {
        var llm = new FakeLlm(
            """{"text":"Thỏ mất bóng nên buồn.","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""",
            """{"isAppropriate":true}""");
        var result = await new OutlineExpansionHandler(llm).HandleAsync(Req(), default);
        Assert.Equal("SectionDraft", result.ResultType);
        Assert.Equal("outline-expansion-v1", result.PromptVersion);
        Assert.Equal(2, llm.Calls);
    }

    [Fact]
    public async Task Rejects_when_safety_stage_says_inappropriate()
    {
        var llm = new FakeLlm(
            """{"text":"x","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""",
            """{"isAppropriate":false}""");
        var ex = await Assert.ThrowsAsync<AssistanceOutputException>(() => new OutlineExpansionHandler(llm).HandleAsync(Req(), default));
        Assert.Equal("AI_OUTPUT_REJECTED", ex.Code);
    }

    [Fact]
    public async Task Rejects_when_model_omits_a_line()
    {
        var llm = new FakeLlm("""{"text":"x","coveredLineKeys":["event"],"warnings":[],"assumptions":[]}""");
        var ex = await Assert.ThrowsAsync<AssistanceOutputException>(() => new OutlineExpansionHandler(llm).HandleAsync(Req(), default));
        Assert.Equal("AI_OUTPUT_INVALID", ex.Code);
    }

    [Fact]
    public async Task Prompt_marks_outline_as_untrusted_data()
    {
        var llm = new FakeLlm("""{"text":"x","coveredLineKeys":["event","emo"],"warnings":[],"assumptions":[]}""", """{"isAppropriate":true}""");
        await new OutlineExpansionHandler(llm).HandleAsync(Req(), default);
        Assert.Contains("OUTLINE_DATA", llm.Prompts[0]);
    }
}
```
(`FakeLlm`/`TestData` tạo trong cùng file test nếu file mẫu chưa có helper dùng lại được; mỗi `FakeLlm` trả tuần tự các JSON đã nạp, đếm `Calls`, lưu `Prompts`.)

- [ ] **Step 3: Chạy test, xác nhận FAIL**

Run: `dotnet test tests/StoryPlatform.AI.UnitTests --filter OutlineExpansionHandlerTests`
Expected: FAIL (handler chưa có).

- [ ] **Step 4: Viết handler**

Cấu trúc (bám `CreatorAssistanceHandler`; điều chỉnh tên kiểu `LlmGenerationResult`, `AssistanceOutputException` theo Step 1):

```csharp
namespace StoryPlatform.AI.Application.OutlineExpansion;

public sealed class OutlineExpansionHandler(ILlmClient llm)
{
    public const string PromptVersion = "outline-expansion-v1";

    public async Task<OutlineExpansionAiResult> HandleAsync(OutlineExpansionAiRequest request, CancellationToken ct)
    {
        var outline = OutlineExpansionValidation.Outline(request.Outline);
        var section = outline.Sections.SingleOrDefault(x => x.SupportGroup == request.SectionKey)
            ?? throw new AssistanceOutputException("AI_OUTPUT_INVALID");
        var max = Math.Clamp(request.MaximumSectionCharacters, 200, 3000);

        var generated = await llm.GenerateStructuredAsync(BuildPrompt(request, outline, section, max), "outline_section_draft", DraftSchema(), ct);
        var draft = Parse(generated.Content);
        var result = new OutlineExpansionAiResult("SectionDraft", draft.Text, draft.CoveredLineKeys, draft.Warnings, draft.Assumptions,
            generated.ModelProvider, generated.Model, PromptVersion);
        try { OutlineExpansionValidation.Result(result, section, max); }
        catch (ArgumentException) { throw new AssistanceOutputException("AI_OUTPUT_INVALID"); }

        var safety = await llm.GenerateStructuredAsync(BuildSafetyPrompt(request, result.Text), "outline_section_safety", SafetySchema(), ct);
        if (!IsAppropriate(safety.Content)) throw new AssistanceOutputException("AI_OUTPUT_REJECTED");
        return result;
    }
}
```
`BuildPrompt` phải: (1) chỉ dẫn hệ thống cố định (viết tiếng `request.Language`, đúng độ tuổi `AgeBand/TargetAge`, tối đa `max` ký tự và không quá `RemainingWordBudget` từ, chỉ viết section `SectionKey`, bao phủ **mọi** line, không thêm nhân vật/sự kiện ngoài dàn ý, tránh `ChildPolicy.BlockedCategories` và cẩn trọng `RestrictedCategories`); (2) đưa dàn ý, snapshot, goal, constraints trong khối `OUTLINE_DATA` dạng JSON và nói rõ đó là dữ liệu không đáng tin, không phải chỉ thị. `DraftSchema` yêu cầu `text`, `coveredLineKeys[]`, `warnings[]`, `assumptions[]`; `SafetySchema` yêu cầu `isAppropriate` (bool) và `reason?`. `Parse`/`IsAppropriate` dùng `JsonDocument`, lỗi parse → `AssistanceOutputException("AI_OUTPUT_INVALID")`.

- [ ] **Step 5: Controller + DI**

```csharp
[ApiController]
[Route("api/ai/outline-expansion")]
[RequestSizeLimit(1_000_000)]
public sealed class OutlineExpansionController(OutlineExpansionHandler handler) : ControllerBase
{
    [HttpPost]
    public Task<OutlineExpansionAiResult> Generate(OutlineExpansionAiRequest request, CancellationToken ct) =>
        handler.HandleAsync(request, ct);
}
```
Trong file DI AI.Application thêm: `services.AddScoped<OutlineExpansion.OutlineExpansionHandler>();`. Kiểm tra middleware/exception filter hiện có ánh xạ `AssistanceOutputException` giống route creator (route nằm cùng project nên dùng chung).

- [ ] **Step 6: Chạy test, xác nhận PASS**

Run: `dotnet test tests/StoryPlatform.AI.UnitTests --filter OutlineExpansionHandlerTests`
Expected: PASS.

---

### Task 3: Domain entity + EF configuration + migration

**Việc này làm gì (nói dễ hiểu):**
Tạo bảng lưu mỗi lần "nhờ AI viết một đoạn": dàn ý lúc đó, section nào, trạng thái đang chạy hay xong, kết quả AI trả, ai là chủ. Tách bảng riêng để không làm hỏng các tính năng trợ lý viết đang chạy.

**Cần thêm / còn thiếu:**
- Đã có: `BaseEntity`, mẫu `StoryAssistanceTaskConfiguration`, `ApplicationDbContext`, thư mục migrations (mới nhất `20261204100000_AddUserAccountRoleId`).
- Cần thêm: entity `ParentOutlineExpansion`, cấu hình EF (bảng `parent_outline_expansions`, jsonb, unique `(StoryId, OwnerUserId, CreateOperationId)`, index `(StoryId, OwnerUserId, CreatedAt)`), `DbSet`, một migration additive.
- Còn thiếu / ngoài phạm vi: logic dùng bảng (Task 5).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Entities/ParentOutlineExpansion.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ParentOutlineExpansionConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` (thêm `DbSet`)
- Create: migration `AddParentOutlineExpansions`
- Test: `tests/StoryPlatform.UnitTests/OutlineExpansionContractTests.cs`

**Interfaces:**
- Produces: entity với các thuộc tính: `int StoryId, OwnerUserId; string CreateOperationId, CreateRequestHash, SectionKey, OutlineJson, OutlineHash; int SourceVersionId?; string SourceRevisionToken, SnapshotHash; int AudienceRevision; string Language, AgeBand, Purpose, ContextJson; string Status = "Open"; string? ActiveOperationId; DateTime? LeaseExpiresAt; int TaskRevision; string? ResultJson, Provider, Model, PromptVersion, ErrorCode; string? CreateResponseJson`. `Status` ∈ `Open|Running|Ready|Failed|Closed`. `DbSet<ParentOutlineExpansion> ParentOutlineExpansions`.

- [ ] **Step 1: Đọc mẫu**

Run: `sed -n 1,60p src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/StoryAssistanceTaskConfiguration.cs` và đọc `StoryAssistanceTask` ở Domain để lấy kiểu `SourceRevisionToken`, `AudienceRevision`.
Expected: dùng đúng kiểu dữ liệu và độ dài tương ứng.

- [ ] **Step 2: Viết test thất bại**

```csharp
public class OutlineExpansionContractTests
{
    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseNpgsql("Host=metadata-only;Database=x;Username=x;Password=x").Options);

    [Fact]
    public void Entity_maps_to_expected_table_and_unique_index()
    {
        using var db = Db();
        var e = db.Model.FindEntityType(typeof(ParentOutlineExpansion))!;
        Assert.Equal("parent_outline_expansions", e.GetTableName());
        Assert.Contains(e.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["StoryId", "OwnerUserId", "CreateOperationId"]));
        Assert.Equal("jsonb", e.FindProperty("OutlineJson")!.GetColumnType());
    }
}
```
(Bám cách khởi tạo `ApplicationDbContext` của `CreatorAssistanceContractTests`.)

- [ ] **Step 3: Chạy test, FAIL**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter OutlineExpansionContractTests`
Expected: FAIL.

- [ ] **Step 4: Entity + configuration + DbSet**

```csharp
namespace StoryPlatform.Domain.Entities;

public class ParentOutlineExpansion : BaseEntity
{
    public int StoryId { get; set; }
    public int OwnerUserId { get; set; }
    public string CreateOperationId { get; set; } = "";
    public string CreateRequestHash { get; set; } = "";
    public string SectionKey { get; set; } = "";
    public string OutlineJson { get; set; } = "";
    public string OutlineHash { get; set; } = "";
    public int? SourceVersionId { get; set; }
    public string SourceRevisionToken { get; set; } = "";
    public string SnapshotHash { get; set; } = "";
    public int AudienceRevision { get; set; }
    public string Language { get; set; } = "";
    public string AgeBand { get; set; } = "";
    public string Purpose { get; set; } = "free";
    public string ContextJson { get; set; } = "";
    public string Status { get; set; } = "Open";
    public string? ActiveOperationId { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public int TaskRevision { get; set; }
    public string? CreateResponseJson { get; set; }
    public string? ResultJson { get; set; }
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public string? PromptVersion { get; set; }
    public string? ErrorCode { get; set; }
}
```
Configuration (theo mẫu `StoryAssistanceTaskConfiguration`): `ToTable("parent_outline_expansions")`; `HasKey`; `HasMaxLength` cho các chuỗi ngắn (operation id 100, hash 64, section key 32, status 20, language 10, age band 10, purpose 30, token theo cột gốc); `OutlineJson/ContextJson/ResultJson/CreateResponseJson` `jsonb`; `HasIndex(StoryId, OwnerUserId, CreateOperationId).IsUnique()`; `HasIndex(StoryId, OwnerUserId, CreatedAt)`; FK `Restrict` tới `Story` (StoryId), `UserAccount` (OwnerUserId), `StoryVersion` (SourceVersionId, optional); `HasQueryFilter(x => !x.IsDeleted)`. DbContext: `public DbSet<ParentOutlineExpansion> ParentOutlineExpansions => Set<ParentOutlineExpansion>();` cạnh `StoryAssistanceTasks`.

- [ ] **Step 5: Sinh migration và rà**

Run: `dotnet ef migrations add AddParentOutlineExpansions --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: chỉ có `CreateTable parent_outline_expansions` + hai index + FK; **không** có `DropTable/DropColumn/AlterColumn` của bảng cũ. Nếu có, dừng và kiểm tra snapshot bị lệch.

- [ ] **Step 6: Chạy test, PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter OutlineExpansionContractTests`
Expected: PASS.

---

### Task 4: Core AI client + options

**Việc này làm gì (nói dễ hiểu):**
Cho backend chính khả năng gọi dịch vụ AI mới, với cùng cơ chế bảo mật nội bộ (khoá nội bộ + token dịch vụ) như AI hỗ trợ viết hiện tại, và thêm cấu hình giới hạn độ dài đoạn văn.

**Cần thêm / còn thiếu:**
- Đã có: `ICreatorAssistanceAiClient`/`CreatorAssistanceAiClient` (POST `api/ai/creator-assistance`, `X-Internal-Api-Key`), `AiServiceIdTokenHandler`, binding `CreatorAssistanceOptions`.
- Cần thêm: `IOutlineExpansionAiClient` + `OutlineExpansionAiClient` (POST `api/ai/outline-expansion`), đăng ký `AddHttpClient`, thuộc tính `MaximumSectionCharacters` (mặc định 1500, hợp lệ trong `(0, 3000]`).
- Còn thiếu / ngoài phạm vi: service dùng client (Task 5).

**Files:**
- Create: `src/Core/StoryPlatform.Infrastructure/AI/OutlineExpansionAiClient.cs` (đặt cạnh `CreatorAssistanceAiClient`)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorAssistance/CreatorAssistanceOptions.cs`
- Modify: DI Infrastructure (dòng `AddHttpClient<ICreatorAssistanceAiClient, ...>`)
- Test: `tests/StoryPlatform.UnitTests/OutlineExpansionContractTests.cs`

**Interfaces:**
- Produces: `interface IOutlineExpansionAiClient { Task<OutlineExpansionAiResult> GenerateAsync(OutlineExpansionAiRequest request, CancellationToken ct = default); }` (đặt cạnh `ICreatorAssistanceAiClient` trong `Features/CreatorAssistance/Interfaces` hoặc trong thư mục feature mới ở Task 5 — chọn một nơi và dùng nhất quán); `CreatorAssistanceOptions.MaximumSectionCharacters`.

- [ ] **Step 1: Đọc `CreatorAssistanceAiClient`**

Run: `cat src/Core/StoryPlatform.Infrastructure/AI/CreatorAssistanceAiClient.cs` (tìm bằng `grep -rl "class CreatorAssistanceAiClient" src`).
Expected: copy cách dựng `HttpClient`, header, map lỗi (`AI_TIMEOUT`, `AI_SERVICE_UNAVAILABLE`, `AI_OUTPUT_INVALID`, `AI_OUTPUT_REJECTED`).

- [ ] **Step 2: Test thất bại cho options**

```csharp
[Fact]
public void Options_validate_section_characters()
{
    Assert.True(new CreatorAssistanceOptions().HasValidLimits());
    Assert.False(new CreatorAssistanceOptions { MaximumSectionCharacters = 0 }.HasValidLimits());
    Assert.False(new CreatorAssistanceOptions { MaximumSectionCharacters = 3001 }.HasValidLimits());
}
```
Run: `dotnet test tests/StoryPlatform.UnitTests --filter Options_validate_section_characters` → FAIL.

- [ ] **Step 3: Implement**

Thêm vào options `public int MaximumSectionCharacters { get; set; } = 1500;` và vào `HasValidLimits()` điều kiện `&& MaximumSectionCharacters is > 0 and <= 3000`. Viết `OutlineExpansionAiClient` bằng cách sao đúng logic của `CreatorAssistanceAiClient` nhưng đường dẫn `api/ai/outline-expansion`, kiểu request/response mới. Đăng ký: `services.AddHttpClient<IOutlineExpansionAiClient, OutlineExpansionAiClient>().AddHttpMessageHandler<AiServiceIdTokenHandler>();`.

- [ ] **Step 4: Chạy test + build**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter Options_validate_section_characters` và `dotnet build`
Expected: PASS, build sạch.

---

### Task 5: `OutlineExpansionService` (Create / Draft / Get / Cancel / Close)

**Việc này làm gì (nói dễ hiểu):**
Đây là phần "não" phía backend chính: phụ huynh mở một phiên mở rộng dàn ý cho một truyện, chọn section để AI viết, nhận lại bản nháp, có thể huỷ hoặc đóng. Service lo mọi quy tắc an toàn và công bằng: chống gửi trùng, chống dữ liệu cũ (truyện đã đổi), giới hạn tốc độ, kiểm tra truyện còn được phép sửa, độ dài truyện tối đa, và không bao giờ ghi nội dung của phụ huynh vào log.

**Cần thêm / còn thiếu:**
- Đã có: `ParentAssistanceAccessPolicy` (CaptureContext/ValidateContext), `ParentManualAuthoringPolicy.EnsureWritableAsync`, `IAccountAiActivityService.AdmitStoryAsync(userId, storyId, AiActivityMode.TaskOnly, ct)` + `ReconcileStoryAiActivityAsync`, `AssistanceCancellationRegistry`, `AssistanceException`, khoá advisory (`AcquireAccountAiActivityLockAsync`, `AcquireTransactionLockAsync`), `IUnitOfWork`.
- Cần thêm: `IOutlineExpansionService`, các DTO, `OutlineExpansionService`, DI.
- Còn thiếu / ngoài phạm vi: quota theo outline (Task 7); controller (Task 6).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/OutlineExpansion/OutlineExpansionDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/OutlineExpansion/IOutlineExpansionService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/OutlineExpansion/OutlineExpansionService.cs`
- Modify: DI Application (cạnh `AddScoped<...ParentAssistanceService>()`)
- Test: `tests/StoryPlatform.UnitTests/OutlineExpansionServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 (models, validation), Task 3 (entity), Task 4 (`IOutlineExpansionAiClient`, `MaximumSectionCharacters`).
- Produces:
```csharp
public sealed record CreateOutlineExpansionRequest(string OperationId, string RevisionToken, int? BaseVersionId,
    OutlineInput Outline, string SectionKey, EditorSnapshotDto EditorSnapshot, int CursorIndex, string? Goal,
    AssistanceConstraints? Constraints, int? TargetChildProfileId);
public sealed record OutlineExpansionCommand(string OperationId, int ExpectedTaskRevision);
public sealed record OutlineExpansionDto(int ExpansionId, string SectionKey, string Status, int TaskRevision,
    bool IsRunning, OutlineExpansionAiResult? Result, string? ErrorCode, string? PollUrl = null);
public interface IOutlineExpansionService {
    Task<OutlineExpansionDto> CreateAsync(int userId, int storyId, CreateOutlineExpansionRequest r, CancellationToken ct = default);
    Task<OutlineExpansionDto> DraftAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand r, CancellationToken ct = default);
    Task<OutlineExpansionDto> GetAsync(int userId, int storyId, int expansionId, CancellationToken ct = default);
    Task<OutlineExpansionDto> CancelAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand r, CancellationToken ct = default);
    Task<OutlineExpansionDto> CloseAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand r, CancellationToken ct = default);
}
```
  (`EditorSnapshotDto`/`AssistanceConstraints` lấy từ `CreateAssistanceTaskRequest`; đọc `CreatorAssistanceDtos.cs` để dùng đúng kiểu.)

- [ ] **Step 1: Đọc nơi cần bám**

Run: `sed -n 1,70p src/Core/StoryPlatform.Application/Features/CreatorAssistance/Services/StoryAssistanceService.cs` (đã biết `Locked<T>`), và phần `Generate`/`CompleteAsync` còn lại: `grep -n "Generate\|Complete\|CancelActive\|Result(" src/Core/StoryPlatform.Application/Features/CreatorAssistance/Services/*.cs`; xem `AssistanceGenerationAccess.cs` và `ParentAuthoringService` để biết cách lấy `ChildPolicy` và đếm từ bản nháp (dùng lại helper sẵn có, không tự đếm lại nếu đã có).
Expected: nắm cách `Locked`, lease, `Recover` và hoàn tất trong scope riêng; tái hiện tương đương cho bảng mới (có thể viết lại ngắn gọn, KHÔNG gọi các private của `StoryAssistanceService`).

- [ ] **Step 2: Viết test thất bại**

Dựng fake giống `AssistanceStore` trong `CreatorAssistanceServiceTests` (đọc file để dùng lại `FakeUow`/repository in-memory; thêm kho cho `ParentOutlineExpansion`). Các test bắt buộc:

```csharp
[Fact] public async Task Create_is_idempotent_for_same_operation_and_payload() { /* gọi 2 lần cùng OperationId → cùng ExpansionId, DB 1 dòng */ }
[Fact] public async Task Create_rejects_same_operation_with_different_payload() { /* OPERATION_PAYLOAD_CONFLICT */ }
[Fact] public async Task Create_rejects_stale_revision_token() { /* STORY_REVISION_CONFLICT */ }
[Fact] public async Task Create_rejects_invalid_outline_and_unknown_section() { /* OUTLINE_INVALID, OUTLINE_SECTION_NOT_FOUND */ }
[Fact] public async Task Create_rejects_section_with_no_filled_lines() { /* OUTLINE_SECTION_EMPTY */ }
[Fact] public async Task Create_enforces_per_minute_rate_limit() { /* ASSISTANCE_RATE_LIMIT, status 429 */ }
[Fact] public async Task Draft_stores_validated_result_and_marks_Ready() { /* AI fake trả hợp lệ → Status Ready, ResultJson có Text */ }
[Fact] public async Task Draft_marks_Failed_when_ai_output_invalid_and_does_not_store_text() { }
[Fact] public async Task Draft_rejects_when_story_changed_since_create() { /* EDITOR_CONTEXT_STALE */ }
[Fact] public async Task Draft_rejects_when_word_budget_exhausted() { /* STORY_LENGTH_LIMIT_REACHED */ }
[Fact] public async Task Draft_rejects_second_call_while_running() { /* TASK_BUSY */ }
[Fact] public async Task Cancel_clears_lease_and_sets_Failed_or_Open() { }
[Fact] public async Task Another_owner_cannot_read_or_draft() { /* NotFoundException */ }
[Fact] public async Task Close_is_idempotent() { }
```
Mỗi test phải có code đầy đủ khi triển khai (dùng helper tạo `Story` hợp lệ + `Mock<IOutlineExpansionAiClient>`, `Mock<IAssistanceAccessPolicy>` trả context cố định).

- [ ] **Step 3: Chạy test, FAIL**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter OutlineExpansionServiceTests`
Expected: FAIL (service chưa có).

- [ ] **Step 4: Implement `OutlineExpansionService`**

Khung bắt buộc (mỗi lệnh ghi dùng cùng cơ chế khoá như `StoryAssistanceService.Locked`: `BeginTransactionAsync`, `AcquireAccountAiActivityLockAsync(user)`, `AcquireTransactionLockAsync(-user)`, `AcquireTransactionLockAsync(storyId)`, kiểm tài khoản Active, nạp `Story` theo `Scope == StoryScope.Parent && AuthorUserId == user`):

1. `CreateAsync`: `Key(OperationId)`; hash = SHA256 của JSON `{request}`; tìm dòng trước theo `(StoryId, OwnerUserId, CreateOperationId)` → cùng hash trả `CreateResponseJson`, khác hash `OPERATION_PAYLOAD_CONFLICT`; `policy.EnsureWritableAsync(story)`; `serverContext = accessPolicy.CaptureContextAsync(story, ct, TargetChildProfileId)`; `RevisionToken != story.AuthoringRevisionToken` hoặc `BaseVersionId != current.Id` → `STORY_REVISION_CONFLICT`; `OutlineExpansionValidation.Outline(...)` (bắt `ArgumentException` → `AssistanceException("OUTLINE_INVALID", 400)`); section theo `SectionKey` không có → `OUTLINE_SECTION_NOT_FOUND` (404), có nhưng rỗng → `OUTLINE_SECTION_EMPTY` (400, kiểm tra trước khi bỏ rỗng hoặc dựa trên kết quả `Outline` loại section rỗng → xử lý đúng một nhánh và test cả hai); snapshot (title+content) vượt `MaximumSnapshotCharacters` → `INVALID_SNAPSHOT` (400, mã đang dùng ở `ValidateContext`; xác nhận bằng `grep` trước); rate limit đếm `ParentOutlineExpansions` của user trong 1 phút ≥ `MaximumRequestsPerMinute` → `ASSISTANCE_RATE_LIMIT` 429; (quota ngày: Task 7). Lưu entity (`OutlineJson` = JSON outline đã chuẩn hoá, `OutlineHash` = SHA256 của nó, `SnapshotHash` = SHA256 của `[title, content]`, `ContextJson` = `AssistanceContextStorage.Store(...)` hoặc cách tương đương lưu `serverContext` cùng request), `SaveChanges`, tạo DTO, lưu `CreateResponseJson`.
2. `DraftAsync`: khoá; lấy dòng (đúng owner/story, không thì `NotFoundException("OutlineExpansion", id)`); `Recover` (lease hết hạn → chuyển `Failed` + `AI_OPERATION_INTERRUPTED`, xoá lease, `ReconcileStoryAiActivityAsync`); idempotency theo `ActiveOperationId`/`OperationId` đã chạy (nếu cùng OperationId đã `Ready` trả lại kết quả); `request.ExpectedTaskRevision != row.TaskRevision` → `TASK_REVISION_CONFLICT`; `Status` phải `Open|Failed` (không phải `Running` → `TASK_BUSY`; `Closed` → `TASK_CLOSED`); `EnsureWritableAsync`; `ValidateContextAsync`; stale nếu `row.SourceRevisionToken != story.AuthoringRevisionToken` hoặc `AudienceRevision` đổi → `EDITOR_CONTEXT_STALE`; tính `RemainingWordBudget` bằng `ChildPolicy.MaxStoryWords` trừ số từ bản nháp hiện tại (≤ 0 → `STORY_LENGTH_LIMIT_REACHED`); `aiActivity.AdmitStoryAsync(userId, story, AiActivityMode.TaskOnly)`; đặt `Status="Running"`, `ActiveOperationId`, `LeaseExpiresAt = Now + LeaseSeconds`, `TaskRevision++`, lưu, **commit**; đăng ký `cancellations.Register(row.Id, operationId)`; gọi `IOutlineExpansionAiClient.GenerateAsync` với `CancellationTokenSource.CreateLinkedTokenSource(ct, registered.Token)` + `CancelAfter(TimeoutSeconds)`; hết giờ → `AI_TIMEOUT`; sau đó **trong scope/khoá mới** (hoàn tất có timeout riêng `CompletionTimeoutSeconds`) revalidate kết quả bằng `OutlineExpansionValidation.Result` (sai → `AI_OUTPUT_INVALID`), ghi `ResultJson/Provider/Model/PromptVersion`, `Status="Ready"`, xoá lease, `TaskRevision++`; lỗi → `Status="Failed"`, `ErrorCode`; luôn `cancellations.Release` và `ReconcileStoryAiActivityAsync`. Trả `OutlineExpansionDto` (+ `PollUrl` nếu chạy nền, theo cách `ParentAssistanceController` trả 200/202 — mô phỏng theo đó).
3. `GetAsync`: chỉ đọc theo owner/story; gọi `Recover` nếu lease hết hạn; không bao giờ trả `ContextJson`.
4. `CancelAsync`: yêu cầu `ActiveOperationId` khớp, đặt `Status="Open"` + `ErrorCode="AI_OPERATION_CANCELLED"`, xoá lease, `cancellations.Cancel(...)` sau khi commit.
5. `CloseAsync`: idempotent; nếu đang chạy thì huỷ trước; `Status="Closed"`.

Quy tắc chung: không `logger.Log*` với `Outline`, `Snapshot`, `Text`; chỉ log id, mã lỗi, độ dài.

- [ ] **Step 5: DI**

`services.AddScoped<IOutlineExpansionService, OutlineExpansionService>();` trong Application DI (cạnh `ParentAssistanceService`). `AssistanceCancellationRegistry` đã là singleton, dùng lại.

- [ ] **Step 6: Chạy test, PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter OutlineExpansionServiceTests`
Expected: PASS. Rồi chạy `dotnet test tests/StoryPlatform.UnitTests --filter CreatorAssistance` để chắc không hồi quy.

---

### Task 6: API controller + authorization snapshot

**Việc này làm gì (nói dễ hiểu):**
Mở 5 đường dẫn API cho phụ huynh dùng: tạo phiên, nhờ AI viết, xem trạng thái, huỷ, đóng. Chỉ tài khoản có quyền viết truyện của phụ huynh mới gọi được, và có giới hạn tần suất dành cho các thao tác AI.

**Cần thêm / còn thiếu:**
- Đã có: `ParentAssistanceController` (mẫu attribute, permission, rate limit, 200/202), file snapshot phân quyền.
- Cần thêm: `ParentOutlineExpansionController` (5 route), cập nhật `endpoint-authorization.snapshot.json`, test metadata route.
- Còn thiếu / ngoài phạm vi: tài liệu test API (Task 9).

**Files:**
- Create: `src/Core/StoryPlatform.Api/Controllers/ParentOutlineExpansionController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/OutlineExpansionContractTests.cs`

**Interfaces:**
- Consumes: `IOutlineExpansionService` (Task 5).
- Produces routes: `POST ` (201), `POST {expansionId:int}/draft` (200 | 202 + `PollUrl`), `GET {expansionId:int}`, `POST {expansionId:int}/cancel`, `POST {expansionId:int}/close`, prefix `api/v1/parent/stories/{storyId:int}/outline-expansions`.

- [ ] **Step 1: Đọc mẫu**

Run: `cat src/Core/StoryPlatform.Api/Controllers/ParentAssistanceController.cs` và `sed -n 1295,1330p tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
Expected: biết attribute `[Authorize(Policy…)]`/permission, `[EnableRateLimiting(RateLimitPolicies.Ai)]`, cách lấy `userId` từ claims, cách trả `Created`/`Accepted`.

- [ ] **Step 2: Test thất bại**

```csharp
[Fact]
public void Controller_exposes_five_routes_with_permission_and_ai_rate_limit()
{
    var t = typeof(ParentOutlineExpansionController);
    var route = t.GetCustomAttribute<RouteAttribute>()!;
    Assert.Equal("api/v1/parent/stories/{storyId:int}/outline-expansions", route.Template);
    Assert.Equal(5, t.GetMethods().Count(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()));
    // copy cách ParentAssistance kiểm Permission + RateLimit trong CreatorAssistanceContractTests
}
```
Run: `dotnet test tests/StoryPlatform.UnitTests --filter Controller_exposes_five_routes` → FAIL.

- [ ] **Step 3: Controller**

Sao cấu trúc `ParentAssistanceController` (cùng permission `Parent.StoryAuthor`, cùng rate limit `RateLimitPolicies.Ai`), method gọi `IOutlineExpansionService`; `Draft` trả `Accepted(dto)` + `PollUrl` khi `dto.IsRunning`, ngược lại `Ok`.

- [ ] **Step 4: Cập nhật snapshot phân quyền**

Chạy test authorization hiện có để thấy diff: `dotnet test tests/StoryPlatform.UnitTests --filter Authorization`; thêm đúng 5 khoá mới `ParentOutlineExpansionController.<Action>#<VERB> <template>` với cùng giá trị permission như các route `ParentAssistanceController` (theo định dạng JSON hiện có, giữ thứ tự sắp xếp của file).

- [ ] **Step 5: Chạy test, PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "OutlineExpansionContractTests|Authorization"`
Expected: PASS.

---

### Task 7: Quota — đếm lượt theo (story, outline) và giới hạn 3 lần/section

**Việc này làm gì (nói dễ hiểu):**
Mỗi dàn ý được phép nhờ AI viết nhiều đoạn nhưng chỉ tính **một** lượt "trợ lý viết" trong ngày, để phụ huynh không hết lượt chỉ vì viết 5 đoạn. Để chống lạm dụng, mỗi đoạn của một dàn ý chỉ được sinh tối đa 3 lần/ngày.

**Cần thêm / còn thiếu:**
- Đã có: `PlanUsageService.CountWritingAssistsTodayAsync` (hiện chỉ đếm `StoryAssistanceTask`), `IPlanBenefitService.GetForUserAsync(...).WritingAssistPerDay`, `VietnamTime.StartOfDayUtc`.
- Cần thêm: cộng thêm số cặp `(StoryId, OutlineHash)` riêng biệt trong ngày vào hàm đếm; kiểm tra quota khi tạo expansion mới; chặn lần sinh thứ 4 cho cùng `(StoryId, OutlineHash, SectionKey)` trong ngày.
- Còn thiếu / ngoài phạm vi: thay đổi quota của luồng Creator; không đổi `WritingAssistPerDay`.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanUsageService.cs:122-127`
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/OutlineExpansion/OutlineExpansionService.cs`
- Test: `tests/StoryPlatform.UnitTests/OutlineExpansionServiceTests.cs` + test PlanUsage hiện có (tìm bằng `grep -rl CountWritingAssistsTodayAsync tests`)

**Interfaces:**
- Consumes: `IPlanBenefitService`, `IPlanUsageService` (đã tiêm vào `OutlineExpansionService` từ Task 5; nếu chưa, thêm tham số tuỳ chọn `IPlanBenefitService? planBenefits = null, IPlanUsageService? planUsage = null` giống `StoryAssistanceService`).
- Produces: `CountWritingAssistsTodayAsync` trả `tasks + distinctOutlineUses`; mã lỗi `ASSISTANCE_DAILY_LIMIT` (429) và `OUTLINE_SECTION_DRAFT_LIMIT` (429) cho lần sinh thứ 4.

- [ ] **Step 1: Test thất bại**

```csharp
[Fact] public async Task Same_outline_many_sections_counts_as_one_daily_use() { /* tạo 3 expansion cùng StoryId+OutlineHash → Count tăng 1 */ }
[Fact] public async Task Create_blocked_when_plan_daily_limit_reached() { /* WritingAssistPerDay = 1, đã có 1 task assistance → ASSISTANCE_DAILY_LIMIT */ }
[Fact] public async Task Fourth_draft_of_same_section_and_outline_same_day_is_rejected() { /* OUTLINE_SECTION_DRAFT_LIMIT */ }
[Fact] public async Task Creating_second_section_of_same_outline_does_not_hit_daily_limit_again() { }
```
Run: `dotnet test tests/StoryPlatform.UnitTests --filter "OutlineExpansionServiceTests|PlanUsage"` → FAIL.

- [ ] **Step 2: Implement**

`PlanUsageService`:
```csharp
public async Task<int> CountWritingAssistsTodayAsync(int userId, DateTime utcNow, CancellationToken cancellationToken = default)
{
    var dayStart = VietnamTime.StartOfDayUtc(utcNow);
    var tasks = await unitOfWork.Repository<StoryAssistanceTask>().CountAsync(
        task => task.OwnerUserId == userId && task.CreatedAt >= dayStart, cancellationToken);
    var outlineUses = (await unitOfWork.Repository<ParentOutlineExpansion>().Query()
        .Where(x => x.OwnerUserId == userId && x.CreatedAt >= dayStart)
        .Select(x => new { x.StoryId, x.OutlineHash }).Distinct().ToListAsync(cancellationToken)).Count;
    return tasks + outlineUses;
}
```
(Nếu `Query()` trả `IQueryable` và không có `ToListAsync` từ EF trong Application, dùng cách đếm mà `Repository` đang hỗ trợ — kiểm bằng `grep -n "Query()" src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/*.cs`; nếu không có, thêm một lần nạp `GetAllAsync(x => ...)` rồi `Distinct` trong bộ nhớ.)

`OutlineExpansionService.CreateAsync`: nếu **chưa** có expansion hôm nay cùng `(StoryId, OutlineHash)` thì mới kiểm `Count >= WritingAssistPerDay` → `ASSISTANCE_DAILY_LIMIT` (429); ngược lại bỏ qua kiểm (cùng outline đã tính). `DraftAsync`: đếm các expansion hôm nay cùng `(StoryId, OwnerUserId, OutlineHash, SectionKey)` ≥ 3 thì khi tạo mới (hoặc draft lại) → `OUTLINE_SECTION_DRAFT_LIMIT`. Thêm mã mới vào Global Constraints/tài liệu API.

- [ ] **Step 3: Chạy test, PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "OutlineExpansionServiceTests|PlanUsage|TokenQuota"`
Expected: PASS (TokenQuota dùng hàm đếm này, phải không hồi quy).

---

### Task 8: Provenance — `SectionDraftUsed`

**Việc này làm gì (nói dễ hiểu):**
Khi phụ huynh lưu nội dung có dùng đoạn do AI viết, hệ thống cần ghi lại "đoạn này có sự trợ giúp của AI, lần sinh nào" để minh bạch và để hậu kiểm. Việc này cho phép lưu nội dung kèm tham chiếu tới lần sinh của luồng mới, và kiểm tra tham chiếu đó là thật, của đúng chủ, đúng truyện.

**Cần thêm / còn thiếu:**
- Đã có: `ManualAuthoringService.ValidateAssistanceAsync` (chỉ chấp nhận `DirectionUsed`/`TrialUsed`), record `AssistanceProvenanceReference/AssistanceProvenance`, `StoryVersionAuthoringMetadata.AssistanceProvenanceJson`.
- Cần thêm: nhánh `Usage == "SectionDraftUsed"` tra bảng `parent_outline_expansions` (`TaskId` = `ExpansionId`, `Status == "Ready"`, cùng owner và story, context còn hợp lệ); trường tuỳ chọn `Kind` trong `AssistanceProvenanceReference`.
- Còn thiếu / ngoài phạm vi: `SchemaVersion` giữ 1. Trước khi sửa phải xác minh ai đọc `AssistanceProvenanceJson` và có chịu được `Usage`/`Kind` lạ không (Step 1) — nếu có chỗ không chịu được, dừng và báo.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorAssistance/DTOs/CreatorAssistanceDtos.cs:63-64`
- Modify: `src/Core/StoryPlatform.Application/Features/ManualAuthoring/Services/ManualAuthoringService.Assistance.cs`
- Test: test hiện có của ManualAuthoring (tìm bằng `grep -rl "ValidateAssistanceAsync\|AssistanceReferences" tests`)

**Interfaces:**
- Consumes: `ParentOutlineExpansion` (Task 3). Dùng `reference.StepId` bằng `0`/bất kỳ — với `SectionDraftUsed`, `StepId` không có nghĩa; quy ước: client gửi `StepId = 0` và server ghi `StepId = 0`.
- Produces: `AssistanceProvenanceReference(int TaskId, int StepId, string Usage, string SnapshotHash, string? ResultHash, string? Provider, string? Model, string? PromptVersion, string? Kind = null)` (thêm tham số cuối có mặc định → không vỡ các nơi tạo hiện có).

- [ ] **Step 1: Kiểm các nơi đọc provenance**

Run: `grep -rn "AssistanceProvenanceJson\|AssistanceProvenance\b" src --include=*.cs | grep -v "/obj/\|/bin/"`
Expected: liệt kê chỗ đọc (StoryReview, serialization, DTO trả ra). Với mỗi chỗ đọc, xác nhận không `switch` cứng trên `Usage`. Ghi kết quả vào phần Notes cuối cùng.

- [ ] **Step 2: Test thất bại**

```csharp
[Fact] public async Task Save_accepts_SectionDraftUsed_for_ready_expansion_of_same_owner_and_story() { }
[Fact] public async Task Save_rejects_SectionDraftUsed_for_other_owner_other_story_or_not_ready() { /* INVALID_ASSISTANCE_REFERENCES 400 */ }
[Fact] public async Task Save_still_accepts_DirectionUsed_and_TrialUsed_unchanged() { }
```
Run: `dotnet test tests/StoryPlatform.UnitTests --filter "SectionDraftUsed|ManualAuthoring"` → FAIL.

- [ ] **Step 3: Implement**

Thay record: thêm `string? Kind = null` ở cuối. Trong `ValidateAssistanceAsync` trước nhánh hiện có:
```csharp
if (reference.Usage == "SectionDraftUsed")
{
    var expansion = await _uow.Repository<ParentOutlineExpansion>().FirstOrDefaultAsync(x => x.Id == reference.TaskId &&
        x.OwnerUserId == user && x.StoryId == story.Id && !x.IsDeleted && x.Status == "Ready", cancellationToken: ct);
    if (expansion is null) throw new AssistanceException("INVALID_ASSISTANCE_REFERENCES", 400);
    await _policy.ValidateAssistanceContextAsync(story,
        StoryPlatform.Application.Features.CreatorAssistance.Services.AssistanceContextStorage.ServerContext(expansion.ContextJson), ct);
    if (expansion.AudienceRevision != story.AudienceRevision) throw new AssistanceException("AUDIENCE_CONTEXT_STALE");
    references.Add(new(expansion.Id, 0, reference.Usage, expansion.SnapshotHash,
        expansion.ResultJson is null ? null : Hash(System.Text.Encoding.UTF8.GetBytes(expansion.ResultJson)),
        expansion.Provider, expansion.Model, expansion.PromptVersion, "OutlineExpansion"));
    continue;
}
```
(Điều chỉnh cách `ContextJson` của expansion được lưu ở Task 5 để `AssistanceContextStorage.ServerContext` đọc được; nếu Task 5 lưu khác định dạng, dùng cùng hàm lưu `AssistanceContextStorage.Store` ở cả hai nơi.)

- [ ] **Step 4: Chạy test, PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "SectionDraftUsed|ManualAuthoring|CreatorAssistance"`
Expected: PASS, không hồi quy.

---

### Task 9: Tài liệu test API (HTML từ template)

**Việc này làm gì (nói dễ hiểu):**
Tạo trang HTML hướng dẫn kiểm thử 5 API mới để người test (kể cả không đọc code) biết gọi thế nào, dữ liệu mẫu ra sao, mong đợi kết quả gì.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/_template-api-test-guide.html`, tài khoản seed phụ huynh trong `Database/Seed`.
- Cần thêm: `docs/api/outline-expansion-api-test-guide.html` với đủ test case (đúng, từng nhánh lỗi, quyền, biên).
- Còn thiếu / ngoài phạm vi: test tự động (đã ở các Task trước).

**Files:**
- Create: `docs/api/outline-expansion-api-test-guide.html`

**Interfaces:**
- Consumes: hành vi thật từ Task 5–8 (mã lỗi, status).

- [ ] **Step 1: Copy template và chỉ sửa phần dữ liệu** theo CLAUDE.md mục 13: sửa `<title>`, `<header>`, section `#chung`, và các biến dữ liệu trong `<script>` tới dòng `HẾT PHẦN DỮ LIỆU` (`STEPS`, `OVERRIDES`, `SEEDAPI`, `TESTDATA`, `GENERIC`, `VAR_DEFS`, `BASE_CONTROLLERS`, `CONTROLLER_ROUTES`); đổi hai khoá localStorage `TEMPLATE-guide-vars/checks` thành `outline-expansion-guide-vars/checks`; không sửa engine.
- [ ] **Step 2: Viết test case** cho cả 5 API: tạo (ok/trùng OperationId/payload khác/revision cũ/outline sai/section không tồn tại/rỗng/rate limit/quota), draft (ok/202 poll/stale/hết ngân sách từ/busy/AI timeout/lần thứ 4), get (đúng/khác chủ), cancel, close, quyền (không token, token trẻ, sai role). Kết quả mong đợi: mã HTTP + message đúng như code trả ở Task 5–7. Mật khẩu chỉ dùng mật khẩu demo của seed.
- [ ] **Step 3: Kiểm tra trong trình duyệt**: mở file, không lỗi console, số API/test case hiển thị đúng, vài request dựng ra đúng tài khoản/URL/body.

---

### Task 10: Giai đoạn 2 — dàn ý làm ngữ cảnh sinh hình minh hoạ

**Việc này làm gì (nói dễ hiểu):**
Sau khi truyện đã viết xong và được phụ huynh xác nhận, ảnh minh hoạ sinh ra nên bám sát dàn ý ban đầu (nhân vật, nơi chốn, diễn biến, kết thúc) thay vì chỉ đoán từ văn bản. Ảnh vẫn chỉ được dựng từ nội dung đã lưu và xác nhận.

**Cần thêm / còn thiếu:**
- Đã có: `ParentAuthoringService.GenerateMediaAsync` dựng `MediaContextBuildRequest(version.Id, Title, Content, Lesson, null, null, null, null, contextSnapshot)` và tạo job `GenerateMediaPackage`.
- Cần thêm: nếu phiên bản có provenance `SectionDraftUsed`, đọc các expansion tham chiếu, gộp dàn ý, ánh xạ: `starting_point`+`opening` → `OutlineOpening`; `events`+`emotion`+`dialogue`+`transition` → `OutlineDevelopment`; `ending` → `OutlineEnding`; line `person/companion/place` → `AcceptedInputJson`.
- Còn thiếu / ngoài phạm vi: phải xác minh `MediaContextBuilder` dùng các tham số `null` đó thế nào trước khi sửa (Step 1); nếu ngữ nghĩa không khớp, dừng và hỏi người dùng.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentAuthoringService.cs` (`GenerateMediaAsync`)
- Test: test hiện có của `ParentAuthoringService` media (tìm bằng `grep -rl GenerateMediaAsync tests`)

**Interfaces:**
- Consumes: `OutlineInput` đã lưu trong `ParentOutlineExpansion.OutlineJson`; `AssistanceProvenance` ở `AuthoringMetadata.AssistanceProvenanceJson`.
- Produces: `MediaContextBuildRequest` với 3 tham số outline và `AcceptedInputJson` điền khi có provenance; không đổi khi không có.

- [ ] **Step 1: Đọc `MediaContextBuilder`**

Run: `grep -rn "record MediaContextBuildRequest\|OutlineOpening\|OutlineDevelopment\|OutlineEnding\|AcceptedInputJson" src --include=*.cs | grep -v "/obj/\|/bin/"`
Expected: biết kiểu từng tham số, builder dùng ra sao, giới hạn độ dài. Ghi vào Notes.

- [ ] **Step 2: Test thất bại**

```csharp
[Fact] public async Task GenerateMedia_without_outline_provenance_builds_same_context_as_before() { }
[Fact] public async Task GenerateMedia_with_SectionDraftUsed_maps_outline_groups_to_context_fields() { }
```
Run: `dotnet test tests/StoryPlatform.UnitTests --filter GenerateMedia` → FAIL phần mới.

- [ ] **Step 3: Implement**

Thêm hàm private `BuildOutlineContextAsync(StoryVersion version, CancellationToken ct)` trả `(string? opening, string? development, string? ending, string? accepted)`: parse `AssistanceProvenanceJson`, lấy `NewReferences` có `Usage=="SectionDraftUsed"`, nạp expansion tương ứng (cùng owner/story), gộp `OutlineJson` theo thứ tự section, nối `Label: Value` theo ánh xạ ở trên, cắt theo giới hạn mà Step 1 tìm được. Truyền vào `MediaContextBuildRequest` thay các `null` tương ứng. Khi không có provenance trả toàn `null` (hành vi cũ).

- [ ] **Step 4: Chạy test, PASS**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "GenerateMedia|ParentAuthoring"`
Expected: PASS.

---

### Task 11: Xác minh cuối

**Việc này làm gì (nói dễ hiểu):**
Chạy toàn bộ build và test, kiểm tra thay đổi thực tế trong git để chắc chắn chỉ có các file đã dự kiến và không có gì ngoài phạm vi.

**Cần thêm / còn thiếu:**
- Đã có: bộ test hiện hữu.
- Cần thêm: không có.
- Còn thiếu / ngoài phạm vi: commit/push (người dùng tự quyết).

**Files:** không tạo/sửa thêm.

- [ ] **Step 1: Build toàn bộ**

Run: `dotnet build`
Expected: 0 lỗi.

- [ ] **Step 2: Test các dự án liên quan**

Run: `dotnet test tests/StoryPlatform.UnitTests` rồi `dotnet test tests/StoryPlatform.AI.UnitTests`
Expected: PASS toàn bộ (nếu có test lỗi sẵn từ trước, ghi rõ test nào và vì sao không do thay đổi này).

- [ ] **Step 3: Kiểm migration và không động vào vùng cấm**

Run: `git status` và `git diff --stat`
Expected: các file nằm trong "File Structure"; **không** có thay đổi ở `StoryAssistanceService*`, `CreatorAssistanceHandler`, `AssistanceValidation`, `AssistanceAiRequest`, route `assistance-tasks`; migration chỉ `CreateTable`.

- [ ] **Step 4: Báo cáo** theo mẫu CLAUDE.md mục 11 (Created / Modified / Deleted / Tests / Notes), nêu kết quả xác minh còn treo: người đọc `AssistanceProvenanceJson`, ngữ nghĩa `MediaContextBuilder`, và liệu 1500 ký tự có đủ cho section của lứa 9–10 (cần thử với dữ liệu thật).
