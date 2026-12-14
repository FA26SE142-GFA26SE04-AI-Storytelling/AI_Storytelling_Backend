# AI Narration Director (trial) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let Gemini write the per-segment narration direction for the creator's narration preview, falling back to the rule-based `NarrationDirection`.

**Architecture:** New `INarrationDirector` port in Application (MediaGeneration), Gemini adapter in Infrastructure modelled on
`GeminiIllustrationBeatPlanner`. `MediaGenerationService.NarrationDirectionForAsync` asks the director when the new flag is on,
validates/renders the plan with `NarrationDirection.FromPlan`, otherwise uses `NarrationDirection.ForScene`. The direction and its
source are merged into the preview asset's `ValidationResultJson`.

**Tech Stack:** .NET 10, xUnit, Moq, Vertex/Gemini REST (`gemini-3.8-flash`).

**Spec:** `docs/superpowers/specs/2026-12-07-ai-narration-director-design.md`

## Global Constraints
- Flag `AI:MediaGeneration:EnableAiNarrationDirector`, default `false`; only effective when `EnableNarrationPreview` is also true.
- Text sent to TTS stays exactly `segment.TextContent` (unchanged call `_ttsProvider.GenerateAsync(segment.TextContent, direction, ...)`).
- Rendered direction ≤ `NarrationDirection.MaxLength` (400) chars; always starts with the existing rule `Base` sentence.
- No migration, no UI change, no new NuGet package. Children's default audio unchanged.
- Director errors (except caller cancellation) never fail the preview: fall back to `NarrationDirection.ForScene`.
- Logs never contain story text (use `MediaProviderDiagnostics` like the beat planner).

## Review Focus
- Gemini returns prose/markdown-fenced JSON or extra fields → fenced JSON accepted, extra fields ignored, non-object → fallback (Task 3 test).
- Plan fields carry instructions/quotes/brackets (e.g. `"đọc thêm câu: ..."`, `[cười]`) → characters stripped and field capped at 80 chars (Task 1 test).
- Emphasis words not in the segment (hallucinated) → dropped; more than 3 → first 3 kept (Task 1 test).
- Preview retry/re-run keeps `narrationPreviewVersion`/`previewProviderFingerprint` keys in `ValidationResultJson` → still recognised as preview (Task 2 test).
- Director throws or times out → preview still succeeds with the rule direction, source `rule` (Task 2 test).

---

### Task 1: Narration plan model and renderer

**Việc này làm gì (nói dễ hiểu):** Gemini sẽ trả về một "bản chỉ đạo" gồm cảm xúc, nhịp, chỗ ngừng, từ cần nhấn và giọng lời thoại.
Task này viết phần kiểm tra và biến bản chỉ đạo đó thành một đoạn hướng dẫn tiếng Việt an toàn để gửi kèm TTS. Phần nào không hợp lệ
(quá dài, chứa ký tự lạ, từ nhấn không có trong đoạn truyện) thì bị loại; nếu không còn gì dùng được thì báo "không dùng" để quay về
bộ quy tắc cũ.

**Cần thêm / còn thiếu:**
- Đã có: `NarrationDirection.ForScene` (luật 4 tâm trạng), hằng `MaxLength = 400`, câu `Base`.
- Cần thêm: record `NarrationPlan`; hàm `NarrationDirection.FromPlan` kiểm tra + ghép chỉ dẫn.
- Còn thiếu / ngoài phạm vi: gọi Gemini (Task 3), nối vào luồng tạo audio (Task 2).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/NarrationDirection.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Interfaces/IMediaGenerationServices.cs` (records next to `IIllustrationBeatPlanner`)
- Test: `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs` (next to existing `NarrationDirection_*` tests)

**Interfaces:**
- Produces:
  - `public sealed record NarrationPlan(string? Emotion, string? Pace, string? Pauses, IReadOnlyList<string>? Emphasis, string? DialogueTone);`
  - `public static string? NarrationDirection.FromPlan(NarrationPlan plan, string segmentText, bool isFirstScene, bool isLastScene)` — null when no usable field.
  - `public const int NarrationDirection.MaxPlanFieldLength = 80; public const int MaxEmphasis = 3;`

- [ ] **Step 1: Write failing tests**

```csharp
[Fact]
public void NarrationDirectionFromPlan_RendersFieldsAfterBaseAndKeepsLimit()
{
    var d = NarrationDirection.FromPlan(new("hồi hộp", "chậm dần", "ngừng trước câu cuối", ["tối om"], "Thỏ nói khẽ"),
        "Khu rừng tối om. Thỏ nói: “Ai đó?”", isFirstScene: false, isLastScene: false)!;
    Assert.StartsWith("Kể tự nhiên, ấm áp cho trẻ 6 đến 10 tuổi", d);
    Assert.Contains("hồi hộp", d); Assert.Contains("chậm dần", d); Assert.Contains("“tối om”", d); Assert.Contains("Thỏ nói khẽ", d);
    Assert.True(d.Length <= NarrationDirection.MaxLength);
}

[Fact]
public void NarrationDirectionFromPlan_DropsEmphasisNotInSegmentAndCapsAtThree()
{
    var d = NarrationDirection.FromPlan(new(null, null, null, ["mèo", "rồng", "cá", "chim", "gà"], null),
        "Mèo, cá, chim và gà chơi.", false, false)!;
    Assert.DoesNotContain("rồng", d); Assert.Contains("mèo", d, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("gà", d);
}

[Fact]
public void NarrationDirectionFromPlan_StripsInstructionCharactersAndCapsFieldLength()
{
    var d = NarrationDirection.FromPlan(new("[cười] \"vui\" <b>" + new string('a', 200), null, null, null, null), "Vui.", false, false)!;
    Assert.DoesNotContain("[", d); Assert.DoesNotContain("\"", d); Assert.DoesNotContain("<", d);
    Assert.DoesNotContain(new string('a', NarrationDirection.MaxPlanFieldLength + 1), d);
}

[Fact]
public void NarrationDirectionFromPlan_ReturnsNullWhenNothingUsable() =>
    Assert.Null(NarrationDirection.FromPlan(new(" ", null, "", ["không có"], null), "Thỏ đi.", false, false));

[Fact]
public void NarrationDirectionFromPlan_KeepsOpeningAndEndingHints()
{
    Assert.Contains("mở đầu", NarrationDirection.FromPlan(new("vui", null, null, null, null), "Ngày xưa.", true, false));
    Assert.Contains("phần kết", NarrationDirection.FromPlan(new("êm", null, null, null, null), "Hết.", false, true));
}
```

- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~NarrationDirectionFromPlan"` — Expected: build FAIL (`FromPlan` not defined).

- [ ] **Step 3: Implement `FromPlan`.** Sanitize each text field: NFC, remove chars in `[]{}<>"“”*#\`` and control chars, collapse whitespace, trim,
  cut to `MaxPlanFieldLength`. Emphasis: sanitize, keep only items whose `NormalizeForMatch` (NFC lower-case) appears in the segment via the existing
  `ContainsWord`, distinct, take `MaxEmphasis`. Render `Base` + (Opening|Ending) + `Cảm xúc: {e}.` + `Nhịp: {p}.` + `Ngừng: {pa}.` +
  `Nhấn nhẹ: “w1”, “w2”.` + `Lời thoại: {t}.` (skip empty parts); return null if all five parts empty; truncate to `MaxLength`.
  Put `NarrationPlan` record in `IMediaGenerationServices.cs`.

- [ ] **Step 4: Run** the same filter — Expected: 5 PASS. Also run `--filter "FullyQualifiedName~NarrationDirection"` — existing rule tests still PASS.

---

### Task 2: Director port and preview integration

**Việc này làm gì (nói dễ hiểu):** Khi người tạo bấm "nghe thử" một đoạn audio và cờ thử nghiệm đang bật, hệ thống hỏi "đạo diễn AI"
cách kể đoạn đó. Nếu đạo diễn trả lời hợp lệ thì TTS đọc theo chỉ dẫn đó; nếu lỗi hoặc không trả lời thì dùng bộ quy tắc cũ, bản nghe thử
vẫn tạo được. Hệ thống ghi lại chỉ dẫn đã dùng và nguồn (`ai` hay `rule`) trên file audio nghe thử để so sánh.

**Cần thêm / còn thiếu:**
- Đã có: luồng nghe thử (`RegenerateSegmentAudioAsync(... NarrationPreview: true)`), `NarrationDirectionForAsync`, `ValidationResultJson` của asset nghe thử.
- Cần thêm: interface `INarrationDirector`, cờ `EnableAiNarrationDirector`, tham số constructor tùy chọn, ghi metadata chỉ dẫn.
- Còn thiếu / ngoài phạm vi: cài đặt Gemini thật (Task 3); trẻ vẫn nghe bản thô cho đến khi người tạo chấp nhận bản thay thế.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Interfaces/IMediaGenerationServices.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/MediaGenerationOptions.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.cs` (ctor; TTS block ~1036-1050; ready block ~1090)
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.Replacements.cs` (`NarrationDirectionForAsync`)
- Test: `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs` (`Create` helper gets `INarrationDirector? director = null`)

**Interfaces:**
- Consumes: `NarrationPlan`, `NarrationDirection.FromPlan` (Task 1).
- Produces:
  - `public sealed record NarrationDirectorRequest(string SegmentText, string SceneText, bool IsFirstScene, bool IsLastScene);`
  - `public interface INarrationDirector { Task<NarrationPlan?> DirectAsync(NarrationDirectorRequest request, CancellationToken cancellationToken = default); }`
  - `MediaGenerationOptions.EnableAiNarrationDirector` (bool, default false).
  - ctor optional last parameter `INarrationDirector? narrationDirector = null`.
  - `NarrationDirectionForAsync` returns `(string Direction, string Source)`; Source is `"ai"` or `"rule"`.
  - Preview asset JSON after success: existing keys + `narrationDirectionSource`, `narrationDirection`.

- [ ] **Step 1: Write failing tests** (reuse the setup of `NarrationPreviewUsesCanonicalSegmentAndRestoresPreviousAudioBeforeConfirmation`; a private
  `StubDirector : INarrationDirector` returning a fixed plan / null / throwing and counting calls)

```csharp
[Fact] public async Task AiNarrationDirector_PlanIsUsedForPreviewAndRecordedOnAsset()
// options { EnableNarrationPreview = true, EnableAiNarrationDirector = true }, director returns new("vui tươi", "hơi nhanh", null, null, null)
// Assert: Single(tts.Directions) == NarrationDirection.FromPlan(plan, segment.TextContent, isFirst, isLast)
// Assert: Single(tts.DirectedInputs) == segment.TextContent
// Assert: preview asset JSON has narrationDirectionSource "ai", narrationDirection == that direction,
//         and narrationPreviewVersion == 1, previewProviderFingerprint unchanged; audio.IsNarrationPreview true.

[Theory] [InlineData("null")] [InlineData("throw")] [InlineData("empty")]
public async Task AiNarrationDirector_UnavailableFallsBackToRuleDirection(string mode)
// "empty" = plan whose FromPlan returns null. Assert: direction == NarrationDirection.ForScene(...), JSON source "rule", RunPackageAsync Success.

[Fact] public async Task AiNarrationDirector_FlagOffNeverCallsDirector()
// EnableAiNarrationDirector = false with director supplied → director.Calls == 0, direction == ForScene(...), source "rule".

[Fact] public async Task AiNarrationDirector_NotUsedForNormalAudio()
// flag on, run the package without preview → director.Calls == 0 and tts.Directions empty.
```

- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiNarrationDirector"` — Expected: build FAIL.

- [ ] **Step 3: Implement.** Add records/interface/flag/ctor param (field `_narrationDirector`). In `NarrationDirectionForAsync`, compute isFirst/isLast as now;
  if `_options.EnableAiNarrationDirector && _narrationDirector is not null`: call `DirectAsync`, `catch (Exception) when (!ct.IsCancellationRequested)`
  → log warning `"AI narration director unavailable; using rule direction"` with exception type only; render via `FromPlan`; non-null → `(d, "ai")`.
  Else `(ForScene(...), "rule")`. In the TTS block keep the tuple; in the ready block, when `preview`, re-serialize `ValidationResultJson` as the
  parsed existing object plus `narrationDirectionSource` and `narrationDirection` (keep all existing keys; build with `JsonNode`).
  Add `INarrationDirector? director = null` to the test `Create` helper and pass `narrationDirector: director`.

- [ ] **Step 4: Run** the filter — Expected: all PASS. Then `--filter "FullyQualifiedName~MediaGenerationServiceTests"` — Expected: all PASS
  (incl. `NarrationPreviewUsesCanonicalSegmentAndRestoresPreviousAudioBeforeConfirmation`, `NarrationPreviewRejectsDisabledOrConfirmedPackages`).

---

### Task 3: Gemini narration director, DI and local flag

**Việc này làm gì (nói dễ hiểu):** Đây là "đạo diễn AI" thật: gửi đoạn truyện và cả cảnh cho Gemini, yêu cầu trả về bản chỉ đạo dạng JSON.
Nó đi qua lớp bảo vệ quyền riêng tư như các lệnh gọi Gemini khác, ghi log không chứa nội dung truyện, và trả "không có" khi Gemini lỗi để
hệ thống quay về bộ quy tắc. Cuối cùng bật cờ thử nghiệm trên máy local để nghe thử.

**Cần thêm / còn thiếu:**
- Đã có: `GeminiIllustrationBeatPlanner` (mẫu gọi Gemini/Vertex, đọc JSON có rào ```), `VertexUrlResolver`, `IMediaOutboundPrivacyGuard`, `MediaProviderDiagnostics`.
- Cần thêm: lớp `GeminiNarrationDirector`, đăng ký DI, bật cờ trong `appsettings.Development.json` (file git-ignored).
- Còn thiếu / ngoài phạm vi: chấm mù Gate 0 cho bản đạo diễn — người dùng nghe và đánh giá sau.

**Files:**
- Create: `src/Core/StoryPlatform.Infrastructure/AI/GeminiNarrationDirector.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs` (next to beat planner, lines ~222 and ~268)
- Modify: `src/Core/StoryPlatform.Api/appsettings.Development.json` (`AI:MediaGeneration:EnableAiNarrationDirector: true`)
- Test: `tests/StoryPlatform.UnitTests/Infrastructure/AI/MediaProviderBoundaryHttpTests.cs` (uses existing `CapturingHttpMessageHandler`)

**Interfaces:**
- Consumes: `INarrationDirector`, `NarrationDirectorRequest`, `NarrationPlan` (Tasks 1–2).
- Produces: `public sealed class GeminiNarrationDirector : INarrationDirector` with ctor
  `(HttpClient, IOptions<GeminiOptions>, IOptions<VertexOptions>, ILogger<GeminiNarrationDirector>, IMediaOutboundPrivacyGuard? privacyGuard = null)`;
  model const `"gemini-3.8-flash"`, operation name `"NarrationDirection"`.

- [ ] **Step 1: Write failing tests**

```csharp
[Fact] public async Task GeminiNarrationDirector_ParsesFencedJsonPlan()
// response text "```json\n{\"emotion\":\"hồi hộp\",\"pace\":\"chậm\",\"pauses\":null,\"emphasis\":[\"tối om\"],\"dialogueTone\":null,\"extra\":1}\n```"
// Assert plan.Emotion == "hồi hộp", plan.Emphasis == ["tối om"]; captured body contains segment text and "JSON".

[Theory] [InlineData("[]")] [InlineData("not json")] [InlineData("{\"emotion\":5}")]
public async Task GeminiNarrationDirector_InvalidAnswerReturnsNull(string answer)

[Fact] public async Task GeminiNarrationDirector_HttpErrorReturnsNull()   // 500 → null, no throw
[Fact] public async Task GeminiNarrationDirector_CallerCancellationPropagates() // cancelled token → OperationCanceledException
```

- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~GeminiNarrationDirector"` — Expected: build FAIL.

- [ ] **Step 3: Implement** following `GeminiIllustrationBeatPlanner.PlanAsync` structure (privacy guard → missing key returns null → POST → strip fence →
  parse). Prompt (Vietnamese, fixed): role "đạo diễn giọng kể cho truyện thiếu nhi 6–10 tuổi, một người kể"; rules: do not rewrite or quote the story
  beyond emphasis words copied exactly from SEGMENT; each field a short voice description ≤ 15 words; no sound effects, no added speech;
  "Return ONLY a JSON object {\"emotion\":string|null,\"pace\":string|null,\"pauses\":string|null,\"emphasis\":string[],\"dialogueTone\":string|null}";
  then position (mở đầu/giữa/kết), `SCENE:` scene text, `SEGMENT:` segment text. Non-object root or wrong-typed fields → null.
  Error code `GEMINI_NARRATION_DIRECTOR_HTTP_{status}` / `GEMINI_NARRATION_DIRECTOR_UNAVAILABLE`. Register:
  `services.AddHttpClient<GeminiNarrationDirector>(c => c.Timeout = TimeSpan.FromMinutes(1))` and
  `services.AddSingleton<INarrationDirector>(sp => sp.GetRequiredService<GeminiNarrationDirector>())`. Add flag to `appsettings.Development.json`.

- [ ] **Step 4: Run** the filter — Expected: PASS. Then `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MediaGeneration|FullyQualifiedName~MediaProvider"` — Expected: PASS
  (incl. `MediaGenerationDependencyInjectionTests`).

- [ ] **Step 5: Local verification** (user restarts Core 5259): story in `MediaReview` → request narration preview for one segment → listen raw vs preview;
  query the preview asset's `ValidationResultJson` → `narrationDirectionSource` is `ai` and `narrationDirection` is readable Vietnamese.
