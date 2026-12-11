# AI Intent Fallback (OpenAI) Implementation Plan

Codex thực hiện trực tiếp theo quy định của workspace. Các bước bên dưới ghi thứ tự thiết kế và kiểm thử dự kiến.

**Goal:** When keyword matching returns a fallback for a child's spoken content question, let OpenAI pick one approved, already-heard package item (or vocabulary entry) from a server-built candidate list, gated by a new parent toggle.

**Architecture:** Application builds candidates with the same eligibility rules as keyword matching. When a voice turn falls back, Core checks Owner consent, sanitizes the transcript and reserves a dispatch slot. The Infrastructure adapter calls OpenAI Chat Completions through `HttpClient` with a strict schema for `{intent, candidateId}`. Core rechecks permission and validates the pick before playing the approved item.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit, Next.js + Vitest.

**Spec:** `docs/superpowers/specs/2026-12-08-ai-intent-fallback-design.md`

Đã nối nhánh OpenAI vào Core và màn hình An toàn, với hai cờ vận hành mặc định tắt. Migration `AddAiIntentUnderstandingToSafetyPolicy` đã tạo và kiểm tra nội dung. Kiểm thử phụ huynh chạy trên màn hình An toàn thật bằng Edge với API giả lập, dùng case `ParentStorytellingAiConsent` trong `tests/smoke/core-flows.mjs`.

Cấu hình Core đọc cờ `AI:MediaGeneration:EnableAiIntentFallback`, xác nhận `AI:OpenAI:ZeroDataRetentionConfirmed`, model `AI:OpenAI:IntentModel` và khóa `AI:OpenAI:ApiKey` từ .NET user-secrets khi phát triển local.

Để kiểm tra khóa và model trước khi có ZDR, chạy `powershell -NoProfile -File tools/Test-OpenAiIntentConnection.ps1` từ thư mục gốc backend để chuẩn bị payload. Thêm `-Live` để gửi một lượt Chat Completions với câu hỏi và nhãn cố định do công cụ tự tạo. Kết quả mong đợi là `WORD_MEANING / c1`. Công cụ độc lập với Core và database.

Kiểm thử quota trên PostgreSQL và kiểm thử xuyên suốt cần môi trường đã áp dụng migration. Xác nhận ZDR có hiệu lực trên project OpenAI trước khi bật nhánh OpenAI của Core. Chỉ đo P95 từ khi kết thúc lời nói đến khi phát audio trên luồng xuyên suốt.

## Global Constraints

- Every sentence played to the child is an approved package item or approved vocabulary (ST-BR-11); the model never writes text.
- Never send answers, story text, child name, session id to OpenAI; only utterance + candidate `{id, kind, labels}`; max 40 candidates, nearest scene first.
- Not called for: control commands, ASR below threshold (`MinAverageConfidence 0.65` / `MinWordConfidence 0.50` → target null), FUTURE_SPOILER, button turns.
- Gates (all): server flag enabled, ZDR confirmed, API key present, approved package present, and effective AI consent from the current Owner plus effective voice consent. Recheck consent before dispatch and before playing the result.
- Output: `{"intent":"WORD_MEANING|EXPLAIN|CHARACTER_INFO|RECAP|NONE","candidateId":"c3"|null}`; kind compatibility WORD_MEANING↔vocab, CHARACTER_INFO↔character, RECAP↔recap, EXPLAIN↔qa|explain; anything else = no pick.
- Start the 2 s turn budget at Core ingress, before reading the audio and running ASR. AI uses the remaining time after reserving time for the response, capped at 1,500 ms. Skip AI if the budget is exhausted and discard late results.
- Mask the child's known profile names before dispatch (currently `ChildProfile.Nickname`). Match whole phrases regardless of case, accents or ASR punctuation. Block likely self-identification or address disclosures and run the existing outbound guard on the sanitized payload.
- Reserve at most 20 slots per reading session in PostgreSQL using `TelemetryLog` and the existing transaction advisory-lock pattern. Commit each reservation before sending HTTP. Return fallback on duplicates, lock timeout or database errors, and record `ai_capped` on exhaustion.
- Telemetry adds `intentSource` (`keyword|ai|ai_none|ai_error|ai_capped`) and `aiLatencyMs` when called. Exclude both raw and masked transcripts from logs.
- `ApiKey` only via user-secrets / environment variables; never in repo files; `store: false` in every request.
- Planned migration `AddAiIntentUnderstandingToSafetyPolicy` adds the toggle (default false), nullable `AiIntentConsentAt` and nullable `AiIntentConsentByUserId`. Each migration operation requires an explicit request per backend `AGENTS.md`.
- Reading-screen API contract unchanged; frontend has no mocks in `app/`, Vietnamese UI copy, token colors only.
- Gemini TTS and creator-side Gemini authoring stay unchanged.

## Review Focus

1. Child repeats a keyword-matched question → classifier must NOT be called (latency + cost); a keyword hit must stay `intentSource: keyword`.
2. Model returns a candidate id that maps to an item of a scene the child skipped (flipped past) → impossible by construction, but the validator must also reject unknown ids; pinned in Task 2/5 tests.
3. Recheck Owner consent and voice permission before dispatch and before using the provider result. Cover revocation at both points in Task 5.
4. Old frontend (children page `keptPolicyFields`) saves a policy without the new field → stored value must be kept, not reset (Task 4 test with `null`).
5. ASR consumes some or all of the shared deadline → use the remaining time or skip dispatch. Deadline expiry returns fallback; caller cancellation propagates (Task 5 tests).

---

### Task 1: Shared eligibility + candidate builder

**Việc này làm gì (nói dễ hiểu):**
Trước khi hỏi AI, máy chủ phải tự lập danh sách "những câu trả lời bé được phép nghe lúc này". Danh sách chỉ gồm câu đã duyệt, có audio, thuộc phần bé đã nghe hết. Luật lọc này đang nằm trong bộ so khớp từ khoá; task này tách nó ra để cả đường từ khoá và đường AI dùng chung một luật, tránh hai đường lệch nhau. Mỗi mục trong danh sách chỉ mang mã ngắn và nhãn (cách hỏi, tên nhân vật, từ), không có câu trả lời.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingResponseBankMatcher.Match` với luật cảnh đã nghe + tên nhân vật chính đã nghe; `ResolveSceneSummaryAsync` (tóm tắt/giải thích cảnh hiện tại nếu nghe hết, nếu không thì cảnh đã nghe gần nhất); `heardVocab` trong `ResolveClaimedTurnAsync`.
- Cần thêm: `StorytellingResponseBankMatcher.EligibleItems`; `StorytellingIntentCandidates.Build` tạo danh sách `c1..cN` (≤40, cảnh gần nhất trước); `Match` dùng lại `EligibleItems`.
- Còn thiếu / ngoài phạm vi: gọi AI và kiểm kết quả (Task 2, 5).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingResponseBankMatcher.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingIntentCandidates.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingIntentCandidatesTests.cs` (create)

**Interfaces:**
- Produces:
  - `public static IEnumerable<StorytellingPackageItemState> EligibleItems(IReadOnlyList<StorytellingPackageItemState> items, BankContext context)` — qa/char items with `MatchPhrases.Count > 0`, non-empty `AudioStoragePath`, `SceneIndex <= Current && HeardSceneIndexes.Contains(SceneIndex)`, char items additionally need canonical `MatchPhrases[0]` in `context.NormalizedHeard`.
  - `public sealed record IntentCandidate(string Id, string Kind, IReadOnlyList<string> Labels);` (wire shape)
  - `public sealed record StorytellingIntentCandidate(IntentCandidate Wire, StorytellingPackageItemState? Item, StoryVocabulary? Vocabulary);`
  - `public static IReadOnlyList<StorytellingIntentCandidate> StorytellingIntentCandidates.Build(IReadOnlyList<StorytellingPackageItemState> items, BankContext context, IReadOnlyList<StoryVocabulary> heardVocab, int? summarySceneId)` — `summarySceneId` = current scene id when fully heard, else previous heard scene id, else null; recap/explain items for that scene with audio become `recap`/`explain` candidates labelled `"tóm tắt đoạn vừa nghe"` / `"giải thích đoạn vừa nghe"`. Order: summary first, then eligible items by `SceneIndex` desc, then vocab; truncate to `MaxCandidates = 40`; ids assigned `c1..` after truncation.

- [ ] **Step 1: Write failing tests** in `StorytellingIntentCandidatesTests`:
  - `Build_ExcludesItemsOfUnheardAndSkippedScenes` — items in scenes 1,2,3; `HeardSceneIndexes={1,3}`, current 3 → no candidate with `Item.SceneIndex == 2`; none with index > 3.
  - `Build_CharacterNeedsCanonicalNameHeard` — char item `MatchPhrases ["Pin Vuông","Pin"]`, heard text without "pin vuông" → excluded.
  - `Build_WireCarriesOnlyIdKindLabels` — serialize `Wire` list with `System.Text.Json`; assert JSON does not contain the item `Text` nor scene text; ids are `c1`, `c2`…
  - `Build_AddsSummaryAndVocabCandidates` — `summarySceneId` set → first candidate kind `recap`; heard vocab "đèn tín hiệu" → kind `vocab`, label `"đèn tín hiệu"`.
  - `Build_CapsAt40NearestSceneFirst` — 60 eligible qa items over scenes 1..6 → `Count == 40`, all from scenes with the highest indexes.
  - `Match_StillUsesSameEligibility` — existing `StorytellingResponseBankTests` keep passing (run them).

- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StorytellingIntentCandidates"` — Expected: FAIL (types not defined).

- [ ] **Step 3: Implement** `EligibleItems` (move the two `continue` checks out of `Match`, keep `Match` scoring on top of it) and `StorytellingIntentCandidates.Build`.

- [ ] **Step 4: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StorytellingIntentCandidates|FullyQualifiedName~StorytellingResponseBank"` — Expected: PASS.

---

### Task 2: Classifier port + result validation

**Việc này làm gì (nói dễ hiểu):**
Định nghĩa "ổ cắm" để tầng nghiệp vụ hỏi AI mà không phụ thuộc OpenAI cụ thể, và luật kiểm câu trả lời của AI. AI chỉ được chọn một mã có trong danh sách, và loại mục phải khớp với ý định (hỏi nghĩa từ thì phải chọn từ vựng, hỏi nhân vật thì phải chọn nhân vật…). Sai bất cứ điều gì thì coi như AI không chọn được.

**Cần thêm / còn thiếu:**
- Đã có: hằng ý định `StorytellingIntents` (WordMeaning, Explain, CharacterInfo, Recap).
- Cần thêm: `IStorytellingIntentClassifier`, `IntentClassificationRequest`, `IntentClassification`, `StorytellingIntentCandidates.Resolve`.
- Còn thiếu / ngoài phạm vi: adapter OpenAI (Task 3).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Interfaces/IStorytellingIntentClassifier.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/StorytellingIntentCandidates.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/StorytellingIntentCandidatesTests.cs`

**Interfaces:**
- Consumes: `IntentCandidate` and `StorytellingIntentCandidate` (Task 1).
- Produces:
  - `public sealed record IntentClassificationRequest(string Utterance, IReadOnlyList<IntentCandidate> Candidates);`
  - `public sealed record IntentClassification(string Intent, string? CandidateId);`
  - `IStorytellingIntentClassifier.CanDispatch(request)` checks eligibility for outbound HTTP before reserving a slot. `ClassifyAsync(request, ct)` returns null on provider error or unavailable configuration.
  - `public static StorytellingIntentCandidate? StorytellingIntentCandidates.Resolve(IntentClassification classification, IReadOnlyList<StorytellingIntentCandidate> candidates)`.

- [ ] **Step 1: Write failing tests**:
  - `Resolve_ReturnsCandidateWhenIdKnownAndKindMatches` — theory rows: (WORD_MEANING, vocab), (CHARACTER_INFO, character), (RECAP, recap), (EXPLAIN, qa), (EXPLAIN, explain) → non-null.
  - `Resolve_RejectsUnknownIdWrongKindNoneOrBadIntent` — rows: id `"c99"`; (WORD_MEANING, qa); intent `NONE` with id; intent `"STOP"`; id null → all null.

- [ ] **Step 2: Run** the filter from Task 1 — Expected: FAIL (compile).
- [ ] **Step 3: Implement** the records, interface and `Resolve` (ordinal comparisons).
- [ ] **Step 4: Run** — Expected: PASS.

---

### Task 3: OpenAI adapter + options + DI

**Việc này làm gì (nói dễ hiểu):**
Viết phần thật sự gửi câu bé nói (dạng chữ) và danh sách nhãn tới OpenAI, rồi đọc mã AI chọn. Phần này kiểm quyền riêng tư trước khi gửi, yêu cầu OpenAI không lưu dữ liệu, và chỉ gửi khi đã có khoá API và đã xác nhận chế độ không lưu dữ liệu (ZDR). Mọi lỗi (mạng, hết giờ, AI từ chối, trả sai dạng) đều thành "không chọn được" để bé vẫn nghe câu dự phòng.

**Cần thêm / còn thiếu:**
- Đã có: khuôn `GeminiStorytellingResponseAuthor` (privacy guard, `MediaProviderDiagnostics`, xử lý hủy), `IMediaOutboundPrivacyGuard`, `MediaGenerationOptions` (singleton).
- Cần thêm: `OpenAiOptions` (`AI:OpenAI`), `OpenAiStorytellingIntentClassifier`, cờ `MediaGenerationOptions.EnableAiIntentFallback`, đăng ký DI (HttpClient không retry để giữ 2 s).
- Còn thiếu / ngoài phạm vi: tài khoản OpenAI, hợp đồng ZDR, chọn model — người dùng tự cấu hình qua user-secrets/biến môi trường; không ghi khoá vào repo.

**Files:**
- Create: `src/Core/StoryPlatform.Infrastructure/AI/OpenAiOptions.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/AI/OpenAiStorytellingIntentClassifier.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/MediaGenerationOptions.cs` (add `public bool EnableAiIntentFallback { get; set; }`)
- Modify: `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Infrastructure/AI/OpenAiStorytellingIntentClassifierTests.cs` (create; reuse the stub-handler style of `MediaProviderBoundaryHttpTests`)

**Interfaces:**
- Consumes: `IStorytellingIntentClassifier`, `IntentClassificationRequest`, `IntentClassification` (Task 2).
- Produces:
  - `AI:OpenAI` gồm `ApiKey` (user-secrets), `IntentModel` (mặc định `gpt-6-luna`) và `ZeroDataRetentionConfirmed` (mặc định tắt). HTTP dùng địa chỉ OpenAI cố định.
  - `OpenAiStorytellingIntentClassifier(HttpClient, IOptions<OpenAiOptions>, ILogger<...>, IMediaOutboundPrivacyGuard? privacyGuard = null) : IStorytellingIntentClassifier`
  - Request: `POST https://api.openai.com/v1/chat/completions` với Bearer API key, `store:false`, `reasoning_effort:"none"` và `response_format` kiểu `json_schema` ở chế độ strict. User message gồm `utterance` và `candidates`, mỗi ứng viên chỉ có `id`, `kind` và `labels`. Chỉ chấp nhận `content` hợp lệ khi `finish_reason` là `stop` và model không trả `refusal`.
  - Returns null without sending when: `ApiKey` blank, `IntentModel` blank, `ZeroDataRetentionConfirmed == false`, privacy guard throws.
  - Operation name for diagnostics `"StorytellingIntent"`; never log prompt/utterance text (log only lengths).
  - Register the typed HTTP client and classifier port in DI. Bound dispatch with the linked cancellation token supplied by Core and avoid retries.

- [ ] **Step 1: Write failing tests**:
  - `ValidStructuredOutput_ReturnsClassification` — stub returns `{"choices":[{"message":{"content":"{\"intent\":\"EXPLAIN\",\"candidateId\":\"c2\"}"}}]}` → `("EXPLAIN","c2")`.
  - `Request_HasStoreFalse_StrictSchema_KeyOnlyInHeader` — capture request: body JSON `store == false`, `response_format.json_schema.strict == true`, body string does not contain the key, `Authorization` header is `Bearer <key>`, URL ends `/chat/completions`, model = configured.
  - `Request_ContainsNoAnswerText` — candidates built with labels only; assert body contains the utterance and labels and nothing else from a marker answer string passed nowhere (guards that the adapter serializes only `IntentCandidate`).
  - `Refusal_ReturnsNull`, `MalformedContent_ReturnsNull` (content `"not json"` and `{"intent":5}`), `Http500_ReturnsNull`.
  - Verify the adapter honors a linked cancellation token. Task 5 distinguishes the turn deadline from caller cancellation.
  - `CallerCancellation_Throws` — pre-cancelled token → `OperationCanceledException`.
  - `MissingKey_NoRequest`, `ZdrNotConfirmed_NoRequest`, `MissingModel_NoRequest`, `PrivacyGuardRejects_NoRequest` — handler call count 0, result null.

- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~OpenAiStorytellingIntentClassifier"` — Expected: FAIL (compile).
- [ ] **Step 3: Implement** options, adapter, the `EnableAiIntentFallback` flag and DI registration.
- [ ] **Step 4: Run** the filter — Expected: PASS. Then `dotnet build src/Core/StoryPlatform.Api --artifacts-path <scratchpad>/rb-art` — Expected: 0 errors.

---

### Task 4: SafetyPolicy column, migration, DTO, service rules

**Việc này làm gì (nói dễ hiểu):**
Thêm lựa chọn "Cho phép AI giúp hiểu câu hỏi của bé" vào cài đặt an toàn của từng bé, mặc định tắt. Lựa chọn này chỉ có tác dụng khi bé đã được bật trả lời bằng giọng nói và phụ huynh chính đã đồng ý; tắt giọng nói thì lựa chọn AI cũng tắt theo. Ứng dụng cũ không gửi trường này thì giá trị đang lưu được giữ nguyên.

**Cần thêm / còn thiếu:**
- Đã có: entity `SafetyPolicy`, `SafetyPolicyConfiguration` (HasDefaultValue), `SetSafetyPolicyRequestDto` (trường `bool?` = giữ nguyên), `ApplyRequest`/`ApplyVoiceSetting`, `MapToDto`, `Snapshot` (audit), seed `07_safety_policies.sql` có danh sách cột rõ ràng (cột mới tự nhận default, không cần sửa seed).
- Cần thêm: ba trường trong migration dự kiến, DTO đọc/ghi cho công tắc và xác nhận, luật Owner consent trong service và cập nhật `Database/ai_storytelling_platform.dbml`.
- Điều kiện chạy: thao tác tạo hoặc áp dụng migration phải được yêu cầu rõ theo backend `AGENTS.md`.

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/SafetyPolicy.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/SafetyPolicyConfiguration.cs`
- Create (generated): `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddAiIntentUnderstandingToSafetyPolicy.cs` + `.Designer.cs`; Modify snapshot
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/Safety/DTOs/SafetyPolicyDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/Safety/Services/SafetyPolicyService.cs`
- Modify: `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/Safety/SafetyPolicyServiceTests.cs`

**Interfaces:**
- Store `AiIntentUnderstandingEnabled` (default false), `AiIntentConsentAt` and `AiIntentConsentByUserId`. Expose the existing planned effective flag. Accept a nullable toggle and an explicit `aiIntentConsentAccepted` acknowledgment for enabling. Derive the authenticated consenting Owner and UTC timestamp on the server.
- After `ApplyVoiceSetting`, require explicit confirmation from the Owner to enable AI. Audit grant and revocation. Turning off voice or AI clears active consent and preserves its audit history. Re-enabling requires confirmation. An older client omitting the AI fields keeps the active state if voice permission still applies.

- [ ] **Step 1: Write failing tests** in `SafetyPolicyServiceTests`:
  - `AiIntent_OwnerWithVoiceConsent_CanEnable` → stored true, `EffectiveAiIntentUnderstandingEnabled` true.
  - `AiIntent_SupervisorCannotEnable` even when voice is enabled.
  - `AiIntent_RequiresExplicitAcknowledgment`, `AiIntent_RecordsAuthenticatedOwnerAndUtc` and `AiIntent_ReenableAfterRevocationRequiresConsent`.
  - `AiIntent_TurningVoiceOff_ClearsAi`.
  - `AiIntent_NullInRequest_KeepsStoredValue`.
  - `AiIntent_OutdatedConsent_EffectiveFalse`.
  - `AiIntent_DefaultsFalse_OnCreate`.
  - Run `MigrationChainSchemaTests` after Step 3 (it checks the chain covers the model).
- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SafetyPolicyService"` — Expected: FAIL (compile).
- [ ] **Step 3: Implement** entity, configuration, DTOs, service rule and audit snapshot. When migration creation is explicitly requested, generate `AddAiIntentUnderstandingToSafetyPolicy`. Verify `Up` adds the boolean default false and the two nullable consent fields, and `Down` removes them. Update dbml.
- [ ] **Step 4: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SafetyPolicy|FullyQualifiedName~MigrationChainSchema"` — Expected: PASS.

---

### Task 5: Wire the fallback into ChildStorytellingService

**Việc này làm gì (nói dễ hiểu):**
Nối vào lượt nói của bé sau khi từ khoá trả dự phòng. Core kiểm tra đồng ý, lọc riêng tư, giữ suất gọi rồi hỏi AI trong phần thời gian còn lại của lượt và tối đa 1,5 giây. Core xác minh quyền một lần nữa trước khi phát mục đã duyệt.

**Cần thêm / còn thiếu:**
- Đã có: `InteractVoiceAsync`/`ProcessAsync`/`ResolveClaimedTurnAsync`/`BuildGroundedResponseAsync`, `RequireVoicePermissionAsync`, `SignItemAsync`, `SignVocabularyAudioAsync`, `ApprovedResponse`, `LogTurnAsync`.
- Cần thêm: tham số constructor `IStorytellingIntentClassifier? intentClassifier = null, MediaGenerationOptions? mediaOptions = null`; bước AI sau `BuildGroundedResponseAsync`; `intentSource`/`aiLatencyMs` trong payload telemetry.
- Còn thiếu / ngoài phạm vi: E2E với OpenAI thật (Task 7, cần khoá của người dùng).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStorytellingService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Interfaces/IStorytellingAiDispatchLimiter.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Repositories/PostgresStorytellingAiDispatchLimiter.cs`
- Modify: `src/Core/StoryPlatform.Domain/Enums/TelemetryEventType.cs`, `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildStorytellingServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/StorytellingAiDispatchLimiterPostgresTests.cs`

**Interfaces:**
- Consumes: `StorytellingIntentCandidates.Build/Resolve` (Task 1–2), `IStorytellingIntentClassifier` (Task 2), `MediaGenerationOptions.EnableAiIntentFallback` (Task 3), `SafetyPolicy.AiIntentUnderstandingEnabled` (Task 4).
- Extend `IntentTrace` with `ai_capped`. Only voice turns enter the AI branch. Apply Global Constraints, re-read effective Owner AI consent and voice permission before dispatch, and recheck before using the result.
- Carry the monotonic start of the turn through ASR. Use a linked deadline capped at `min(1500 ms, remaining turn time after response reserve)`. Local timeout returns fallback, while caller cancellation propagates. Check the deadline again before accepting late results.
- Build the provider payload from masked text only. After checking eligibility and privacy, call `IStorytellingAiDispatchLimiter.TryReserveAsync(readingSessionId, normalizedTurnId, ct)`. Results are `Reserved`, `Duplicate`, `Capped` or `Unavailable`. Dispatch only on `Reserved`, still within the turn deadline.
- The PostgreSQL adapter uses an isolated database context and a short `ReadCommitted` transaction. Reuse the `pg_advisory_xact_lock` pattern in `UnitOfWork` with a dedicated reading-session lock namespace. Under that lock, query `StorytellingAiDispatchReserved` records for the session, reject a matching turn hash, reject a count of 20, or insert one record and commit. Use the deadline token for lock waiting and database work. Dispose the transaction before OpenAI HTTP. Count committed slots even when an outbound call later fails or never starts, so ambiguous failures cannot lead to duplicate sends. Reservation records remain available for the active session and stay separate from completed-turn metrics. The event type uses the existing string column; it requires no schema change.
- Picked item → `ApprovedResponse(turnId, <intent from classification>, defaultResume, await SignItemAsync(item))`; picked vocab → same shape as `ResolveWordMeaningAsync` success (`$"{Term}: {Definition}"`, `SignVocabularyAudioAsync`, approved flag true, intent `WORD_MEANING`).

- [ ] **Step 1: Write failing tests** (stub classifier records calls; build fixtures like existing tests):
  - `AiIntent_PinVuongIdeaQuestion_PlaysApprovedQaItem` — utterance "ý tưởng của pin vuông là gì" (keyword → WORD_MEANING → fallback); stub returns `EXPLAIN` + id of the qa candidate → response `ApprovedItemId` = that item, `IsApprovedResponse` true; telemetry payload `intentSource == "ai"`, `aiLatencyMs` present.
  - `AiIntent_KeywordHit_DoesNotCallClassifier` (`intentSource == "keyword"`).
  - `AiIntent_NotCalled_ForCommandsLowAsrSpoilerAndButtons` — theory: "kể chậm thôi", low-confidence words, future-only question, button `InteractAsync` → 0 calls.
  - `AiIntent_NotCalled_WhenParentToggleOffConsentMissingOrServerFlagOff` — theory over the three gates → 0 calls, fallback.
  - `AiIntent_NotCalled_WhenPolicyChangedBeforeCall` — toggle on at start, policy repo returns AI off on the re-check read → 0 calls.
  - `AiIntent_UnknownIdOrWrongKind_FallsBack` (`ai_none`), `AiIntent_ClassifierNull_FallsBack` (`ai_error`).
  - Slow ASR exhausts the budget and skips dispatch. Partial budget caps the call by remaining time and 1,500 ms. Late results are discarded.
  - Inspect the serialized request for masked nicknames, including casing, missing accents and punctuation. Verify whole-word matching and zero calls for self-identification or address disclosures.
  - Exercise the 21st request, concurrent and duplicate turns, separate sessions and quota store failure. Verify `ai_capped` on exhaustion.
  - In PostgreSQL integration tests, use distinct contexts and simultaneous requests. Verify exactly 20 committed reservations for at least 21 distinct turns, exactly one reservation for concurrent copies of the same turn, and isolation across sessions. Unit tests use a limiter stub for the Core branches; they do not prove cross-instance atomicity.
  - Revoke AI or voice consent during the call and verify the result is discarded.
  - `AiIntent_CallerCancels_Throws`.
  - `AiIntent_RequestCarriesNoAnswerOrStoryText` — inspect captured `IntentClassificationRequest`: serialized JSON excludes every item `Text` and every segment `TextContent`.
- [ ] **Step 2: Run** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildStorytellingService"` — Expected: new tests FAIL.
- [ ] **Step 3: Implement** the reservation adapter and registration, then wire gating, AI dispatch and telemetry into Core.
- [ ] **Step 4: Run** the filter — Expected: PASS (all existing ChildStorytelling tests too).

---

### Task 6: Parent toggle in the frontend

**Việc này làm gì (nói dễ hiểu):**
Trên trang Cài đặt an toàn, khi Owner bật công tắc AI, mở popup giải thích rằng một số câu hỏi dạng chữ đã qua lọc sẽ được gửi đến OpenAI để chọn câu đáp đã duyệt. Xác nhận mới gửi yêu cầu bật. Hủy popup giữ trạng thái trước đó. Khóa thao tác bật khi quyền giọng nói chưa hiệu lực hoặc người thao tác không phải Owner.

**Cần thêm / còn thiếu:**
- Đã có: `SafetyWorkspace.tsx` (toggle giọng nói, gửi `voiceAnswersEnabled`), `Toggle`, `SafetyBlocks.tsx` (`keptPolicyFields`), kiểu trong `backendContracts.ts`/`childProfile.ts`.
- Cần thêm: trường cấu hình và hiệu lực AI trong kiểu, công tắc và hộp thoại xác nhận trong `SafetyWorkspace.tsx`, dùng lại `Toggle` và `Dialog`.
- Còn thiếu / ngoài phạm vi: `keptPolicyFields` không cần thêm vì backend giữ giá trị khi trường vắng (`null`).

**Files:**
- Modify: `AI_Storytelling_Frontend/src/app/types/backendContracts.ts`, `AI_Storytelling_Frontend/src/app/types/childProfile.ts`
- Modify: `AI_Storytelling_Frontend/src/app/features/safety/SafetyWorkspace.tsx`
- Test: Edge smoke `ParentStorytellingAiConsent` in `AI_Storytelling_Frontend/src/tests/smoke/core-flows.mjs`

**Interfaces:**
- Use the effective AI state returned by the server. Send the explicit acknowledgment only after confirming the dialog. Omit the AI fields on unrelated policy saves and send false when Owner revokes AI consent.

- [x] Implement types, server effective state, the toggle and Owner confirmation dialog.
- [x] Verify Owner cancels, confirms with an explicit acknowledgment and later revokes AI consent on the real safety page with a mocked API. Run TypeScript and the scoped ESLint checks.

---

### Task 7: Full verification

**Việc này làm gì (nói dễ hiểu):**
Chạy toàn bộ kiểm thử backend và frontend để chắc không làm hỏng gì, và ghi lại cách thử tay trên máy local khi người dùng đã có khoá OpenAI.

**Cần thêm / còn thiếu:**
- Đã có: bộ test backend (6454) và frontend (1356) đang xanh.
- Cần thêm: chạy lại toàn bộ; ghi hướng dẫn E2E thủ công trong báo cáo cuối.
- Còn thiếu / ngoài phạm vi: áp migration vào DB local và E2E với OpenAI thật — cần người dùng duyệt và cấu hình khoá/ZDR.

**Files:** none.

- [ ] **Step 1:** Run `dotnet test tests/StoryPlatform.UnitTests` and record actual totals. If restarting Core for verification, explicitly disable startup migrations.
- [ ] **Step 2:** `cd AI_Storytelling_Frontend/src; npx vitest run tests; npx tsc --noEmit -p .` — Expected: all pass, 0 errors.
- [ ] **Step 3:** Run a mock HTTP E2E with synthetic utterances first. For a live-provider run, verify ZDR on the actual project before enabling the configuration. Use an eligible test session with a confirmed package and an Owner who confirms through the dialog, after the authorized schema update.
- [ ] **Step 4:** Verify that “ý tưởng của Pin Vuông là gì” reaches the approved answer, a likely self-disclosure produces no provider call, and the 21st eligible request shows `ai_capped`. Measure from end of speech to first playback to validate the end-to-end P95 target.
