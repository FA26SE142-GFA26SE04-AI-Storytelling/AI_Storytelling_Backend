# Faster Long-Story Content Generation (Group 1) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Cut the wall-clock time of the "Viết truyện" step for long stories (≈2,000 words) so it finishes inside the existing 175 s content budget, without weakening any safety check on content that reaches a child.

**Architecture:** Two independent, low-risk levers. (1) AI service: send a configurable Gemini `thinkingLevel` only for the `story_content` / `refined_story_content` schemas, so the model spends less time reasoning before writing. (2) Core: skip the semantic safety call and the gray-zone moderation call for a draft that already failed a rule-based (non-safety) gate and will be refined anyway; the draft that can be promoted — or the last draft — is always checked exactly as today.

**Tech Stack:** .NET 10, xUnit + Moq, Google.GenAI 1.21.1 (`GenerateContentConfig.ThinkingConfig`), Vertex AI `gemini-3.8-flash`.

**Spec:** No separate spec file. Source of truth is the investigation of story 904 (Bé Khánh, `StoryLengthTarget = 2100`):
- Jobs 25/26 failed `CONTENT_QUALITY_NOT_MET` after 136 s / 150 s; job 27 failed `CONTENT_GENERATION_TIMEOUT` after 171 s.
- AI log: `Vertex request failed. Model=gemini-3.8-flash, SchemaName=refined_story_content, LatencyMs=90039, ErrorType=TaskCanceledException` — the second refine hit the 90 s per-call cap from `ContentGenerationService.RemainingCallBudget(timer, 90)`.
- Drafts measured 1,310–2,661 lexical units against a 1,890–2,310 window, so almost every draft is refined; each refine rewrites the whole story.
- `VertexAIGeminiClient` sets no `ThinkingConfig`, so the model uses its default reasoning depth.
- `ContentGenerationService` (loop at `ContentGenerationService.cs:468-572`) calls `EvaluateContentSafetyAsync` and, when configured, gray-zone moderation for every draft, including drafts that will be refined because of length/readability.

## Global Constraints

- Every child-facing content version that is promoted (`PromoteStableContentAsync`) MUST have passed the rule-based safety gate, the semantic safety call (`EvaluateContentSafetyAsync`) and — when configured — gray-zone moderation, exactly as before. Safety/guardrail logic must never be bypassed (CLAUDE.md §1).
- The last draft of a job (no refinement left) MUST still get semantic safety and gray-zone moderation, so the existing "final candidate goes to moderator review" behaviour is unchanged.
- Do not change the length window (±10 %), `StoryLengthRules`, the 180 s budget clamp or the 90 s per-call cap in this plan.
- No secrets in code, plans or logs; config values go in `appsettings*.json` keys only.
- The Core API is often running in Visual Studio and locks `bin/`. Build/test with `--artifacts-path artifacts` (git-ignored) and delete `artifacts/` afterwards.
- No commit steps (CLAUDE.md §9 plan format).

---

### Task 1: Configurable thinking level for story writing (AI service)

**Việc này làm gì (nói dễ hiểu):**
Trước khi viết, model Gemini "suy nghĩ" một lúc, và phần này tốn thời gian mà phụ huynh không thấy. Viết truyện theo dàn ý đã duyệt không cần suy nghĩ sâu, nên task này cho phép đặt mức suy nghĩ thấp, **chỉ** cho hai việc viết truyện và viết lại truyện. Các việc khác như chấm an toàn hay kiểm duyệt vẫn giữ mức mặc định. Mức này nằm trong cấu hình nên đổi hoặc tắt được mà không phải sửa code.

**Cần thêm / còn thiếu:**
- Đã có: `VertexAIOptions` (section `AI:Google`), `VertexAIGeminiClient.GenerateStructuredAsync` dựng `GenerateContentConfig`; SDK có `ThinkingConfig.ThinkingLevel` (Minimal/Low/Medium/High); test chụp request thật qua `Transport` trong `VertexAIGeminiFailureTests`.
- Cần thêm: tùy chọn `ContentThinkingLevel`; kiểm giá trị ngay khi khởi tạo client; gắn `thinkingConfig` cho `story_content` và `refined_story_content`; đặt `"ContentThinkingLevel": "Low"` trong `appsettings.Development.json` của AI service.
- Còn thiếu / ngoài phạm vi: cấu hình cho môi trường production (biến môi trường) do bạn tự quyết sau khi đo ở Task 3. Chưa chắc `gemini-3.8-flash` hỗ trợ cả bốn mức; Task 3 sẽ kiểm bằng một request thật.

**Files:**
- Modify: `src/AI/StoryPlatform.AI.Infrastructure/LLM/VertexAI/VertexAIOptions.cs`
- Modify: `src/AI/StoryPlatform.AI.Infrastructure/LLM/VertexAI/VertexAIGeminiClient.cs` (constructor validation; config block at lines 90-106)
- Modify: `src/AI/StoryPlatform.AI.Api/appsettings.Development.json` (section `AI:Google`)
- Test: `tests/StoryPlatform.AI.UnitTests/VertexAIGeminiFailureTests.cs`

**Interfaces:**
- Consumes: nothing from other tasks.
- Produces: `VertexAIOptions.ContentThinkingLevel : string?`; `internal static ThinkingLevel? VertexAIGeminiClient.ParseThinkingLevel(string? value)`.

- [ ] **Step 1: Write the failing tests**

Add to `VertexAIGeminiFailureTests` (it already has `Transport`, `CreateSdk`, `Schema`). Add a second client factory that takes a thinking level, and three tests:

```csharp
    private static VertexAIGeminiClient CreateClient(Client sdk, string? contentThinkingLevel) => new(Options.Create(new VertexAIOptions
    {
        AuthMode = "Adc", ProjectId = "offline-test-project", Location = "global", Model = "test-model",
        ContentThinkingLevel = contentThinkingLevel
    }), NullLogger<VertexAIGeminiClient>.Instance, sdk);

    private const string StoryBody = """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{}"}]}}]}""";

    [Theory]
    [InlineData("story_content")]
    [InlineData("refined_story_content")]
    public async Task Story_writing_sends_configured_thinking_level(string schemaName)
    {
        using var transport = new Transport(HttpStatusCode.OK, StoryBody);
        using var sdk = CreateSdk(transport);
        await CreateClient(sdk, "Low").GenerateStructuredAsync("prompt", schemaName, Schema);

        using var wire = JsonDocument.Parse(transport.RequestBody!);
        var thinking = wire.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig");
        Assert.Equal("LOW", thinking.GetProperty("thinkingLevel").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task Other_schemas_keep_the_model_default_thinking()
    {
        using var transport = new Transport(HttpStatusCode.OK, StoryBody);
        using var sdk = CreateSdk(transport);
        await CreateClient(sdk, "Low").GenerateStructuredAsync("prompt", "content_safety", Schema);

        using var wire = JsonDocument.Parse(transport.RequestBody!);
        Assert.False(wire.RootElement.GetProperty("generationConfig").TryGetProperty("thinkingConfig", out _));
    }

    [Fact]
    public async Task Story_writing_without_configured_level_keeps_the_model_default()
    {
        using var transport = new Transport(HttpStatusCode.OK, StoryBody);
        using var sdk = CreateSdk(transport);
        await CreateClient(sdk, null).GenerateStructuredAsync("prompt", "story_content", Schema);

        using var wire = JsonDocument.Parse(transport.RequestBody!);
        Assert.False(wire.RootElement.GetProperty("generationConfig").TryGetProperty("thinkingConfig", out _));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("low", ThinkingLevel.Low)]
    [InlineData("Minimal", ThinkingLevel.Minimal)]
    [InlineData("HIGH", ThinkingLevel.High)]
    public void Thinking_level_is_parsed_case_insensitively(string? value, ThinkingLevel? expected) =>
        Assert.Equal(expected, VertexAIGeminiClient.ParseThinkingLevel(value));

    [Fact]
    public void Unknown_thinking_level_fails_at_startup()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new VertexAIGeminiClient(Options.Create(new VertexAIOptions
        {
            AuthMode = "Adc", ProjectId = "offline-test-project", Location = "global", Model = "test-model",
            ContentThinkingLevel = "turbo"
        }), NullLogger<VertexAIGeminiClient>.Instance));
        Assert.Contains("ContentThinkingLevel", exception.Message);
    }
```

If `ThinkingLevel` is a class rather than an enum in Google.GenAI 1.21.1, replace the `[InlineData]` enum values with string names and compare `ParseThinkingLevel(value)?.ToString()`. Check with: `grep -o 'T:Google.GenAI.Types.ThinkingLevel' ~/.nuget/packages/google.genai/1.21.1/lib/*/Google.GenAI.xml` and the member list.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.AI.UnitTests --artifacts-path artifacts --filter "FullyQualifiedName~VertexAIGeminiFailureTests"`
Expected: compile error — `VertexAIOptions` has no `ContentThinkingLevel`, `VertexAIGeminiClient` has no `ParseThinkingLevel`.

- [ ] **Step 3: Implement**

`VertexAIOptions.cs` — add the property:

```csharp
    /// <summary>
    /// Mức suy nghĩ của model khi viết và viết lại truyện (schema story_content, refined_story_content):
    /// Minimal, Low, Medium hoặc High. Trống thì dùng mặc định của model. Các schema khác không bị ảnh hưởng.
    /// </summary>
    public string? ContentThinkingLevel { get; set; }
```

`VertexAIGeminiClient.cs` — in the internal constructor, after the existing option checks, fail fast:

```csharp
        _contentThinkingLevel = ParseThinkingLevel(_options.ContentThinkingLevel);
```

with a field `private readonly ThinkingLevel? _contentThinkingLevel;` and the helper:

```csharp
    internal static ThinkingLevel? ParseThinkingLevel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "minimal" => ThinkingLevel.Minimal,
        "low" => ThinkingLevel.Low,
        "medium" => ThinkingLevel.Medium,
        "high" => ThinkingLevel.High,
        _ => throw new InvalidOperationException("AI:Google:ContentThinkingLevel must be Minimal, Low, Medium or High.")
    };
```

In `GenerateStructuredAsync`, directly after the `if (schemaName is "story_content" or ... ) RetryOptions` block (line 97-99), add:

```csharp
        // Viết truyện theo dàn ý đã duyệt không cần suy nghĩ sâu; giảm thinking rút ngắn mỗi lượt viết/viết lại.
        if (_contentThinkingLevel is { } thinkingLevel && schemaName is "story_content" or "refined_story_content")
            config.ThinkingConfig = new ThinkingConfig { ThinkingLevel = thinkingLevel };
```

`appsettings.Development.json` (AI service) — inside `"AI": { "Google": { ... } }`, add after `"TimeoutSeconds": 120`:

```json
      "ContentThinkingLevel": "Low"
```

(remember the comma on the previous line).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.AI.UnitTests --artifacts-path artifacts --filter "FullyQualifiedName~VertexAIGemini"`
Expected: all PASS.

- [ ] **Step 5: Run the whole AI unit test project**

Run: `dotnet test tests/StoryPlatform.AI.UnitTests --artifacts-path artifacts`
Expected: all PASS (no other schema's wire body changes).

---

### Task 2: Skip redundant AI safety calls on drafts that will be refined (Core)

**Việc này làm gì (nói dễ hiểu):**
Hiện tại, mỗi bản nháp AI viết ra đều được gửi đi chấm an toàn bằng AI và kiểm duyệt vùng xám, kể cả khi hệ thống đã biết chắc bản đó sai độ dài hoặc khó đọc và sẽ phải viết lại. Hai lượt kiểm này mất thời gian mà kết quả bị bỏ đi. Task này chỉ chấm an toàn và kiểm duyệt cho bản nháp **có thể được dùng** (đã qua các cổng kiểm bằng code) hoặc **bản cuối cùng**. Truyện đến tay bé vẫn được kiểm đầy đủ như cũ.

**Cần thêm / còn thiếu:**
- Đã có: vòng lặp chất lượng trong `ContentGenerationService.ProcessContentWithinBudgetAsync` (dòng 468-572); `ContentQualityResult.RefinementReasons`; `_maxRefinementAttempts`; fake `FakeAIClient.Calls`, `FailOnceQualityEvaluator`, `AlwaysFailReadabilityQualityEvaluator` trong `ContentGenerationServiceTests`.
- Cần thêm: điều kiện `refineWithoutAiChecks` (bản sẽ bị viết lại vì cổng không phải an toàn) để bỏ qua `EvaluateContentSafetyAsync` và gray zone; sửa kỳ vọng của test cũ (`content, safety, refine, safety` thành `content, refine, safety`); test mới cho bản cuối vẫn được chấm.
- Còn thiếu / ngoài phạm vi: bản nháp trung gian không còn điểm an toàn AI (chỉ có điểm của cổng kiểm bằng code); bản nháp này không bao giờ được promote nên không ảnh hưởng bé. Không đổi luồng sửa (Repair, `ContentGenerationService.Repair.cs`).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.cs:468-516`
- Test: `tests/StoryPlatform.UnitTests/ContentGenerationServiceTests.cs` (update line 915; add one test near it)

**Interfaces:**
- Consumes: nothing from Task 1 (independent).
- Produces: no new public API; behaviour only.

- [ ] **Step 1: Update the existing expectation and add the failing test**

In `Refinable_content_creates_new_immutable_version_before_stable_promotion` (line 900-916) change line 915 to:

```csharp
        // Bản đầu trượt cổng độ dễ đọc nên chắc chắn phải viết lại: không gọi AI chấm an toàn cho bản đó.
        Assert.Equal(new[] { "content", "refine", "safety" }, ai.Calls);
```

Add right after that test:

```csharp
    [Fact]
    public async Task Last_draft_is_still_safety_checked_when_quality_never_passes()
    {
        var store = Seed();
        var ai = new FakeAIClient();
        var service = new ContentGenerationService(store, ai, new AlwaysFailReadabilityQualityEvaluator(),
            new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 2 });

        Assert.True(await service.ProcessNextAsync());

        // Hai bản đầu chắc chắn bị viết lại nên bỏ qua chấm an toàn; bản cuối (hết lượt viết lại) vẫn được chấm.
        Assert.Equal(new[] { "content", "refine", "refine", "safety" }, ai.Calls);
        Assert.Equal("CONTENT_QUALITY_NOT_MET", (await service.GetProgressAsync(1, 1)).LastErrorCode);
    }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path artifacts --filter "FullyQualifiedName~ContentGenerationServiceTests"`
Expected: the two tests above FAIL (actual calls still contain `safety` after every draft).

- [ ] **Step 3: Implement**

In `ProcessContentWithinBudgetAsync`, at the top of the `for (; ; )` loop body, right after `var quality = _qualityEvaluator.Evaluate(...)`, add:

```csharp
            // Bản nháp trượt cổng kiểm bằng code (độ dài, độ dễ đọc, bám dàn ý, từ vựng) và còn lượt viết lại thì chắc chắn
            // không được dùng: bỏ qua chấm an toàn bằng AI và kiểm duyệt vùng xám để tiết kiệm thời gian. Bản có thể được
            // promote (đã qua các cổng) và bản cuối cùng vẫn luôn được kiểm đầy đủ.
            var refineWithoutAiChecks = quality.Safety.Passed && !quality.IsPassed &&
                                        refinement < _maxRefinementAttempts && quality.RefinementReasons.Count > 0;
```

Change the semantic safety guard from `if (quality.Safety.Passed)` to:

```csharp
            if (quality.Safety.Passed && !refineWithoutAiChecks)
```

Change the gray-zone guard from `if (_moderation?.IsConfigured == true && _grayZone is not null && quality.Safety.Passed)` to:

```csharp
            if (_moderation?.IsConfigured == true && _grayZone is not null && quality.Safety.Passed && !refineWithoutAiChecks)
```

Nothing else in the loop changes: a draft with `refineWithoutAiChecks` is persisted, `quality.IsPassed` is false, so it falls through to `refinement++` and `RefineContentAsync`. A draft that passes the rule gates gets semantic safety + gray zone and is promoted only if they pass. The last draft (`refinement == _maxRefinementAttempts`) is checked and then fails with `CONTENT_QUALITY_NOT_MET` or goes to gray-zone review as before.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path artifacts --filter "FullyQualifiedName~ContentGenerationServiceTests|FullyQualifiedName~Phase1To4SequentialWorkflowTests|FullyQualifiedName~GrayZone"`
Expected: all PASS, including `GrayZone_RefinesQualityBeforeQueueingOnlyFinalCandidate` (only the final candidate is moderated).

- [ ] **Step 5: Run the full Core unit test suite**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path artifacts`
Expected: all PASS. If another test asserts a `safety` call on a draft that is later refined, update it the same way and note it in the final report.

---

### Task 3: Measure the effect on a real long story

**Việc này làm gì (nói dễ hiểu):**
Hai task trên chỉ có ý nghĩa nếu thời gian thực sự giảm. Task này tạo lại một truyện dài (khoảng 2.100 từ, giống truyện Rùa Bông của Bé Khánh) với code mới, rồi so thời gian từng lượt gọi AI và tổng thời gian bước Viết truyện với lần chạy trước (job 25–27). Đồng thời kiểm tra model có chấp nhận mức suy nghĩ "Low" không, và chất lượng truyện có bị giảm rõ rệt không.

**Cần thêm / còn thiếu:**
- Đã có: log `Vertex request completed … LatencyMs=… ThoughtsTokens=…` của AI service; bảng `story_generation_jobs` (StartedAt/CompletedAt/ErrorCode) và `story_versions` để so; số liệu gốc của truyện 904.
- Cần thêm: một lượt chạy thật sau khi khởi động lại cả AI service lẫn Core API bằng bản mới.
- Còn thiếu / ngoài phạm vi: nếu vẫn hết giờ thì bước tiếp theo là nhóm 2 (viết lại có trọng tâm, viết song song theo phần) hoặc nới khoảng độ dài. Mỗi hướng cần kế hoạch riêng và bạn quyết định.

**Files:** none (manual verification).

**Interfaces:**
- Consumes: Task 1 (`ContentThinkingLevel = Low` in AI dev config), Task 2 (fewer safety calls).
- Produces: before/after numbers for the final report.

- [ ] **Step 1: Restart both services on the new build** (AI service and Core API in Visual Studio).

- [ ] **Step 2: Create one long story**

As `parent_demo1`, open Studio for Bé Khánh (safety policy `StoryLengthTarget = 2100`) and submit the 168-character Rùa Bông idea; approve the outline.

- [ ] **Step 3: Read the AI service log for the new job**

Find every `Vertex request completed` line with `SchemaName=story_content` or `SchemaName=refined_story_content`. Record `LatencyMs` and `ThoughtsTokens`. Expected: `ThoughtsTokens` much lower than a run with the level unset; no `INVALID_ARGUMENT` / `thinking` provider error (if there is one, set `ContentThinkingLevel` to another level, or empty, and note it).

- [ ] **Step 4: Compare job durations (read-only SQL on the local DB)**

```sql
select "Id", "Status", "ErrorCode",
       round(extract(epoch from ("CompletedAt" - "StartedAt"))) as secs
from story_generation_jobs
where "Operation" = 'GenerateContent'
order by "Id" desc limit 5;
```

Expected: the new `GenerateContent` job finishes in clearly less than the 136–171 s of jobs 25–27, and does not end in `CONTENT_GENERATION_TIMEOUT`.

- [ ] **Step 5: Spot-check quality**

Open the generated story in the Duyệt step and read it once. The story must still follow the approved outline and read naturally for a 6–8 year old. If quality drops noticeably, raise `ContentThinkingLevel` to `Medium` and repeat Steps 2–4.
