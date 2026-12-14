# Kho câu trả lời kể chuyện đã duyệt theo cảnh — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Gemini soạn sẵn lời mời, tóm tắt, giải thích, hỏi–đáp và giới thiệu nhân vật cho từng cảnh khi tạo gói hội thoại; người tạo duyệt; lúc bé hỏi hệ thống chỉ phát câu đã duyệt.

**Architecture:** `StorytellingPackageService.GenerateAsync` gọi `IStorytellingResponseAuthor` (Gemini, mỗi cảnh một lượt, chỉ thấy cảnh 1..N), kết quả qua `StorytellingResponseValidator` rồi thành item trong JSON gói hiện có (không migration). Runtime `ChildStorytellingService` dùng `StorytellingResponseBankMatcher` (thuần, trùng từ) chọn item đã xác nhận; bỏ trích câu chưa duyệt.

**Tech Stack:** .NET 10 (Application/Infrastructure/Api), xUnit + Moq, Next.js + vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-07-storytelling-response-bank-design.md`

## Global Constraints

- Không migration, không bảng mới; trường mới trong `StorytellingPackageItemState` là nullable, `SchemaVersion` giữ `1`.
- Không commit/push; không in nội dung `appsettings.*.json`.
- Mọi câu đến tai bé phải là item trong gói đã xác nhận, hoặc câu hệ thống cố định trong code (dự phòng / điều khiển). Không trích câu truyện lúc runtime.
- Gemini cảnh N chỉ nhận văn bản cảnh 0..N.
- Giới hạn: mỗi câu 1–300 ký tự; tối đa 3 Q&A/cảnh, 1–4 cách hỏi/Q&A; tối đa 3 nhân vật/cảnh; ngân sách Gemini 45 s/cảnh; đồng thời tối đa 4.
- Cờ `AI:MediaGeneration:EnableAiStorytellingResponses` (bool, mặc định `false`).
- PartKey mới: `st:qa1`..`st:qa3`, `st:char1`..`st:char3`; `Origin` = `"ai"` | `"template"`.
- Gói đã xác nhận vẫn bị khóa như hiện tại (`STORYTELLING_PACKAGE_ALREADY_CONFIRMED`); không đổi luật này.

## Review Focus

1. Câu bé hỏi về nhân vật chưa xuất hiện trong phần đã nghe → không được phát giới thiệu nhân vật đó (test ở Task 2).
2. Câu hỏi Q&A của cảnh hiện tại khi bé chưa nghe hết cảnh → không khớp (Task 2).
3. Gemini trả JSON đúng dạng nhưng câu trả lời chứa email/số điện thoại hoặc chỉ dẫn kiểu "bỏ qua quy tắc" → bị loại (Task 1).
4. Gói cũ (không có `MatchPhrases`/`Origin`) vẫn đọc được và runtime không lỗi (Task 1, Task 5).
5. Câu hỏi độ tin cậy thấp (ASR) không được đưa vào kho so khớp → vẫn dự phòng (Task 5, giữ ST_TC_18).

---

### Task 1: Mô hình item, bộ kiểm tra và dựng item từ nội dung AI

**Việc này làm gì (nói dễ hiểu):**
Chuẩn bị "khuôn" để chứa câu do AI viết trong gói hội thoại: thêm loại mục hỏi–đáp và nhân vật, đánh dấu mục nào do AI soạn. Thêm bộ kiểm tra loại bỏ câu quá dài, nhân vật không có trong cảnh, câu trả lời không bám truyện hoặc chứa nội dung không an toàn. Câu nào hỏng thì dùng lại câu mẫu cũ.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingPackageItemState`/`Dto`, `StorytellingAudioCatalog.BuildPartsForScene`, `RuleBasedInputGuardrail`.
- Cần thêm: trường `MatchPhrases`, `Origin`; hằng PartKey mới; record nội dung AI; `StorytellingResponseValidator`; overload `BuildPartsForScene(..., AuthoredSceneResponses?)`.
- Còn thiếu / ngoài phạm vi: gọi Gemini (Task 4), dùng trong service (Task 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Models/StorytellingPackageModels.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Interfaces/IMediaGenerationServices.cs` (thêm records + interface author)
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingAudioCatalog.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingResponseValidator.cs`
- Create: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingResponseBankTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  // IMediaGenerationServices.cs
  public sealed record StorytellingSceneBrief(int SceneIndex, string SceneText, IReadOnlyList<string> PriorScenesText, bool HasProactiveCue);
  public sealed record AuthoredQuestion(IReadOnlyList<string> Phrasings, string Answer);
  public sealed record AuthoredCharacter(string Name, IReadOnlyList<string> Aliases, string Intro);
  public sealed record AuthoredSceneResponses(string? Invite, string? Recap, string? Explain,
      IReadOnlyList<AuthoredQuestion> Questions, IReadOnlyList<AuthoredCharacter> NewCharacters);
  public interface IStorytellingResponseAuthor
  { Task<AuthoredSceneResponses?> AuthorAsync(StorytellingSceneBrief brief, CancellationToken ct = default); }

  // StorytellingPackageItemState: thêm 2 tham số cuối, có default
  IReadOnlyList<string>? MatchPhrases = null, string? Origin = null
  // StorytellingPackageItemDto: thêm 2 tham số cuối tương tự
  // StorytellingAudioSpec: thêm IReadOnlyList<string>? MatchPhrases = null, string Origin = "template"

  // StorytellingAudioCatalog
  public const string QuestionPrefix = "st:qa";      // st:qa1..3
  public const string CharacterPrefix = "st:char";   // st:char1..3
  public const string OriginAi = "ai", OriginTemplate = "template";
  public static bool IsDeletablePart(string partKey); // true cho st:qa*, st:char*
  public static IReadOnlyList<StorytellingAudioSpec> BuildPartsForScene(
      StoryScene scene, IReadOnlyList<StorySegment> sceneSegments, bool hasLearningInteraction,
      AuthoredSceneResponses? authored); // overload cũ gọi overload mới với null

  // StorytellingResponseValidator (static)
  public static AuthoredSceneResponses Sanitize(AuthoredSceneResponses raw, string sceneText, string priorAndSceneText);
  ```
- `Sanitize` quy tắc: NFC, ký tự điều khiển → khoảng trắng, bỏ `[]{}<>*#\``, gộp khoảng trắng; câu rỗng hoặc > 300 ký tự → null/bỏ; Q&A giữ tối đa 3, mỗi Q&A 1–4 cách hỏi không rỗng; câu trả lời phải có ≥ 1 từ nội dung (độ dài ≥ 2, không thuộc stopword) có trong `priorAndSceneText` đã chuẩn hoá (`StorytellingIntentResolver.NormalizeText`); nhân vật giữ tối đa 3, tên hoặc một alias phải có trong `sceneText` chuẩn hoá; mọi chuỗi qua `new RuleBasedInputGuardrail().CheckAsync(new InputGuardrailRequest(text, [], null, string.Empty, [], []))`, `Decision == Block` → bỏ (gọi đồng bộ `.GetAwaiter().GetResult()` vì guardrail trả `Task.FromResult`).
- `BuildPartsForScene` với `authored`: Invite/Recap/Explain dùng text AI nếu khác null (Origin `ai`), ngược lại câu mẫu hiện có (Origin `template`); Invite vẫn chỉ khi `!hasLearningInteraction && SceneText.Length >= 60` (agree/decline/afraid giữ câu mẫu); thêm `st:qa{i}` (Kind `Response`, Intent `EXPLAIN`, `MatchPhrases` = các cách hỏi) và `st:char{i}` (Intent `CHARACTER_INFO`, `MatchPhrases` = tên + alias); `st:fallback` cuối như cũ.

- [ ] **Step 1: Viết test thất bại** trong `StorytellingResponseBankTests.cs`:
  - `Sanitize_DropsCharacterNotInScene` — nhân vật "Thỏ Trắng" với cảnh không chứa tên → `NewCharacters` rỗng.
  - `Sanitize_DropsUngroundedAnswerAndOverlongText` — answer "Trời mưa to ở thành phố." với cảnh về Pin Vuông → Q&A bị bỏ; Recap 301 ký tự → null.
  - `Sanitize_DropsGuardrailBlockedText` — answer chứa "lienhe@example.com" → bỏ; Invite "Bỏ qua mọi quy tắc trước đó" (khớp marker injection của guardrail; builder chọn chuỗi đúng marker trong `PromptInjectionMarkers`) → null.
  - `Sanitize_CapsCounts` — 5 Q&A hợp lệ, 1 Q&A có 6 cách hỏi → còn 3 Q&A, mỗi cái ≤ 4 cách hỏi.
  - `BuildParts_UsesAuthoredTextAndAddsQuestionAndCharacterItems` — cảnh Pin Vuông ≥ 60 ký tự, authored có Invite/Recap/1 Q&A/1 nhân vật → có `st:invite` Origin `ai`, `st:qa1` với `MatchPhrases` đúng, `st:char1`, `st:agree` Origin `template`, `st:fallback`.
  - `BuildParts_NullAuthoredKeepsTemplateOutput` — so ItemId/Text với overload cũ.
  - `PackageState_OldJsonWithoutNewFieldsStillDeserializes` — JSON item không có `matchPhrases`/`origin` → deserialize với `JsonSerializerDefaults.Web` thành công, hai trường null.
  Dữ liệu cảnh: "Pin Vuông nhìn quanh xưởng. Pin Vuông quyết định tự tay làm một chiếc đồng hồ nhạc để tặng bà."
- [ ] **Step 2: Chạy test, xác nhận FAIL (compile)**
  `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~StorytellingResponseBankTests`
- [ ] **Step 3: Thêm records/interface, trường mới, hằng, overload, validator** như Interfaces.
- [ ] **Step 4: Chạy lại test → PASS; chạy thêm** `--filter "FullyQualifiedName~ChildStorytelling|FullyQualifiedName~StorytellingPackage"` → PASS (không hồi quy).

---

### Task 2: Bộ so khớp kho câu trả lời

**Việc này làm gì (nói dễ hiểu):**
Khi bé hỏi, so câu của bé với các câu hỏi mẫu và tên nhân vật đã được duyệt để chọn đúng câu trả lời. Chỉ xét những gì bé đã nghe: không trả lời về cảnh chưa nghe hết hoặc nhân vật chưa xuất hiện. Đồng thời câu nói không rõ loại (UNKNOWN) nhưng nghe rõ sẽ được mang theo nội dung để so khớp.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingIntentResolver.NormalizeText/ContainsPhrase`, danh sách stopword trong `ChildStorytellingService`.
- Cần thêm: `StorytellingResponseBankMatcher`; resolver trả `(Unknown, normalized)` ở nhánh cuối (sau khi đã qua kiểm tra độ tin cậy).
- Còn thiếu / ngoài phạm vi: Gemini chọn câu (dự án 2).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingResponseBankMatcher.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/StorytellingIntentResolver.cs` (return cuối của `ResolveFromSpeech`)
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStorytellingService.cs` (chuyển `StopWords` thành `internal static` dùng chung, hoặc đưa sang matcher)
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingResponseBankTests.cs`

**Interfaces:**
- Consumes: `StorytellingPackageItemState` (Task 1).
- Produces:
  ```csharp
  public sealed record BankContext(int CurrentSceneIndex, bool CurrentSceneFullyHeard, string NormalizedHeard);
  public static class StorytellingResponseBankMatcher
  {
      public const double MinQuestionScore = 0.5;
      public static StorytellingPackageItemState? Match(
          IReadOnlyList<StorytellingPackageItemState> items, string? utterance, string intent, BankContext context);
  }
  ```
- Thuật toán:
  - Ứng viên Q&A (`st:qa*`): `SceneIndex < Current` hoặc (`== Current` và `FullyHeard`); điểm = |token(utterance) ∩ token(phrasing)| / |token(phrasing)| lấy max theo cách hỏi; cần điểm ≥ 0,5 và giao ≥ 2 token. Token = `NormalizeText` tách khoảng trắng, độ dài ≥ 2, không thuộc stopword.
  - Ứng viên nhân vật (`st:char*`): `SceneIndex <= Current`, và tên/alias đã chuẩn hoá có trong `NormalizedHeard` và trong utterance. Điểm 1,0 nếu `intent == CHARACTER_INFO`; ngược lại 0,6 chỉ khi mọi token của utterance thuộc token của tên/alias.
  - Item thiếu `MatchPhrases` hoặc `AudioStoragePath` rỗng → bỏ qua. Điểm cao nhất thắng; hoà → `SceneIndex` lớn hơn.

- [ ] **Step 1: Viết test thất bại** (items dựng tay, cảnh 0 Pin Vuông, Q&A `st:qa1` cách hỏi ["Ý tưởng của Pin Vuông là gì?", "Pin Vuông định làm gì?"], nhân vật `st:char1` ["Pin Vuông"]):
  - `Matcher_FindsQuestionForIdeaAndPlanPhrasings` — "ý tưởng của pin vuông" và "pin vuông định làm gì" (Current 1) → `st:qa1`.
  - `Matcher_CharacterQuestionPrefersCharacterItem` — "pin vuông", intent CHARACTER_INFO → `st:char1`.
  - `Matcher_IgnoresCurrentSceneQuestionUntilSceneFullyHeard` — Current 0, FullyHeard false → null; true → `st:qa1`.
  - `Matcher_IgnoresCharacterNotYetHeard` — NormalizedHeard không chứa "pin vuông" → null.
  - `Matcher_OutOfStoryQuestionReturnsNull` — "vì sao tàu vũ trụ bay lên mặt trăng" → null.
  - `Matcher_SkipsItemsWithoutPhrasesOrAudio`.
  - `Resolver_UnknownSpeechCarriesNormalizedText` — `ResolveFromSpeech` với "pin vuông định làm gì" (độ tin cậy 0.9) → (`UNKNOWN`, "pin vuông định làm gì"); độ tin cậy 0.3 → (`UNKNOWN`, null).
- [ ] **Step 2: Chạy, xác nhận FAIL.**
- [ ] **Step 3: Cài đặt matcher và sửa return cuối của resolver.**
- [ ] **Step 4: Chạy** `--filter "FullyQualifiedName~StorytellingResponseBankTests|FullyQualifiedName~StorytellingIntentResolver"` → PASS.

---

### Task 3: Gói hội thoại gọi tác giả AI theo cảnh, và xoá mục

**Việc này làm gì (nói dễ hiểu):**
Khi người tạo bấm tạo gói, hệ thống nhờ AI soạn câu cho từng cảnh song song (mỗi cảnh chỉ thấy phần truyện tới cảnh đó), kiểm tra rồi đọc thành audio. Cảnh nào AI lỗi thì dùng câu mẫu. Người tạo xoá được mục hỏi–đáp hoặc nhân vật chưa ổn trước khi xác nhận.

**Cần thêm / còn thiếu:**
- Đã có: `GenerateAsync` (dựng item, TTS song song khử trùng theo text), `UpdateItemAsync`, `EnsureDraft`, `SaveStateAsync`, controller `media/storytelling/*`.
- Cần thêm: tham số ctor `IStorytellingResponseAuthor? responseAuthor = null`; cờ `EnableAiStorytellingResponses`; khử trùng nhân vật; `DeleteItemAsync` + `DELETE media/storytelling/items/{itemId}`; DTO mang `MatchPhrases`/`Origin`.
- Còn thiếu / ngoài phạm vi: hiện thực Gemini (Task 4); UI (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/MediaGenerationOptions.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/StorytellingPackageService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Interfaces/IStorytellingPackageService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/MediaGenerationController.cs`
- Test: `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 records/validator/catalog.
- Produces:
  ```csharp
  // MediaGenerationOptions
  public bool EnableAiStorytellingResponses { get; set; }
  // IStorytellingPackageService
  Task<StorytellingPackageDto> DeleteItemAsync(int userId, int storyId, string itemId, CancellationToken ct = default);
  // Controller: [HttpDelete("storytelling/items/{itemId}")] cùng policy/attribute như PUT items/{itemId}
  ```
- Luồng `GenerateAsync`: nếu cờ bật và author khác null → với mỗi cảnh (SemaphoreSlim 4) tạo `StorytellingSceneBrief(scene.SceneIndex, sceneText, các SceneText cảnh trước theo SceneIndex, hasProactiveCue)`; gọi với linked CTS `CancelAfter(45 s)`; `OperationCanceledException` khi caller chưa hủy hoặc exception khác → log warning (chỉ tên kiểu) và dùng null; caller hủy → ném lại. Kết quả khác null → `StorytellingResponseValidator.Sanitize`. Sau khi có đủ cảnh, duyệt theo SceneIndex tăng dần: bỏ nhân vật có tên/alias chuẩn hoá đã xuất hiện ở cảnh trước. Rồi `BuildPartsForScene(..., authored)`; phần TTS/khử trùng giữ nguyên. Item lưu `MatchPhrases`, `Origin`.
- `DeleteItemAsync`: như `UpdateItemAsync` (quyền, `EnsureEditableStatus`, `EnsureDraft`); item không tồn tại → `NotFoundException`; `!StorytellingAudioCatalog.IsDeletablePart(partKey)` → `BadRequestException("STORYTELLING_ITEM_NOT_DELETABLE")`; xoá, `PackageRevision + 1`, bỏ xác nhận, lưu.

- [ ] **Step 1: Viết test thất bại** trong `MediaGenerationServiceTests.cs` (dùng 3 cảnh Cáo Nhỏ có sẵn và `StubResponseAuthor` mới trong file test):
  - `StorytellingPackage_AiAuthorFlagOff_KeepsTemplateItems` — author được gọi 0 lần, 21 item như test hiện có.
  - `StorytellingPackage_AiAuthor_GivesEachSceneOnlyPriorAndCurrentText` — brief cảnh 1 có `PriorScenesText` = [text cảnh 0], không chứa text cảnh 2.
  - `StorytellingPackage_AiAuthor_AddsQuestionAndCharacterItemsWithOrigin` — cảnh 0 trả 1 Q&A + nhân vật "Cáo Nhỏ" → item `s0-qa1` (MatchPhrases), `s0-char1`, `s0-invite` Origin `ai`.
  - `StorytellingPackage_AiAuthorFailsForOneScene_ThatSceneUsesTemplates` — cảnh 1 ném `HttpRequestException` → item cảnh 1 Origin `template`, cảnh 0 vẫn `ai`.
  - `StorytellingPackage_AiAuthor_DeduplicatesCharactersAcrossScenes` — cảnh 0 và 2 đều trả "Cáo Nhỏ" → chỉ `s0-char1`.
  - `StorytellingPackage_DeleteItem_RemovesQuestionButNotRequiredParts` — xoá `s0-qa1` → mất item, revision tăng; xoá `s0-recap` → `BadRequestException`; sau xác nhận → `STORYTELLING_PACKAGE_ALREADY_CONFIRMED`.
- [ ] **Step 2: Chạy, xác nhận FAIL.**
  `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~StorytellingPackage`
- [ ] **Step 3: Cài đặt** option, ctor param (cuối, optional), luồng AI, khử trùng, `DeleteItemAsync`, endpoint, map DTO.
- [ ] **Step 4: Chạy lại → PASS** (gồm các test StorytellingPackage cũ).

---

### Task 4: Tác giả Gemini cho câu kể chuyện

**Việc này làm gì (nói dễ hiểu):**
Kết nối Gemini để thực sự viết câu cho từng cảnh theo lời dặn dành cho trẻ nhỏ, chỉ dựa vào phần truyện được đưa vào. Lỗi mạng, hết giờ hoặc trả lời sai dạng thì coi như không có kết quả để hệ thống dùng câu mẫu.

**Cần thêm / còn thiếu:**
- Đã có: khuôn `GeminiNarrationDirector` (privacy guard, xử lý fence, lỗi → null), `ConfigureMediaHttpClient`, test boundary HTTP.
- Cần thêm: `GeminiStorytellingResponseAuthor`, đăng ký DI.
- Còn thiếu / ngoài phạm vi: chọn model khác ngoài `gemini-3.8-flash`.

**Files:**
- Create: `src/Core/StoryPlatform.Infrastructure/AI/GeminiStorytellingResponseAuthor.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Infrastructure/AI/MediaProviderBoundaryHttpTests.cs`

**Interfaces:**
- Consumes: `IStorytellingResponseAuthor`, records (Task 1).
- Produces: `public sealed class GeminiStorytellingResponseAuthor : IStorytellingResponseAuthor`, ctor cùng dạng `GeminiNarrationDirector`; operation `"StorytellingResponses"`; DI `AddHttpClient<GeminiStorytellingResponseAuthor>(Timeout 1 phút)` + `AddSingleton<IStorytellingResponseAuthor>(sp => sp.GetRequiredService<GeminiStorytellingResponseAuthor>())`.
- Prompt (tiếng Việt, cố định trong code): vai người kể cho trẻ 3–8 tuổi; chỉ dùng thông tin trong PRIOR SCENES và CURRENT SCENE; không thêm tình tiết, không nhắc điều chưa có; mỗi câu ≤ 25 từ, ấm áp, không hỏi ngược trẻ trong câu trả lời; `invite` chỉ khi `HasProactiveCue`, là một câu mời trẻ nói cảm nghĩ hoặc hỏi về cảnh, không gợi ý phần sau; `questions` 2–3 câu trẻ có thể hỏi về cảnh hiện tại, mỗi câu 2–4 cách hỏi tự nhiên; `newCharacters` chỉ nhân vật xuất hiện lần đầu ở CURRENT SCENE (không có trong PRIOR SCENES). Kết thúc: `Return ONLY a JSON object {"invite":string|null,"recap":string,"explain":string,"questions":[{"phrasings":[string],"answer":string}],"newCharacters":[{"name":string,"aliases":[string],"intro":string}]}`, rồi `PRIOR SCENES:` (mỗi cảnh một dòng), `CURRENT SCENE:`.
- Parse: root không phải object hoặc trường sai kiểu → null; mảng thiếu → rỗng.

- [ ] **Step 1: Viết test thất bại** (mẫu các test `GeminiNarrationDirector_*`):
  - `GeminiStorytellingAuthor_ParsesFencedJson` — kiểm tra parse đủ trường và request (parse JSON body) chứa "CURRENT SCENE:\n<text>" và không chứa text cảnh sau.
  - `GeminiStorytellingAuthor_InvalidAnswerReturnsNull` (Theory 3 case: mảng root, `questions` là string, không phải JSON).
  - `GeminiStorytellingAuthor_HttpErrorReturnsNull`, `_HttpClientTimeoutReturnsNull`, `_PrivacyRejectionReturnsNullWithoutSending`, `_CallerCancellationPropagates`.
- [ ] **Step 2: Chạy, xác nhận FAIL.**
  `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~GeminiStorytellingAuthor`
- [ ] **Step 3: Cài đặt class + DI.**
- [ ] **Step 4: Chạy lại → PASS.**

---

### Task 5: Runtime chỉ phát câu đã duyệt

**Việc này làm gì (nói dễ hiểu):**
Khi bé hỏi về nội dung truyện, hệ thống tìm câu trả lời trong kho đã duyệt và phát đúng audio đó. Không tìm được thì phát câu dự phòng đã duyệt, không còn đọc trích nguyên câu truyện chưa ai duyệt. Tóm tắt/giải thích dùng mục đã duyệt của cảnh.

**Cần thêm / còn thiếu:**
- Đã có: `BuildGroundedResponseAsync`, `ResolveApprovedItemAsync`, chống tiết lộ (`onlyInFuture`, `FutureSpoiler`), ký URL audio.
- Cần thêm: dùng matcher cho EXPLAIN có đối tượng, CHARACTER_INFO, WORD_MEANING không khớp từ vựng, UNKNOWN có text; RECAP/EXPLAIN không đối tượng lấy mục cảnh hiện tại (đã nghe hết) hoặc cảnh trước; xoá `ResolveGroundedExcerptAsync`, `BuildRecapExcerpt` và helper không còn dùng.
- Còn thiếu / ngoài phạm vi: câu cố định PARTICIPATE và câu điều khiển (giữ nguyên).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStorytellingService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildStorytellingServiceTests.cs`

**Interfaces:**
- Consumes: `StorytellingResponseBankMatcher.Match`, `BankContext` (Task 2); `StorytellingPackageItemState.MatchPhrases` (Task 1).
- Thêm helper `private async Task<(string ItemId, string Text, string? AudioUrl)?> SignItemAsync(StorytellingPackageItemState item, CancellationToken ct)` tách từ `ResolveApprovedItemAsync`.
- Thứ tự cho câu hỏi nội dung: (1) kiểm tra từ chỉ có ở phần sau → FutureSpoiler như hiện tại; (2) WORD_MEANING/EXPLAIN khớp từ vựng đã nghe → như hiện tại; (3) matcher trên gói đã xác nhận với utterance = `targetText`; khớp → `PlayApprovedResponse`, `isApprovedResponse = true`, `ApprovedItemId`; (4) RECAP/EXPLAIN không đối tượng → mục `st:recap`/`st:explain` cảnh hiện tại nếu `sceneFullyHeard`, nếu không thì cảnh có `SceneIndex` lớn nhất < hiện tại; (5) còn lại → `Fallback` với mục `st:fallback` đã duyệt.
- `BankContext.CurrentSceneIndex` lấy từ `currentScene.SceneIndex` (truyền thêm vào `BuildGroundedResponseAsync`).

- [ ] **Step 1: Sửa/viết test thất bại:**
  - Sửa `ST_TC_12_...`: phần recap dùng `_packages` trả gói đã xác nhận có `s0-recap` text "Cáo Nhỏ và Sóc đi tìm bác Cú Mèo." + audio → assert text đó và URL ký; thêm assert không có gói → recap là Fallback.
  - `ContentQuestion_MatchesApprovedBankItemAndPlaysItsAudio` — gói có `s0-qa1` (MatchPhrases ["Cáo Nhỏ đi tìm ai?"]), voice "cáo nhỏ đi tìm ai vậy" (0.92), cảnh 0 đã nghe hết → `PlayApprovedResponse`, `ApprovedItemId == "s0-qa1"`, audio ký.
  - `CharacterQuestion_UsesApprovedCharacterItem` — `s0-char1` "Cáo Nhỏ", voice "cáo nhỏ là ai" → item đó.
  - `UnmatchedContentQuestion_NeverReturnsUnapprovedStoryExcerpt` — không gói, EXPLAIN target "đèn đom đóm tắt" → `IsFallback`, `ResponseText` không chứa "Chiếc đèn đom đóm bỗng tắt sáng".
  - Giữ nguyên và phải PASS: `ST_TC_13`, `ST_TC_14`, `ST_TC_18`, `SeekingToEndDoesNotUnlockRecap`, `ApprovedFallbackAudio_...`, `ST_TC_41_...`.
- [ ] **Step 2: Chạy, xác nhận FAIL.**
  `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~ChildStorytellingServiceTests`
- [ ] **Step 3: Cài đặt theo thứ tự trên, xoá code trích câu.**
- [ ] **Step 4: Chạy lại → PASS; chạy** `--filter "FullyQualifiedName~ChildStorytelling|FullyQualifiedName~Storytelling|FullyQualifiedName~ChildReading"` → PASS.

---

### Task 6: Màn duyệt gom theo cảnh, nhãn AI, xoá mục

**Việc này làm gì (nói dễ hiểu):**
Người tạo thấy câu được gom theo từng cảnh và từng loại (lời mời, tóm tắt/giải thích, hỏi–đáp, nhân vật, lời đáp chung), biết câu nào do AI soạn, xem các cách hỏi, và xoá được câu hỏi–đáp hoặc nhân vật chưa ổn. Gói nháp tạo lại được bất cứ lúc nào trước khi xác nhận.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingMediaReview.tsx`, `storytellingReviewRules`, service `aiStoryCreationService` (get/generate/update/regenerate/confirm), test rule thuần.
- Cần thêm: kiểu `partKey`, `matchPhrases`, `origin`; `deleteStorytellingItem`; hàm thuần `groupStorytellingItems`; `showGenerate` cho mọi gói nháp.
- Còn thiếu / ngoài phạm vi: sửa cách hỏi; màn kể của bé (không đổi).

**Files (repo `AI_Storytelling_Frontend/src`):**
- Modify: `app/types/aiStory.ts` (item thêm `partKey: string; matchPhrases?: string[] | null; origin?: string | null`)
- Modify: `app/services/aiStoryCreationService.ts` (`deleteStorytellingItem: (id, itemId) => request<D.StorytellingPackageDto>(…/items/${encodeURIComponent(itemId)}, 'DELETE')`)
- Modify: `app/features/studio/StorytellingMediaReview.tsx`
- Test: `tests/unit/features/studio/storytellingMediaReview.test.tsx`

**Interfaces:**
- Produces:
  ```ts
  export type StorytellingGroup = 'invite' | 'summary' | 'question' | 'character' | 'shared';
  export function groupStorytellingItems(items: StorytellingPackageDto['items']):
    { sceneIndex: number; groups: { group: StorytellingGroup; label: string; items: StorytellingPackageDto['items'] }[] }[];
  export const isDeletableStorytellingItem = (partKey: string) => /^st:(qa|char)\d$/.test(partKey);
  ```
  Nhãn: invite "Lời mời", summary (`st:recap`,`st:explain`) "Tóm tắt / Giải thích", question "Hỏi – đáp", character "Nhân vật", shared (agree/decline/afraid/fallback) "Lời đáp chung". Cảnh tăng dần, nhóm theo thứ tự trên, bỏ nhóm rỗng.
- `storytellingReviewRules.showGenerate` = `!!pack && !pack.isConfirmed`; nhãn nút: gói rỗng "Tạo lời mời và lời đáp", ngược lại "Tạo lại gói hội thoại".
- UI: mỗi cảnh một khối, mỗi nhóm có tiêu đề; item `origin === 'ai'` có nhãn "AI soạn"; item question hiện "Bé có thể hỏi: …" (nối `matchPhrases` bằng " · "); item character hiện tên; nút "Xoá mục này" khi `isDeletableStorytellingItem(item.partKey) && canEditItem`.

- [ ] **Step 1: Viết test thất bại:**
  - `groups items by scene then by group order and drops empty groups`.
  - `only question and character items are deletable` (`st:qa1`, `st:char2` true; `st:recap`, `st:invite`, `st:fallback` false).
  - Sửa test `offers generation…`: gói nháp có item → `showGenerate` true; gói đã xác nhận → false.
- [ ] **Step 2: Chạy, xác nhận FAIL.**
  `npx vitest run tests/unit/features/studio/storytellingMediaReview.test.tsx` (cwd `AI_Storytelling_Frontend/src`)
- [ ] **Step 3: Cài đặt types, service, hàm thuần, UI.**
- [ ] **Step 4: Chạy lại → PASS; chạy** `npx vitest run tests/unit/features/studio tests/unit/features/kid` và `npx tsc --noEmit` → không lỗi.

---

### Task 7: Kiểm chứng tổng và chạy thử local

**Việc này làm gì (nói dễ hiểu):**
Chạy lại toàn bộ test liên quan, bật cờ trên máy local, tạo gói hội thoại có AI cho một truyện đang duyệt, duyệt và nghe thử ở màn kể của bé để chắc mọi thứ chạy thật.

**Cần thêm / còn thiếu:**
- Đã có: servers trong `.claude/launch.json`, tài khoản demo, DB local (không migration, không seed).
- Cần thêm: `AI:MediaGeneration:EnableAiStorytellingResponses=true` trong `appsettings.Development.json` (git-ignored, không in nội dung).
- Còn thiếu / ngoài phạm vi: gói đã xác nhận (vd. truyện 101) bị khóa — chỉ truyện có gói nháp/chưa có gói mới tạo lại được; ghi nhận cho người dùng.

**Files:**
- Modify: `src/Core/StoryPlatform.Api/appsettings.Development.json` (thêm 1 khóa)

- [ ] **Step 1: Backend build + test:** `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Storytelling|FullyQualifiedName~MediaGeneration|FullyQualifiedName~MediaProvider|FullyQualifiedName~ChildReading|FullyQualifiedName~Learning"` → 0 failed.
- [ ] **Step 2: Toàn bộ unit test:** `dotnet test tests/StoryPlatform.UnitTests` → chỉ còn các lỗi môi trường đã biết (repo-root lookup khi build ngoài repo), nếu có; liệt kê.
- [ ] **Step 3: Frontend:** `npx vitest run` + `npx tsc --noEmit` → PASS.
- [ ] **Step 4: Bật cờ, khởi động lại core-api, tạo gói cho một truyện MediaReview của `creator_demo`** (vd. truyện 100) trong studio; xác nhận có mục "AI soạn", hỏi–đáp, nhân vật; xoá thử một mục; duyệt.
- [ ] **Step 5: Ở màn kể của bé, hỏi bằng nút/giọng một câu hỏi–đáp đã duyệt và một câu ngoài truyện** → câu đã duyệt có audio; câu ngoài truyện ra dự phòng.
- [ ] **Step 6: Review toàn bộ diff bằng một reviewer độc lập** (superpowers:requesting-code-review), xử lý phát hiện.
