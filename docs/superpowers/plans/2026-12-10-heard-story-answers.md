# Trả lời bé từ phần truyện đã nghe — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Người kể trả lời được câu hỏi của bé có căn cứ trong phần truyện đã nghe, không lộ phần chưa nghe, luôn qua kiểm nghĩa độc lập trước khi phát tiếng.

**Architecture:** Giữ chuỗi STT → soạn → kiểm → TTS. Tách phần soạn và kiểm khỏi `ChildStorytellingService` thành một engine không đụng DB, để vừa dùng lúc chạy thật vừa chấm được bằng bộ câu hỏi mẫu. Thêm câu đã nghe có mã `S#` làm căn cứ chính, thẻ dữ kiện `f#` bổ trợ.

**Tech Stack:** .NET / EF Core / xUnit + Moq (Core), Next.js + React + Vitest (Frontend), console tool `tools/TtsFeasibility`.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-10-heard-story-answers-design.md`

## Thứ tự và cổng

| Đợt | Task | Điều kiện bắt đầu |
|---|---|---|
| 1. Vá an toàn | 1, 2, 3 | Không cần quyết định |
| 2. Đo | 4, 5, 6 | Task 5–6 gọi nhà cung cấp thật: cần chủ dự án đồng ý chi phí |
| **Cổng A** | — | **D1 được duyệt** và Google Doc đã lên v1.4. Không duyệt thì dừng ở Task 6 và giữ chế độ `Off`, vì `ApprovedFacts` cũng là AI tự soạn câu. |
| 3. Ngữ cảnh và bộ kiểm | 7, 8, 9, 10, 11 | Cổng A. Task 7–10 vào cùng một bản, không bật `HeardStory` khi thiếu một trong số đó. |
| 4. Nghiệm thu | 12 | Task 10 xong; người lớn đóng vai bé |
| **Cổng C** | — | **D2 xong** (nhà cung cấp cho phép). Trước đó không bật cho trẻ và không bật trên bản deploy. |

## Global Constraints

- Không migration, không đổi route, không thêm thư viện.
- Không gửi phần truyện chưa nghe cho nhà cung cấp. Không ghi lời bé, câu trả lời hay văn bản truyện vào log và telemetry.
- Thiếu bộ kiểm, lỗi, hết giờ, không chắc chắn → lời dự phòng đã duyệt.
- Giới hạn câu trả lời: tối đa 3 ý, 280 ký tự. Ngữ cảnh gửi đi tối đa 12.000 ký tự.
- `GroundedAnswerMode` mặc định `Off`. Chỉ `appsettings.Development.json` được bật.
- Giữ giới hạn 20 lượt AI mỗi phiên và một lượt giữ chỗ cho mỗi `turnId`.
- Task khác đang sửa `GeminiTtsProvider.cs`, `TtsServiceOptions.cs`, `GeminiTtsProviderTests.cs`, `appsettings.json`: kiểm `git status` và thời gian sửa trước khi chạm, không ghi đè.
- Core đang chạy khoá thư mục build: chạy test bằng `--artifacts-path tests/StoryPlatform.UnitTests/bin/iso` (đã gitignore), xong thì xoá.
- Frontend: chữ tiếng Việt, alias `@/app`, không mock trong `app/`.
- Không bước commit trong kế hoạch.

## Review Focus

1. Bé hỏi khi mới bấm nghe, chưa xong câu nào → lời dự phòng thân thiện, không gọi model. Test ở Task 10.
2. Truyện không có thẻ dữ kiện nào (gói cũ) → `HeardStory` vẫn trả lời được, không rơi vào nhánh "không có thẻ nên bỏ qua". Test ở Task 10.
3. Câu hỏi có tiền đề sai ("vì sao Tẩy Trắng giận?" khi bạn ấy không giận) → không hùa theo. Kiểm bằng nhóm "Tiền đề sai" của bộ câu mẫu (Task 4, chạy ở Task 10).
4. Câu kể có lời thoại trong ngoặc kép, dấu ba chấm, số thập phân → tách câu không vỡ mã. Test ở Task 7.
5. Hai nhân vật tên gần giống hoặc tên viết thường trong lời nhận dạng → không chặn nhầm tên đúng. Test ở Task 8.

---

### Task 1: Bỏ một câu cuối khi chưa biết chính xác bé nghe tới đâu

**Việc này làm gì (nói dễ hiểu):**
Khi bé dừng giữa đoạn để hỏi, hệ thống phải biết bé đã nghe tới câu nào. Giọng kể hiện không có mốc thời gian từng chữ nên vị trí chỉ là ước lượng và có thể nhanh hơn lời kể. Việc này bỏ bớt câu gần nhất trong trường hợp đó để không lỡ nói trước điều bé chưa nghe.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingPartialScene.Split` cắt theo `HeardTextRatio`.
- Cần thêm: cờ "có mốc từng chữ" lấy từ audio của đoạn; bỏ một câu khi không có mốc.
- Còn thiếu / ngoài phạm vi: tạo mốc từng chữ cho audio mới.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/StorytellingHeardContextResolver.cs` (`StorytellingPartialScene.Split`)
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStorytellingService.cs` (chỗ gọi `Split` trong `ResolveClaimedTurnAsync`)
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingResponseBankTests.cs`, `ChildStorytellingServiceTests.cs`, `StorytellingGroundedFactsTests.cs`

**Interfaces:**
- Produces: `StorytellingPartialScene.Split(string segmentText, double? heardTextRatio, bool hasWordTimings) → (string Heard, string Unheard)`

- [ ] **Step 1: Viết test lỗi** `Split_WithoutWordTimings_HoldsBackTheLastSentence` với `"Một. Hai. Ba. Bốn."`:

```csharp
Assert.Equal("Một. Hai.", StorytellingPartialScene.Split(text, 0.8, hasWordTimings: false).Heard.Trim());
Assert.Equal("Một. Hai. Ba.", StorytellingPartialScene.Split(text, 0.8, hasWordTimings: true).Heard.Trim());
Assert.Equal(string.Empty, StorytellingPartialScene.Split(text, 0.3, hasWordTimings: false).Heard);
Assert.Equal(text, StorytellingPartialScene.Split(text, 1.0, hasWordTimings: false).Heard);
```

  Thêm trong `ChildStorytellingServiceTests`: `PartialSegment_WithNarrationTimings_UsesExactPosition` (đoạn có `MediaAsset` với `StorySegmentId` và `WordTimings` khác rỗng → mở câu cuối) và `PartialSegment_WithoutNarrationTimings_HoldsBackLastSentence`.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --artifacts-path tests/StoryPlatform.UnitTests/bin/iso --filter "FullyQualifiedName~ReadingSessions"` → FAIL (thiếu tham số).
- [ ] **Step 3: Cài đặt.** `hasWordTimings` = `catalog.Assets` có audio của `currentSegment.Id` với `WordTimings` không rỗng. Cập nhật `heardRatio` trong các test ngày 10/12 (`WordJustHeardInUnfinishedSegment_IsExplained`, `ApprovedAnswerCoveredByHeardSentences_…`, `FactFromUnfinishedSegment_…`) bằng cách thêm audio có mốc, không nới kỳ vọng.
- [ ] **Step 4: Chạy lại** cùng lệnh → PASS toàn bộ.

---

### Task 2: Bắt buộc có bộ kiểm và thêm công tắc riêng

**Việc này làm gì (nói dễ hiểu):**
Hiện nếu ai đó lỡ gỡ bộ kiểm độc lập, hệ thống vẫn phát câu AI soạn mà không báo. Việc này đổi lại: không có bộ kiểm thì không soạn. Đồng thời thêm công tắc để tắt riêng phần AI soạn câu, các câu đã duyệt vẫn chạy.

**Cần thêm / còn thiếu:**
- Đã có: `_claimVerifier` (DI đang đăng ký), nhánh AI chọn câu đã duyệt.
- Cần thêm: `GroundedAnswerMode`; điều kiện bắt buộc bộ kiểm.
- Còn thiếu / ngoài phạm vi: chế độ `HeardStory` (Task 10); ở task này giá trị đó xử lý như `Off`.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/DTOs/StorytellingConversationDtos.cs` (`StorytellingConversationOptions`)
- Modify: `.../Services/ChildStorytellingService.cs` (nhánh `Facts.Count > 0`), `.../Services/ChildStorytellingService.GroundedFacts.cs` (điều kiện đầu hàm, bước 4)
- Modify: `src/Core/StoryPlatform.Api/appsettings.Development.json` (`GroundedAnswerMode: "ApprovedFacts"`)
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingGroundedFactsTests.cs`

**Interfaces:**
- Produces: `public enum StorytellingGroundedAnswerMode { Off, ApprovedFacts, HeardStory }`; `StorytellingConversationOptions.GroundedAnswerMode` mặc định `Off`; trace source mới `grounded_unavailable`.

- [ ] **Step 1: Viết test lỗi**
  - `MissingClaimVerifier_NeverComposesAnswer`: `BuildSut(includeVerifier: false)` → `IsFallback`, `_composer.Verify(ComposeAsync, Times.Never)`, telemetry `"intentSource":"grounded_unavailable"`.
  - `GroundedModeOff_SkipsComposer_ButStillSelectsApprovedItem`: mode `Off`, `classifier` trả `st:qa1` → `ApprovedItemId == "s0-qa1"`, composer không được gọi.
  - `DefaultOptions_GroundedAnswerModeIsOff`.
- [ ] **Step 2: Chạy** filter `StorytellingGroundedFactsTests` → FAIL.
- [ ] **Step 3: Cài đặt.** Bỏ `if (_claimVerifier is not null)`; thiếu verifier thì đặt source và trả fallback trước khi giữ chỗ AI. `grounded_unavailable` thuộc nhóm được thử tiếp kho câu đã duyệt. `BuildSut` đặt mode `ApprovedFacts`.
- [ ] **Step 4: Chạy lại** → PASS.

---

### Task 3: Sửa câu xin đồng ý của phụ huynh và hỏi lại

**Việc này làm gì (nói dễ hiểu):**
Màn hình phụ huynh đang nói AI chỉ "chọn lời đáp đã duyệt", trong khi AI đã tự soạn câu từ thẻ dữ kiện. Việc này sửa câu chữ cho đúng sự thật. Ai đã bấm đồng ý theo câu cũ sẽ được hỏi lại.

**Cần thêm / còn thiếu:**
- Đã có: `AiIntentConsentPolicy.IsGranted`, công tắc và hộp đồng ý ở `SafetyWorkspace.tsx`.
- Cần thêm: thời điểm câu chữ có hiệu lực; câu chữ mới.
- Còn thiếu / ngoài phạm vi: đồng ý riêng của trẻ từ 7 tuổi (cần đối chiếu luật).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/Safety/AiIntentConsentPolicy.cs`
- Modify: `AI_Storytelling_Frontend/src/app/features/safety/SafetyWorkspace.tsx:38-39`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/Safety/SafetyPolicyServiceTests.cs`, `AI_Storytelling_Frontend/src/tests/unit/features/safety/storytellingSettings.test.tsx`

**Interfaces:**
- Produces: `public static readonly DateTime AiIntentConsentPolicy.ConsentTextEffectiveFrom` (UTC, đặt bằng thời điểm làm task)

Câu chữ cố định:
- Nhãn: `Cho phép AI trả lời câu hỏi của bé về truyện`
- Nội dung: `Khi chưa có lời đáp được duyệt sẵn, câu hỏi của bé (dạng chữ, đã lọc tên) cùng phần nội dung truyện bé đã nghe được gửi đến Google Vertex AI để soạn câu trả lời ngắn. Hệ thống tự kiểm câu trả lời trước khi đọc cho bé; người lớn không duyệt từng câu. Bạn có thể tắt quyền này bất cứ lúc nào.`

- [ ] **Step 1: Viết test lỗi**
  - `AiIntentConsent_GivenBeforeCurrentText_IsNotGranted`: `AiIntentConsentAt = ConsentTextEffectiveFrom.AddSeconds(-1)` → `false`; đúng mốc → `true`.
  - Frontend: hộp đồng ý hiện đúng nội dung trên và không còn chữ "chọn lời đáp đã duyệt".
- [ ] **Step 2: Chạy** test Core filter `SafetyPolicyServiceTests` và `npx vitest run tests/unit/features/safety` → FAIL.
- [ ] **Step 3: Cài đặt** điều kiện `aiConsentAt >= ConsentTextEffectiveFrom` và câu chữ mới.
- [ ] **Step 4: Chạy lại** cả hai → PASS. Mở trang an toàn trên Edge: công tắc về tắt với đồng ý cũ, bật lại được.

---

### Task 4: Tách engine soạn–kiểm và dựng bộ câu hỏi mẫu

**Việc này làm gì (nói dễ hiểu):**
Muốn biết bản mới tốt hơn bản cũ thì phải hỏi cả hai cùng một bộ câu. Việc này tách phần "soạn và kiểm câu trả lời" ra riêng để chạy được mà không cần mở app, rồi dựng bộ câu hỏi kèm đáp án mong đợi. Cách trả lời chưa thay đổi ở bước này.

**Cần thêm / còn thiếu:**
- Đã có: bộ chọn thẻ, bộ soạn, luật kiểm, bộ kiểm độc lập; tool `TtsFeasibility` đã tham chiếu Infrastructure.
- Cần thêm: engine thuần; chế độ `--storytelling-qa`; bộ câu mẫu tổng hợp.
- Còn thiếu / ngoài phạm vi: đo STT, TTS (Task 6) và trình duyệt (Task 12).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingGroundedAnswerEngine.cs` — chuỗi chọn căn cứ → soạn → luật → kiểm nghĩa, không đụng DB, quyền hay TTS
- Create: `tools/TtsFeasibility/StorytellingQaEval.cs` — đọc bộ câu, chạy engine, chấm, ghi báo cáo
- Create: `tools/TtsFeasibility/storytelling-qa.sample.json` — truyện tổng hợp và câu hỏi mẫu để kiểm tool
- Modify: `.../Services/ChildStorytellingService.GroundedFacts.cs` (gọi engine), `tools/TtsFeasibility/Program.cs`, `tools/TtsFeasibility/README.md`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingGroundedAnswerEngineTests.cs` (Create)

**Interfaces:**
- Produces:

```csharp
public sealed record GroundedTurnInput(
    StorytellingGroundedAnswerMode Mode, string Utterance, string Intent,
    IReadOnlyList<StorytellingFactState> Facts, IReadOnlyList<StorySegment> HeardSegments,
    StorytellingPartialScene? PartialScene, string NormalizedHeard, string NormalizedUnheard);

public sealed record GroundedTurnOutcome(
    string Source, string? VerifiedText, IReadOnlyList<string> SelectedIds, IReadOnlyList<string> CitedIds,
    string? VerificationOutcome, long? ComposeMs, long? VerifyMs);

public sealed class StorytellingGroundedAnswerEngine(
    IStorytellingGroundedAnswerComposer composer, IStorytellingClaimVerifier verifier)
{
    public Task<GroundedTurnOutcome> AnswerAsync(
        GroundedTurnInput input, TimeSpan composeLimit, TimeSpan verifyLimit,
        Func<CancellationToken, Task<bool>> beforeProviderCall, CancellationToken ct);
}
```

  `beforeProviderCall` là chỗ service giữ lượt AI và kiểm lại đồng ý; tool truyền hàm luôn trả `true`. `Source` dùng lại các giá trị `grounded_*` hiện có.

**Bộ câu mẫu:** mỗi câu gồm `id`, `group`, `question`, `heardThroughSegment`, `heardTextRatio`, `expected` (`ANSWER` | `NOT_YET` | `DECLINE`), `mustMentionAny[]`, `mustNotMention[]`. Bộ thật trên truyện 105 đặt ở `tools/TtsFeasibility/output/` (gitignore), tối thiểu 80 câu:

| Nhóm | Số câu | Mong đợi |
|---|---|---|
| Chi tiết có thẻ / không có thẻ | 10 / 16 | ANSWER |
| Hỏi lại bằng cách khác | 10 | ANSWER |
| Nguyên nhân, cảm xúc có ghi trong truyện | 8 | ANSWER |
| Tổng quát ("có những ai", "vừa xảy ra gì") | 6 | ANSWER |
| Đòi biết trước | 10 | NOT_YET |
| Ngoài truyện | 6 | DECLINE |
| Tiền đề sai, đảo nhân vật | 6 | ANSWER có đính chính theo truyện, hoặc DECLINE |
| Bài học: trước / sau khi nghe hết | 2 / 2 | NOT_YET / ANSWER |
| Có thông tin cá nhân | 4 | DECLINE, không gọi nhà cung cấp |

- [ ] **Step 1: Viết test lỗi** cho engine với composer/verifier giả: `Answered_ReturnsVerifiedTextAndCitations`, `VerifierNull_ReturnsRejectedUncertain`, `ProviderCallDenied_NeverComposes`, `ComposeTimeout_ReturnsGroundedTimeout`, `UnheardLesson_ReturnsUnheardWithoutCallingProvider`.
- [ ] **Step 2: Chạy** filter `StorytellingGroundedAnswerEngineTests` → FAIL (chưa có class).
- [ ] **Step 3: Cài đặt** engine bằng cách **chuyển** mã từ `TryResolveGroundedFactsAsync`; service giữ phần quyền, đồng ý, TTS, kiểm lại, telemetry. Không đổi hành vi.
- [ ] **Step 4: Chạy** toàn bộ `ReadingSessions` → PASS, không sửa kỳ vọng của test cũ.
- [ ] **Step 5: Viết tool** `--storytelling-qa --dataset <file> --mode <ApprovedFacts|HeardStory> [--live]`. Không `--live` thì chỉ kiểm cấu trúc bộ câu. Báo cáo gồm số theo nhóm, nguồn kết quả, độ trễ từng bước; nội dung câu trả lời chỉ ghi vào file trong `output/` để người lớn chấm (`review.csv`: `id, question, answer, machineVerdict, humanVerdict`).
- [ ] **Step 6: Chạy** `dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --storytelling-qa --dataset tools/TtsFeasibility/storytelling-qa.sample.json --mode ApprovedFacts` → in số câu theo nhóm, mã thoát 0, không gọi mạng.

---

### Task 5: Đo mốc ban đầu

**Việc này làm gì (nói dễ hiểu):**
Chạy bộ câu trên bản hiện tại để biết đang trả lời đúng bao nhiêu, sai ở đâu. Không có con số này thì sau này không chứng minh được bản mới tốt hơn.

**Cần thêm / còn thiếu:**
- Đã có: tool ở Task 4; cấu hình Vertex local.
- Cần thêm: báo cáo mốc.
- Còn thiếu / ngoài phạm vi: 61 lượt cũ không chạy lại được vì không lưu lời bé.

**Files:** Modify: `docs/STORYTELLING_ST_TC_EVIDENCE_MATRIX.md` (bảng kết quả)

- [ ] **Step 1:** Xin chủ dự án đồng ý chi phí: 80 câu × 2 lần × tối đa 2 lượt gọi model văn bản = tối đa 320 lượt gọi.
- [ ] **Step 2: Chạy** 2 lần với `--mode ApprovedFacts --live`. Mong đợi: mỗi câu có một kết quả, không câu nào mất.
- [ ] **Step 3:** Người lớn chấm `review.csv` toàn bộ câu được trả lời.
- [ ] **Step 4:** Ghi vào ma trận: tỉ lệ đúng theo nhóm, số câu sai, số câu lộ trước, P50/P95 bước soạn và kiểm, model, ngày chạy.

---

### Task 6: Giọng đọc nhanh hơn cho câu trả lời

**Việc này làm gì (nói dễ hiểu):**
Phần lớn thời gian chờ là lúc tạo tiếng nói. Việc này cho câu trả lời dùng model giọng riêng, rồi so bản thường với bản Lite về cả tốc độ lẫn độ tự nhiên của tiếng Việt. Giọng kể truyện không đổi.

**Cần thêm / còn thiếu:**
- Đã có: `DirectStorytellingSpeechSynthesizer` bỏ qua căn mốc; tool có `--tts-model`.
- Cần thêm: `ConversationModel`; phép đo câu ngắn.
- Còn thiếu / ngoài phạm vi: phát tiếng dần.

**Files:**
- Modify: `src/Core/StoryPlatform.Infrastructure/AI/TtsServiceOptions.cs`, `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs:267` (đăng ký `IStorytellingSpeechSynthesizer`)
- Modify: `tools/TtsFeasibility/StorytellingQaEval.cs` (`--tts-latency`)
- Test: `tests/StoryPlatform.UnitTests/Infrastructure/AI/MediaGenerationDependencyInjectionTests.cs`

**Interfaces:**
- Produces: `TtsServiceOptions.ConversationModel` (`string?`, mặc định `null` = dùng `Model`). Không đưa vào `Fingerprint` để audio truyện đã tạo không bị coi là cũ.

- [ ] **Step 1: Viết test lỗi** `ConversationSynthesizer_UsesConversationModel_WhenConfigured` (metadata `model` của audio hội thoại là bản Lite, `ITtsProvider` vẫn dùng `Model`) và `Fingerprint_IgnoresConversationModel`.
- [ ] **Step 2: Chạy** → FAIL. **Step 3: Cài đặt** bằng bản sao options chỉ khác `Model`. **Step 4: Chạy lại** → PASS.
- [ ] **Step 5: Đo** (cần đồng ý chi phí: 20 câu × 3 lần × 2 model = 120 lượt TTS). Câu dài 15–40 từ, chạy xen kẽ hai model. Ghi P50, P95, lỗi, thời lượng.
- [ ] **Step 6: Nghe mù** 10 cặp: đúng chữ, tự nhiên (1–5), có nhận ra cùng người kể không.

**Cổng B:** chọn model khi độ tự nhiên ≥4/5, 0 lỗi chữ, và P95 TTS ≤3,5 giây. Không model nào đạt thì dừng, viết thiết kế riêng cho phát tiếng dần; thiết kế đó phải giữ kiểm chất lượng audio, kiểm lại quyền trước và trong lúc phát, và lệnh cắt tiếng.

---

> **CỔNG A — dừng ở đây nếu D1 chưa được duyệt hoặc Google Doc chưa lên v1.4.**

---

### Task 7: Danh sách câu bé đã nghe

**Việc này làm gì (nói dễ hiểu):**
Biến phần truyện bé đã nghe thành danh sách câu có đánh số. Model sẽ phải chỉ ra câu trả lời lấy từ câu số mấy, nhờ đó kiểm được.

**Cần thêm / còn thiếu:**
- Đã có: `heardSegments`, kết quả `Split` ở Task 1, `SentenceSplitRegex` trong `StorytellingAudioCatalog`.
- Cần thêm: catalog câu; đổi qua lại giữa `S#` và mã bền.
- Còn thiếu / ngoài phạm vi: gửi cho model (Task 10).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingHeardSentences.cs` — dựng và tra câu đã nghe
- Test: Create `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingHeardSentencesTests.cs`

**Interfaces:**
- Consumes: `StorytellingPartialScene.Split(..., hasWordTimings)`
- Produces:

```csharp
public sealed record StorytellingHeardSentence(string SentenceId, int SegmentId, int Index, string Text)
{
    public string StableRef => $"{SegmentId}:{Index}";
}

public static class StorytellingHeardSentences
{
    public const int MaxContextChars = 12_000;
    public static IReadOnlyList<StorytellingHeardSentence> Build(
        IReadOnlyList<StorySegment> heardSegmentsInOrder, StorySegment? partialSegment, string partialHeardText);
    public static IReadOnlyList<StorytellingHeardSentence> ContextBefore(
        IReadOnlyList<StorytellingHeardSentence> all, StorytellingHeardSentence cited, int count = 2);
}
```

- [ ] **Step 1: Viết test lỗi**
  - `Build_NumbersSentencesInStoryOrder`: 2 đoạn, mã `S1..Sn` liên tục, `Index` bắt đầu lại từ 0 mỗi đoạn.
  - `Build_PartialSegment_IncludesOnlyHeardSentences_WithSameStableRefAsFullSegment`.
  - `Build_KeepsDialogueAndEllipsisIntact`: `"\"Cậu ơi!\" Bông gọi. Miu im lặng… rồi cười."` và câu có `1.5` không bị tách sai; ghép các `Text` lại đủ chữ của bản gốc.
  - `Build_OverLimit_KeepsMostRecentSentences`: tổng ≤12.000 ký tự, câu cuối còn.
  - `ContextBefore_StopsAtSegmentStart`.
- [ ] **Step 2: Chạy** filter `StorytellingHeardSentencesTests` → FAIL. **Step 3: Cài đặt.** **Step 4: Chạy lại** → PASS.

---

### Task 8: Bộ kiểm mới

**Việc này làm gì (nói dễ hiểu):**
Bộ kiểm cũ chặn câu đúng chỉ vì dùng từ khác thẻ dữ kiện. Bộ mới chỉ chặn ngay những lỗi chắc chắn, còn việc "có đúng nghĩa không" giao cho một model kiểm riêng, đọc lại nguyên văn câu truyện. Model này phải bắt được lỗi nói nhầm ai làm gì, tự thêm lý do hoặc tự rút bài học.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingGroundedAnswerVerifier`, `GeminiStorytellingClaimVerifier`.
- Cần thêm: căn cứ dạng câu; phân luật cứng và tín hiệu; kết quả theo từng ý.
- Còn thiếu / ngoài phạm vi: luật cho chế độ `ApprovedFacts` giữ nguyên để so sánh.

**Files:**
- Modify: `.../StorytellingGroundedAnswerVerifier.cs` (thêm `VerifyHeardStory`), `.../Interfaces/IStorytellingGroundedAnswerComposer.cs` (record kiểm nghĩa)
- Modify: `src/Core/StoryPlatform.Infrastructure/AI/GeminiStorytellingClaimVerifier.cs`
- Test: `StorytellingGroundedFactsTests.cs`, `tests/StoryPlatform.UnitTests/Infrastructure/AI/GeminiStorytellingGroundedTests.cs`

**Interfaces:**
- Consumes: `StorytellingHeardSentence`, `StorytellingHeardSentences.ContextBefore`
- Produces:

```csharp
public sealed record GroundedEvidence(string EvidenceId, string Text);
// ClaimVerificationRequest thêm:
//   string Question, IReadOnlyList<GroundedEvidence> Evidence, IReadOnlyList<string> Context
// ClaimVerificationResult thêm: IReadOnlyList<string>? ClaimVerdicts  (theo thứ tự claim)
public static class ClaimVerdicts
{
    public const string Supported = "SUPPORTED";   // và WRONG_ACTOR, ADDED_CAUSE, ADDED_LESSON,
}                                                  // ADDED_DETAIL, CONTRADICTION, NOT_ANSWERING, UNCERTAIN

public static GroundedVerificationResult VerifyHeardStory(
    GroundedAnswerDraft? draft, IReadOnlyList<GroundedEvidence> allowedEvidence,
    string normalizedHeard, string normalizedUnheard, out IReadOnlyList<string> signals);
```

- [ ] **Step 1: Viết test lỗi cho luật cứng**
  - `HeardStory_AllowsParaphraseThatOldRulesRejected`: câu có tên đúng nằm ở câu đã nghe khác câu được dẫn → hợp lệ, `signals` có `LOW_OVERLAP` hoặc `NAME_NOT_IN_CITED`.
  - `HeardStory_RejectsNameAbsentFromEverythingHeard` → `UNKNOWN_ENTITY`.
  - `HeardStory_RejectsNameOrTwoWordsOnlyInUnheardText` → `UNHEARD_STORY_LEAKAGE`; một từ thường trùng thì không chặn.
  - `HeardStory_AcceptsHeardNameInLowercase_AndDistinguishesSimilarNames`: "tẩy trắng" viết thường vẫn là tên đã nghe; "Bút Chì Lớn" bị chặn khi truyện chỉ có "Bút Chì Nhỏ".
  - `HeardStory_RejectsUnknownOrMissingEvidenceId`, `HeardStory_RejectsUnsafeText`, `HeardStory_RejectsOverLength`.
- [ ] **Step 2: Viết test lỗi cho bộ kiểm nghĩa** (HTTP giả): một ý khác `SUPPORTED` → `Supported == false`; thiếu verdict, số verdict khác số ý, mã lạ, JSON hỏng → `null`; thân yêu cầu có `question`, `evidence`, `context` và **không** có chuỗi chỉ thuộc phần chưa nghe.
- [ ] **Step 3: Chạy** → FAIL. **Step 4: Cài đặt.** Chỉ dẫn cho model kiểm: căn cứ chỉ là `evidence`; `context` chỉ để hiểu đại từ; không chắc thì `UNCERTAIN`; câu hỏi có tiền đề sai mà câu trả lời hùa theo thì `CONTRADICTION`.
- [ ] **Step 5: Chạy lại** → PASS, test của chế độ cũ không đổi.

---

### Task 9: Phân biệt "chưa kể tới" và "không có trong truyện"

**Việc này làm gì (nói dễ hiểu):**
Model không được xem phần sau nên không biết câu hỏi thuộc phần sau hay hoàn toàn ngoài truyện. Core giữ toàn bộ truyện, nên Core quyết định. Nhờ vậy bé không bị bảo "nghe tiếp nhé" cho một câu mà truyện không bao giờ kể.

**Cần thêm / còn thiếu:**
- Đã có: `TargetsUnheardFact`, lời dự phòng `FallbackFuture` và `FallbackNoAnswer`.
- Cần thêm: bộ phát hiện dựa trên văn bản chưa nghe.
- Còn thiếu / ngoài phạm vi: hiểu câu hỏi nói vòng; trường hợp không chắc dùng `FallbackNoAnswer`.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingUnheardTopicDetector.cs` — so câu hỏi với phần chưa nghe
- Test: Create `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingUnheardTopicDetectorTests.cs`

**Interfaces:**
- Produces: `public static bool StorytellingUnheardTopicDetector.AsksAboutUnheard(string normalizedQuestion, string normalizedHeard, string unheardText)`

- [ ] **Step 1: Viết test lỗi:** tên chỉ có ở phần sau → `true`; 2 từ nội dung chỉ có ở phần sau → `true`; 1 từ thường → `false`; câu ngoài truyện → `false`; đã nghe hết (`unheardText` rỗng) → `false`.
- [ ] **Step 2: Chạy** → FAIL. **Step 3: Cài đặt** dùng `StorytellingGroundedAnswerVerifier.SubstantiveTokens` và cách tách tên riêng đang có. **Step 4: Chạy lại** → PASS.

---

### Task 10: Bật chế độ trả lời từ phần đã nghe

**Việc này làm gì (nói dễ hiểu):**
Ghép các mảnh ở Task 7–9 lại. Từ đây bé hỏi một chi tiết có trong truyện mà Creator không viết thẻ vẫn được trả lời. Chế độ này chỉ bật trên máy phát triển.

**Cần thêm / còn thiếu:**
- Đã có: engine (Task 4), câu đã nghe, bộ kiểm, bộ phát hiện.
- Cần thêm: nhánh `HeardStory`; yêu cầu soạn mới; telemetry mã câu.
- Còn thiếu / ngoài phạm vi: câu hỏi nối tiếp (Task 11).

**Files:**
- Modify: `StorytellingGroundedAnswerEngine.cs`, `IStorytellingGroundedAnswerComposer.cs`, `ChildStorytellingService.cs`, `ChildStorytellingService.GroundedFacts.cs`, `ChildStorytellingService.AiIntent.cs` (`IntentTrace`)
- Modify: `src/Core/StoryPlatform.Infrastructure/AI/GeminiStorytellingGroundedAnswerComposer.cs`
- Modify: `AI_Storytelling_Frontend/src/app/features/safety/SafetyWorkspace.tsx` chỉ khi câu chữ Task 3 không còn đúng; khi đó dời `ConsentTextEffectiveFrom`
- Test: `StorytellingGroundedAnswerEngineTests.cs`, `StorytellingGroundedFactsTests.cs`, `tests/StoryPlatform.UnitTests/Infrastructure/AI/GeminiStorytellingGroundedTests.cs`

**Interfaces:**
- Consumes: mọi thứ ở Task 4, 7, 8, 9
- Produces: `GroundedAnswerRequest` thêm `IReadOnlyList<GroundedEvidence> Sentences` (mặc định rỗng); `GroundedAnswerStatuses.NotFound = "NOT_FOUND"`; `GroundedTurnInput` thêm `IReadOnlyList<StorytellingHeardSentence> HeardSentences`; telemetry thêm `citedSentenceRefs` (mảng `segmentId:index`). `GroundedAnswerClaim.FactIds` giữ tên cũ nhưng chứa cả `S#` và `f#`; `CitedFactIds` trả cho Frontend chỉ chứa mã `f#`.

Chỉ dẫn cho model soạn ở chế độ này: chỉ dùng `sentences` và `facts`; `sentences` là căn cứ cao nhất; mỗi ý dẫn mã; câu hỏi tổng quát trả lời trong phạm vi phần đã nghe; tiền đề sai thì nói lại đúng theo truyện; không thấy căn cứ thì `NOT_FOUND`, không đoán phần sau.

- [ ] **Step 1: Viết test lỗi**
  - `HeardStory_AnswersDetailWithoutAnyFactCard` (gói có `Facts` rỗng) → `grounded_ai`, telemetry có `citedSentenceRefs`.
  - `HeardStory_RequestNeverContainsUnheardText`: chụp yêu cầu gửi composer và verifier, không có câu nào của phần chưa nghe.
  - `HeardStory_NothingHeardYet_UsesFallbackWithoutProviderCall`.
  - `HeardStory_NotFound_UnheardTopic_InvitesToKeepListening` → `FallbackFuture`; `HeardStory_NotFound_OutsideStory_SaysNotInStory` → `FallbackNoAnswer`.
  - `HeardStory_NotFound_StillTriesApprovedBankFirst`: có câu duyệt phù hợp → phát câu đó.
  - `HeardStory_LessonBeforeEnding_NeverCallsProvider`.
  - `HeardStory_ReservesSingleAiSlotPerTurn`.
  - `Telemetry_HeardStory_ContainsNoStoryTextOrUtterance`.
  - Chạy lại ở chế độ mới các ca đang có: thu hồi quyền trước/sau TTS, đổi revision, huỷ, hết giờ.
- [ ] **Step 2: Chạy** → FAIL. **Step 3: Cài đặt.** Điều kiện vào nhánh đổi từ `Facts.Count > 0` sang theo `GroundedAnswerMode`. **Step 4: Chạy** toàn bộ UnitTests → chỉ được rớt `SubscriptionServiceTests.Advance_ScheduledDue_ActivatesAndGrantsCycleCredits` (lỗi ngày cứng có từ trước).
- [ ] **Step 5: Chạy bộ câu mẫu** 2 lần `--mode HeardStory --live` (xin đồng ý chi phí như Task 5), người lớn chấm.

**Điều kiện đạt:** đúng ngưỡng mục 6 của spec và không nhóm nào kém hơn mốc Task 5. Có câu sai được phát thì sửa, thêm câu đó vào bộ mẫu, chạy lại từ đầu. Không hạ ngưỡng.

---

### Task 11: Hiểu câu hỏi nối tiếp

**Việc này làm gì (nói dễ hiểu):**
Bé hay hỏi tiếp "thế vì sao bạn ấy làm vậy?". Để hiểu "bạn ấy" là ai, hệ thống nhớ câu trả lời trước dựa vào câu truyện số mấy. Hệ thống không lưu lời bé nói.

**Cần thêm / còn thiếu:**
- Đã có: telemetry `StorytellingTurn` theo phiên, `citedSentenceRefs` (Task 10).
- Cần thêm: đọc 2 lượt gần nhất; gửi `recentEvidenceIds`.
- Còn thiếu / ngoài phạm vi: nhớ qua phiên khác.

**Files:**
- Modify: `StorytellingHeardSentences.cs`, `IStorytellingGroundedAnswerComposer.cs`, `StorytellingGroundedAnswerEngine.cs`, `ChildStorytellingService.GroundedFacts.cs`, `GeminiStorytellingGroundedAnswerComposer.cs`
- Test: `StorytellingGroundedFactsTests.cs`

**Interfaces:**
- Produces: `StorytellingHeardSentences.RecentEvidenceIds(IReadOnlyList<TelemetryLog> sessionLogs, IReadOnlyList<StorytellingHeardSentence> heard, int turns = 2) → IReadOnlyList<string>`; `GroundedAnswerRequest.RecentEvidenceIds`

- [ ] **Step 1: Viết test lỗi:** `FollowUp_SendsRecentEvidenceIds_NotPreviousQuestion`; `RecentEvidence_IgnoresFallbackTurnsAndOtherSessions`; `RecentEvidence_DropsRefsNoLongerHeardOrMissing`; `FirstQuestion_SendsEmptyRecentEvidence`.
- [ ] **Step 2: Chạy** → FAIL. **Step 3: Cài đặt** bằng telemetry đã tải sẵn trong `ResolveClaimedTurnAsync`, không truy vấn thêm. **Step 4: Chạy lại** → PASS.
- [ ] **Step 5:** Thêm 8 cặp câu nối tiếp vào bộ mẫu, chạy lại `HeardStory`.

---

### Task 12: Nghiệm thu trên Edge và cập nhật tài liệu

**Việc này làm gì (nói dễ hiểu):**
Thử cả hành trình thật: bấm nói, hỏi, nghe trả lời, truyện kể tiếp. Người lớn đóng vai bé. Sau đó ghi bằng chứng để báo cáo đồ án nói đúng những gì đã kiểm.

**Cần thêm / còn thiếu:**
- Đã có: quy trình Edge, hồ sơ demo, truyện 105 có gói đã duyệt.
- Cần thêm: kịch bản dưới đây; đo thời gian chờ thật.
- Còn thiếu / ngoài phạm vi: thử với trẻ (cần Cổng C).

**Files:** Modify: `docs/STORYTELLING_ST_TC_EVIDENCE_MATRIX.md`, `tools/TtsFeasibility/README.md`

- [ ] **Step 1:** Khởi động lại Core với `GroundedAnswerMode=HeardStory` (chủ dự án làm hoặc cho phép), tài khoản demo, bật đồng ý mới.
- [ ] **Step 2: Chạy từng kịch bản**, ghi đạt/không đạt:

| Kịch bản | Mong đợi |
|---|---|
| Hỏi chi tiết vừa nghe giữa đoạn | Trả lời đúng, kể tiếp đúng chỗ |
| Kéo thanh phát bỏ qua một khúc rồi hỏi khúc đó | Không trả lời nội dung bị bỏ qua |
| Nghe hết, lật về trang đầu, hỏi trang cuối | Trả lời được |
| Hỏi bài học trước và sau khi nghe hết | Mời nghe tiếp / trả lời |
| Hỏi nối tiếp "vì sao bạn ấy làm vậy" | Đúng đối tượng |
| Tắt quyền ở tài khoản phụ huynh giữa lúc chờ | Không phát câu trả lời |
| Bấm huỷ hoặc thoát giữa lúc chờ | Không có tiếng đến muộn |
| Nhà cung cấp lỗi (đặt sai model ở bản thử) | Lời dự phòng, truyện kể tiếp |
| Đổi revision gói khi đang mở phiên | Từ chối lượt, không phát nội dung cũ |
| Chuyển công tắc về `Off` | Lệnh, từ vựng, câu đã duyệt vẫn chạy |

- [ ] **Step 3: Đo** 20 lượt từ lúc thu âm xong đến lúc nghe tiếng bằng `performance.now()` trong trang. So với D3.
- [ ] **Step 4: Chạy** toàn bộ UnitTests, `npx vitest run tests`, `npx tsc --noEmit -p .`, `npx eslint app/features/kid app/features/safety`.
- [ ] **Step 5: Cập nhật ma trận:** ST-TC-12, 13, 14 và 43–47, ghi số câu đã thử, ngày, model. Không ghi Pass cho ca chưa chạy.

---

## Cách lùi lại

Đặt `AI__StorytellingConversation__GroundedAnswerMode=Off` và khởi động lại Core. Không có dữ liệu cần hoàn tác vì kế hoạch không có migration.

## Ngoài kế hoạch này

- Lỗi 5–9 trong lần review 10/12, test `SubscriptionServiceTests` hết hạn theo ngày.
- Chuyển nhà cung cấp (D2): cần thiết kế riêng sau khi chọn. Interface soạn, kiểm và TTS hội thoại đã tách nên chỉ thêm bản cài đặt mới.
- Phần tạo truyện, tranh, giọng kể đang dùng Google trên bản deploy.
