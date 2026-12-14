# Ngân sách token cho mỗi lượt tạo truyện AI — Implementation Plan

> **Cách thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex làm từng Task, Claude review diff và tự chạy test sau mỗi Task. Steps dùng checkbox (`- [ ]`). Không có bước commit: người dùng tự commit.

**Goal:** Mỗi lượt tạo truyện AI có một ngân sách token ẩn. Mọi lần gọi LLM, kể cả lần lỗi, đều trừ vào ngân sách này. Hết ngân sách thì chặn thử lại miễn phí. Khi từ chối, bỏ dở hoặc xoá truyện, lượt chỉ được trả nếu truyện đã dùng ít token.

**Architecture:** AI API đếm token theo từng HTTP request và gửi về qua header. Core có một `DelegatingHandler` đọc header, rồi ghi số token vào bảng `story_ai_token_usages`, gắn với truyện (qua ngữ cảnh `AsyncLocal` do worker mở) và với lượt đang giữ. `TokenQuotaService` dùng tổng token của lượt để chặn thử lại, chốt lượt (trả hoặc trừ) và mua thêm ngân sách.

**Tech Stack:** .NET 8, EF Core (PostgreSQL; test API dùng SQLite `EnsureCreated`), xUnit, Moq.

**Spec:** `docs/superpowers/specs/2026-12-13-story-ai-token-budget-design.md`. Đọc spec trước. Plan này chỉ ghi các quyết định spec chưa chốt tới mức tên và chữ ký.

## Global Constraints

- Header AI API: `X-AI-Input-Tokens`, `X-AI-Output-Tokens` (số nguyên). Thiếu hoặc hỏng thì coi là 0.
- `PlanSettings.AiTokenBudgetPerCredit` mặc định `250000`, hợp lệ `10000–5000000`. `PlanSettings.AiCreditRefundMaxUsedPercent` mặc định `30`, hợp lệ `0–100`.
- Trả lượt khi `used * 100 < TokenBudget * percent` (so sánh bằng `long`). Hết ngân sách khi `used >= TokenBudget`.
- Mã lỗi: `AI_TOKEN_BUDGET_EXHAUSTED`, `AI_TOKEN_BUDGET_NOT_APPLICABLE`, `AI_GENERATION_IN_PROGRESS`, `OUTLINE_INPUT_CHANGE_REQUIRED`. Mọi lỗi đều là `ConflictException(message, errorCode)` (409). Message bằng tiếng Việt.
- Lượt có `TokenBudget == null` (legacy): giữ **đúng** hành vi cũ ở mọi nơi.
- Token chỉ tính cho `IAIStoryGenerationClient` và `IModelModerationProvider`. Không tính media hay các client AI khác.
- Không được bỏ qua, rút ngắn hay đổi thứ tự guardrail, kiểm duyệt hoặc bước người duyệt.
- Chỉ được đổi kỳ vọng của test cũ thuộc 2 nhóm ghi ở spec mục 8. Mỗi test đổi phải liệt kê kèm lý do. Test cũ khác hỏng thì dừng và báo.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string. Không commit, push hay tạo branch.

## Review Focus

1. **Token của job đang chạy rơi sang lượt mới sau top-up.** Top-up phải trả `AI_GENERATION_IN_PROGRESS` khi truyện có job dàn ý hoặc nội dung ở trạng thái `Pending` hay `Processing`. Test thuộc Task 4.
2. **Ghi token trong transaction của job bị rollback thì mất dữ liệu.** Recorder phải ghi trong scope DI riêng. Test thuộc Task 3: dòng đã ghi vẫn còn sau khi `IUnitOfWork` của nơi gọi rollback.
3. **AI API trả lỗi 500 vẫn phải có header token.** Header phải được đặt qua `OnStarting` trước khi middleware lỗi ghi body. Test thuộc Task 1.
4. **Lượt legacy bị chặn hoặc bị trừ oan.** Lượt có `TokenBudget == null` không bao giờ trả `AI_TOKEN_BUDGET_EXHAUSTED` và khi chốt luôn được trả lượt. Test thuộc Task 4 và Task 5.
5. **Hai lần bấm top-up cùng lúc trừ 2 lượt.** Lần thứ hai thấy ngân sách mới chưa hết nên trả 200 không làm gì. Test thuộc Task 4: gọi `TopUpStoryAiBudgetAsync` 2 lần liên tiếp thì chỉ có 1 lượt mới.

## Thứ tự và song song

- Đợt 1, song song: Task 1 (AI API) và Task 2 (dữ liệu Core). Hai task không đụng chung file.
- Đợt 2, song song: Task 3 (ghi token) và Task 4 (TokenQuotaService). Cả hai chỉ cần Task 2 và không đụng chung file.
- Đợt 3: Task 5 cần Task 3 (cùng sửa `OutlineService.cs`) và Task 4. Task 6 cần Task 4. Task 5 và Task 6 chạy song song được.

---

### Task 1: AI API đếm token theo request và gửi về qua header

**Việc này làm gì (nói dễ hiểu):**
Mỗi lần Backend nhờ AI API viết dàn ý hay nội dung, AI API có thể gọi mô hình ngôn ngữ nhiều lần (tự thử lại, hoặc kết quả bị loại vì không an toàn). Hiện số token chỉ được báo về khi thành công, và chỉ của lần thử cuối. Task này làm cho AI API cộng dồn token của **mọi** lần gọi trong một yêu cầu, rồi luôn gửi tổng đó về cho Backend, kể cả khi yêu cầu thất bại.

**Cần thêm / còn thiếu:**
- Đã có: `ILlmClient`, `IGrayZoneLlmClient` cùng các implementation trả `InputTokens/OutputTokens`. `AIExceptionHandlingMiddleware` ghi body lỗi.
- Cần thêm: bộ đếm `Scoped`. Các LLM client cộng vào bộ đếm ngay khi nhận phản hồi của nhà cung cấp, trước khi parse. Thêm 2 header trên mọi phản hồi `/api/ai/*`.
- Còn thiếu / ngoài phạm vi: Core đọc header (Task 3). Request bị phía gọi huỷ giữa chừng không trả được header (giới hạn đã chấp nhận ở spec mục 4.1).

**Files:**
- Create: `src/AI/StoryPlatform.AI.Application/Abstractions/LLM/ILlmTokenUsageAccumulator.cs` (interface và class `LlmTokenUsageAccumulator`)
- Modify: `src/AI/StoryPlatform.AI.Infrastructure/LLM/VertexAI/VertexAIGeminiClient.cs`, `src/AI/StoryPlatform.AI.Infrastructure/LLM/Gemini/GeminiLlmClient.cs`, `src/AI/StoryPlatform.AI.Infrastructure/LLM/VertexAI/VertexGrayZoneLlmClient.cs`, `src/AI/StoryPlatform.AI.Infrastructure/DependencyInjection.cs`, `src/AI/StoryPlatform.AI.Api/Middleware/AIExceptionHandlingMiddleware.cs`
- Test: `tests/StoryPlatform.AI.UnitTests/AIExceptionHandlingMiddlewareTests.cs`, `tests/StoryPlatform.AI.UnitTests/VertexAIGeminiFailureTests.cs`, tạo `tests/StoryPlatform.AI.UnitTests/LlmTokenUsageAccumulatorTests.cs`

**Interfaces:**
- Produces: `public interface ILlmTokenUsageAccumulator { void Add(int inputTokens, int outputTokens); int InputTokens { get; } int OutputTokens { get; } }`, đăng ký `Scoped`. Các LLM client nhận interface này qua constructor, tham số tuỳ chọn (`= null`) để test cũ dựng client không phải đổi.
- Produces (giao thức HTTP): header `X-AI-Input-Tokens`, `X-AI-Output-Tokens` trên mọi phản hồi `/api/ai/*`.

- [ ] **Step 1: Viết test fail**
  - `LlmTokenUsageAccumulatorTests.Add_SumsAcrossCalls`: `Add(100, 20)` rồi `Add(50, 5)`, khẳng định `InputTokens == 150`, `OutputTokens == 25`. Số âm được coi là 0.
  - `AIExceptionHandlingMiddlewareTests.WritesTokenHeaders_OnSuccess` và `WritesTokenHeaders_OnUnhandledError`: `next` gọi `accumulator.Add(1200, 300)`, sau đó trả 200 hoặc ném exception. Khẳng định response có `X-AI-Input-Tokens == "1200"` và `X-AI-Output-Tokens == "300"`. Trường hợp lỗi thì status là 500 như hiện nay.
  - `VertexAIGeminiFailureTests.MaxTokensFinish_StillAddsUsageToAccumulator`: phản hồi giả có `finishReason=MAX_TOKENS` kèm usage `{prompt: 800, candidates: 4096}`. Khẳng định client ném lỗi như hiện nay **và** bộ đếm có `(800, 4096)`.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.AI.UnitTests --filter "FullyQualifiedName~TokenUsage|FullyQualifiedName~WritesTokenHeaders|FullyQualifiedName~MaxTokensFinish"`. Kỳ vọng: lỗi biên dịch hoặc FAIL.
- [ ] **Step 3: Cài đặt.** Bộ đếm là class thread-safe (`Interlocked`), vì handler có thể gọi song song. Ở mỗi client: cộng token ngay khi đọc được usage metadata của nhà cung cấp, trước khi parse nội dung. Trong middleware: gọi `context.Response.OnStarting(...)` **trước** `await _next(context)` để đặt 2 header từ bộ đếm lấy qua `context.RequestServices`.
- [ ] **Step 4: Chạy lại test của Step 2, sau đó chạy toàn bộ** `dotnet test tests/StoryPlatform.AI.UnitTests` và `dotnet test tests/StoryPlatform.AI.IntegrationTests`. Kỳ vọng: PASS hết.

---

### Task 2: Dữ liệu ngân sách và cấu hình Admin

**Việc này làm gì (nói dễ hiểu):**
Tạo chỗ lưu số token đã dùng cho từng lần gọi AI của mỗi truyện. Ghi vào mỗi lượt đang giữ ngân sách mà lượt đó được dùng. Thêm 2 ô cấu hình cho Admin: ngân sách token cho mỗi lượt, và ngưỡng phần trăm để được trả lượt khi bỏ truyện.

**Cần thêm / còn thiếu:**
- Đã có: `CreditUsage`, `PlanSettings`, API Admin cập nhật PlanSettings (`PlanSettingsService`), seed `68_plan_settings.sql`.
- Cần thêm: entity và bảng `story_ai_token_usages`, cột `credit_usages.TokenBudget`, 2 cột `plan_settings`, validate khoảng giá trị, audit, map DTO, migration `AddStoryAiTokenBudget`.
- Còn thiếu / ngoài phạm vi: ghi dữ liệu vào bảng (Task 3), dùng ngân sách (Task 4), màn Admin trên Frontend (spec riêng).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Entities/StoryAiTokenUsage.cs`, `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/StoryAiTokenUsageConfiguration.cs`, migration `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddStoryAiTokenBudget.cs` và `.Designer.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/CreditUsage.cs`, `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`, `ApplicationDbContext` (DbSet), `ApplicationDbContextModelSnapshot.cs` (EF tự sinh), `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`, `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`, `Database/Seed/68_plan_settings.sql`
- Test: `tests/StoryPlatform.IntegrationTests/Api/PlanBenefitsApiTests.cs`

**Interfaces:**
- Produces: `StoryAiTokenUsage { int StoryId; int? GenerationJobId; int? CreditUsageId; string Endpoint (max 100); int HttpStatus; int InputTokens; int OutputTokens; }` kế thừa `BaseEntity`. Bảng `story_ai_token_usages`. FK `StoryId` dùng `Cascade` theo convention của các bảng con của `stories`. FK `GenerationJobId` và `CreditUsageId` dùng `SetNull`. Index `(CreditUsageId)` và `(StoryId, CreatedAt)`.
- Produces: `CreditUsage.TokenBudget : int?`. `PlanSettings.AiTokenBudgetPerCredit : int = 250000`. `PlanSettings.AiCreditRefundMaxUsedPercent : int = 30`. Hai trường cùng tên trong `PlanSettingsDto` và trong request cập nhật.

- [ ] **Step 1: Viết test fail** trong `PlanBenefitsApiTests`:
  - `UpdatePlanSettings_PersistsAiTokenBudgetFields`: Admin PUT với `aiTokenBudgetPerCredit = 300000`, `aiCreditRefundMaxUsedPercent = 25`, sau đó GET trả đúng 2 giá trị này.
  - `UpdatePlanSettings_RejectsOutOfRangeAiTokenBudgetFields`: `aiTokenBudgetPerCredit = 9999`, `5000001` và `aiCreditRefundMaxUsedPercent = -1`, `101` đều trả 400.
  - `GetPlanSettings_DefaultsAiTokenBudgetFields`: DB mới trả `250000` và `30`.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~PlanBenefitsApiTests"`.
- [ ] **Step 3: Cài đặt** entity, configuration, DTO, validate và audit theo cách `OutlineRegenerationLimit` đang làm trong `PlanSettingsService`. Tạo migration bằng `dotnet ef migrations add AddStoryAiTokenBudget` (project Infrastructure, startup project Api). Kiểm tra migration chỉ gồm: bảng mới, cột `TokenBudget`, 2 cột `plan_settings` có default `250000` và `30`. Có thay đổi khác thì dừng và báo. Thêm 2 cột vào seed `68_plan_settings.sql`.
- [ ] **Step 4: Chạy lại.** Lệnh: `dotnet build`, `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~PlanBenefitsApiTests|FullyQualifiedName~Postgres"` (test Postgres tự bỏ qua nếu không có DB). Kỳ vọng: PASS.

---

### Task 3: Core ghi token theo truyện

**Việc này làm gì (nói dễ hiểu):**
Mỗi khi Backend nhận phản hồi từ AI API, nó đọc số token trong header và lưu lại: thuộc truyện nào, job nào, đang tính vào lượt nào. Để biết "truyện nào", các worker xử lý dàn ý và nội dung sẽ mở một ngữ cảnh ghi rõ truyện và job đang chạy.

**Cần thêm / còn thiếu:**
- Đã có: HttpClient `IAIStoryGenerationClient` và `IModelModerationProvider` (đã gắn `AiServiceIdTokenHandler`). Hai worker `OutlineService.ProcessNextAsync` và `ContentGenerationService.ProcessNextAsync`.
- Cần thêm: `AiUsageContext`, `IStoryAiTokenRecorder` cùng implementation ghi trong scope riêng, `AiTokenUsageHandler`. Mở ngữ cảnh ở các worker Luồng 2.
- Còn thiếu / ngoài phạm vi: dùng tổng token (Task 4). Các client AI khác không ghi.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Abstractions/AI/AiUsageContext.cs`, `src/Core/StoryPlatform.Application/Abstractions/AI/IStoryAiTokenRecorder.cs`, `src/Core/StoryPlatform.Infrastructure/AI/AiTokenUsageHandler.cs`, `src/Core/StoryPlatform.Infrastructure/AI/StoryAiTokenRecorder.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs` (dòng 115-116: thêm `.AddHttpMessageHandler<AiTokenUsageHandler>()`, đăng ký handler `Transient`, recorder `Singleton` dùng `IServiceScopeFactory`), `src/Core/StoryPlatform.Application/Features/Outline/Services/OutlineService.cs` (`ProcessNextAsync`), `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.cs` (`ProcessNextAsync`), cùng mọi processor Luồng 2 khác gọi 2 client trên theo job có `StoryId`. Trước khi sửa, chạy `grep -rn "IAIStoryGenerationClient\|IModelModerationProvider" src/Core/StoryPlatform.Application` và ghi danh sách vào báo cáo.
- Test: tạo `tests/StoryPlatform.IntegrationTests/AiTokenUsageHandlerTests.cs`, tạo `tests/StoryPlatform.UnitTests/Features/TokenQuota/StoryAiTokenRecorderTests.cs`

**Interfaces:**
- Consumes: entity `StoryAiTokenUsage` (Task 2), header của Task 1.
- Produces:
  - `public static class AiUsageContext { public static IDisposable Begin(int storyId, int? generationJobId); public static (int StoryId, int? GenerationJobId)? Current { get; } }`, dùng `AsyncLocal`. Gọi `Begin` lồng nhau thì `Dispose` khôi phục giá trị cũ.
  - `public interface IStoryAiTokenRecorder { Task RecordAsync(int storyId, int? generationJobId, string endpoint, int httpStatus, int inputTokens, int outputTokens, CancellationToken cancellationToken = default); }`. Implementation tìm `CreditUsageId` theo spec mục 4.2, rồi ghi và `SaveChanges` trong scope mới.

- [ ] **Step 1: Viết test fail**
  - `AiTokenUsageHandlerTests.RecordsUsage_WhenContextAndHeadersPresent`: inner handler giả trả 200 kèm header `1500/400`, trong `AiUsageContext.Begin(7, 70)`. Khẳng định recorder giả nhận `(7, 70, "api/ai/outline", 200, 1500, 400)`.
  - `RecordsUsage_OnErrorStatus`: trả 500 kèm header thì vẫn ghi, `httpStatus = 500`.
  - `SkipsRecording_WithoutContext`, `SkipsRecording_WhenHeadersMissingOrInvalid` (giá trị `"abc"`), `SkipsRecording_WhenTotalIsZero`.
  - `RecorderFailure_DoesNotThrow`: recorder ném lỗi thì handler vẫn trả response gốc.
  - `StoryAiTokenRecorderTests.AttachesLatestHeldCreditUsage`: truyện có 1 lượt đã trả và 1 lượt đang giữ. Dòng ghi phải có `CreditUsageId` bằng lượt đang giữ. Không có lượt đang giữ thì `null`.
  - `StoryAiTokenRecorderTests.PersistsEvenWhenCallerTransactionRollsBack`: mở transaction trên `IUnitOfWork` của nơi gọi, gọi `RecordAsync`, rồi rollback. Dòng vẫn còn trong DB.
  - Trong test hiện có của `OutlineService` / `ContentGenerationService` (client AI giả): thêm `ProcessNext_OpensAiUsageContextForJob`. Client giả đọc `AiUsageContext.Current` và khẳng định bằng `(job.StoryId, job.Id)`.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AiTokenUsageHandlerTests"` và `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryAiTokenRecorderTests|FullyQualifiedName~OpensAiUsageContext"`.
- [ ] **Step 3: Cài đặt** theo Interfaces. `endpoint` lấy từ `request.RequestUri.AbsolutePath`, bỏ dấu `/` đầu, cắt còn tối đa 100 ký tự. Lỗi ghi chỉ log `LogWarning` kèm mã cố định `AI_TOKEN_RECORD_FAILED`, `storyId`, `jobId`.
- [ ] **Step 4: Chạy lại test của Step 2, sau đó chạy** `dotnet build` và `dotnet test tests/StoryPlatform.UnitTests`. Kỳ vọng: PASS, không có test cũ hỏng.

---

### Task 4: TokenQuotaService — ngân sách, chốt lượt, mua thêm

**Việc này làm gì (nói dễ hiểu):**
Đây là phần "luật chơi". Khi giữ lượt, hệ thống ghi ngân sách của lượt đó. Khi người dùng bấm thử lại, hệ thống xem đã dùng hết ngân sách chưa. Khi truyện bị bỏ, hệ thống tính phần trăm đã dùng để quyết định trả hay trừ lượt. Người dùng có thể dùng thêm 1 lượt để có ngân sách mới.

**Cần thêm / còn thiếu:**
- Đã có: `HoldOneCreditAsync`, `HoldStoryCreditForRetryAsync`, `ReleaseStoryCreditAsync`, `ReleaseStaleHoldsAsync`, khoá theo tài khoản và truyện, chọn lô (cả lô sự kiện).
- Cần thêm: snapshot `TokenBudget`, tính token đã dùng, kiểm tra ngân sách khi thử lại, `SettleStoryCreditAsync`, sweep bỏ dở chuyển sang chốt lượt, `GetStoryAiBudgetAsync`, `TopUpStoryAiBudgetAsync`.
- Còn thiếu / ngoài phạm vi: thay các chỗ gọi trả lượt bằng chốt lượt ở finalizer, Reject và Trash (Task 5). Controller (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs`, `src/Core/StoryPlatform.Application/Features/TokenQuota/Interfaces/ITokenQuotaService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/TokenQuota/DTOs/StoryAiBudgetDto.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceTests.cs`

**Interfaces:**
- Consumes: `StoryAiTokenUsage`, `CreditUsage.TokenBudget`, `PlanSettings.*` (Task 2).
- Produces:
  - `public static Task<long> GetUsedTokensAsync(IUnitOfWork unitOfWork, int creditUsageId, CancellationToken ct)`
  - `public sealed record StoryCreditSettlement(int Refunded, int Consumed);`
  - `public static Task<StoryCreditSettlement> SettleStoryCreditAsync(IUnitOfWork unitOfWork, int storyId, int refundMaxUsedPercent, CancellationToken ct)`: nơi gọi đang mở transaction, giống `ReleaseStoryCreditAsync`. Lượt legacy thì trả lượt.
  - `public static Task<int> RefundMaxUsedPercentAsync(IServiceProvider? services, CancellationToken ct)`: lấy từ `IPlanSettingsProvider` nếu có, nếu không thì dùng `new PlanSettings()`. Dùng cho các finalizer chỉ có scope.
  - `Task<StoryAiBudgetDto> GetStoryAiBudgetAsync(int storyId, CancellationToken ct = default)` và `Task<StoryAiBudgetDto> TopUpStoryAiBudgetAsync(int storyId, CancellationToken ct = default)` trên `ITokenQuotaService`. Kiểm quyền **không** nằm ở đây mà ở Task 6.
  - `StoryAiBudgetDto { bool HasBudget; int BudgetTokens; long UsedTokens; int UsedPercent; bool Exhausted; bool RefundOnAbandon; }`

- [ ] **Step 1: Viết test fail** trong `TokenQuotaServiceTests` (dùng `_store` và các helper đang có; ghi token bằng cách thêm thẳng dòng `StoryAiTokenUsage`):
  - `Hold_SnapshotsTokenBudgetFromPlanSettings`: settings có `AiTokenBudgetPerCredit = 300000` thì lượt giữ có `TokenBudget == 300000`.
  - `HoldForRetry_BudgetLeft_ReturnsFalse`; `HoldForRetry_BudgetExhausted_Throws409`: dùng `250000/250000`, khẳng định `ErrorCode == "AI_TOKEN_BUDGET_EXHAUSTED"`. `HoldForRetry_LegacyHold_NeverChecksBudget`: `TokenBudget = null`, dùng `999999`, trả `false`.
  - `Settle_BelowThreshold_Refunds`: budget `100000`, đã dùng `29999`, ngưỡng `30`. Lượt có `RefundedAt`, lô được cộng lại 1. `Settle_AtThreshold_Consumes`: đã dùng `30000`, lượt có `ConsumedAt`, lô không đổi. `Settle_Legacy_Refunds`. `Settle_PercentZero_Consumes` (đã dùng 0). `Settle_PercentHundred_RefundsUntilExhausted` (đã dùng `99999` thì trả).
  - `Sweep_AbandonedHoldOverThreshold_IsConsumedWithoutReleaseNotification`: không gọi `StoryCreditReleased`, có audit `StoryCreditHoldSettled` với `reason = "abandoned"`, `refunded = false`. Test sweep cũ (0 token) vẫn PASS, không đổi.
  - `TopUp_Exhausted_ConsumesOldAndHoldsNewWithFreshBudget`: sau đó token mới ghi qua recorder gắn vào lượt mới. `TopUp_NotExhausted_IsNoOp`. `TopUp_Twice_HoldsOnlyOneNewCredit`. `TopUp_NoBudgetedHold_Throws409NotApplicable`. `TopUp_OutOfCredits_Throws409AndKeepsOldHold`. `TopUp_WithPendingOrProcessingJob_Throws409InProgress`. `TopUp_EventStory_UsesEventLotPath`: theo test `EventCreditTests` đang có.
  - `GetBudget_ReportsUsedPercentCappedAt100AndRefundOnAbandon`.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuotaServiceTests|FullyQualifiedName~EventCreditTests"`.
- [ ] **Step 3: Cài đặt.**
  - `HoldOneCreditAsync` đọc settings qua `SettingsAsync` và ghi `TokenBudget`.
  - `HoldStoryCreditForRetryAsync` giữ nguyên các nhánh cũ. Riêng nhánh `alreadyCharged`: nếu có lượt **đang giữ** (`ConsumedAt == null`) có `TokenBudget` và đã dùng ≥ ngân sách thì ném lỗi.
  - `ReleaseStaleHoldsAsync` gọi `SettleStoryCreditAsync`. Chỉ gửi thông báo khi `Refunded > 0`. Audit đổi thành `StoryCreditHoldSettled` kèm `refunded`. Nếu đổi tên audit làm hỏng test sweep cũ, thì giữ tên cũ `StoryCreditHoldReleased` cho nhánh được trả lượt và chỉ dùng tên mới cho nhánh bị trừ. Không sửa kỳ vọng của test cũ.
  - `TopUpStoryAiBudgetAsync` chạy trong 1 transaction: khoá giống `HoldStoryCreditForRetryAsync`, kiểm tra theo thứ tự ở spec mục 4.5 cộng thêm điều kiện job đang chạy, đặt `ConsumedAt` cho lượt cũ, rồi giữ lượt mới bằng đúng tham số chọn lô của `HoldStoryCreditForRetryAsync` (Creator gọi `EnsureCreatorMonthlyGrantedAsync`, Parent dùng `StoryGenerationEventAsync` với `fallbackWhenEventClosed: true`). Ghi audit `StoryAiBudgetToppedUp`.
- [ ] **Step 4: Chạy lại** test của Step 2, sau đó `dotnet test tests/StoryPlatform.UnitTests`. Kỳ vọng: PASS, test cũ không đổi.

---

### Task 5: Áp vòng đời mới vào luồng dàn ý và nội dung

**Việc này làm gì (nói dễ hiểu):**
Đổi hành vi ở những chỗ hiện đang "trả lượt ngay". Khi AI lỗi, hệ thống giữ lượt để các lần thử lại dùng chung một ngân sách. Khi người dùng từ chối dàn ý hoặc xoá bản nháp, hệ thống chốt lượt theo phần trăm token đã dùng. Khi dàn ý bị chặn vì nội dung không phù hợp với trẻ, không cho thử lại với yêu cầu cũ.

**Cần thêm / còn thiếu:**
- Đã có: 2 finalizer đang trả lượt, `RejectAsync` đang trả lượt, `CreatorStoryTrashService` đang trả lượt. `RetryInitialAsync` và `RegenerateOutlineAsync` chưa xét hard block.
- Cần thêm: finalizer giữ lượt khi lượt có ngân sách. Chốt lượt khi dàn ý ban đầu bị `MODERATION_HARD_BLOCK`, khi `RejectAsync`, khi xoá nháp chưa gửi. Thêm `409 OUTLINE_INPUT_CHANGE_REQUIRED`.
- Còn thiếu / ngoài phạm vi: `GrayZoneWorkflowService`, `AIStoryInputService` và các luồng media hay viết tay giữ nguyên (spec mục 4.3).

**Files:**
- Modify: `src/Core/StoryPlatform.Infrastructure/BackgroundServices/OutlineJobFailureFinalizer.cs` (dòng 92-93), `src/Core/StoryPlatform.Infrastructure/BackgroundServices/ContentGenerationJobFailureFinalizer.cs` (dòng 88), `src/Core/StoryPlatform.Application/Features/Outline/Services/OutlineService.cs` (`RetryInitialAsync`, `RegenerateOutlineAsync`, `RejectAsync` dòng ~349), `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs` (dòng 139-149)
- Test: `tests/StoryPlatform.UnitTests/OutlineServiceTests.cs`, `tests/StoryPlatform.UnitTests/Features/Outline/OutlineServiceBranchTests*.cs`, test của 2 finalizer (Codex tìm bằng grep tên class), test của `CreatorStoryTrashService`

**Interfaces:**
- Consumes: `SettleStoryCreditAsync`, `RefundMaxUsedPercentAsync`, `ReleaseStoryCreditAsync` (Task 4).
- Produces: quy tắc finalizer. Nếu truyện có lượt đang giữ với `TokenBudget != null` thì **không** gọi release. Riêng `OutlineJobFailureFinalizer` có `Operation == GenerateOutline` và `errorCode == "MODERATION_HARD_BLOCK"` thì gọi `SettleStoryCreditAsync`. Nếu mọi lượt đang giữ đều legacy thì giữ lời gọi cũ.

- [ ] **Step 1: Viết test fail**
  - `OutlineFailure_BudgetedHold_KeepsHold`; `OutlineFailure_LegacyHold_StillReleases`; `OutlineFailure_HardBlock_SettlesHold` (0 token thì được trả lượt; đã dùng ≥ 30% thì bị trừ).
  - `ContentFailure_BudgetedHold_KeepsHold`; `ContentFailure_LegacyHold_StillReleases`.
  - `RetryInitial_AfterHardBlock_Throws409InputChangeRequired`; `RetryInitial_AfterGrayZoneUnresolved_IsAllowed`; `Regenerate_AfterHardBlockedRegeneration_Throws409InputChangeRequired`; `Regenerate_AfterTechnicalFailure_IsAllowed`.
  - `Reject_BelowThreshold_Refunds`; `Reject_AtOrAboveThreshold_Consumes`.
  - `TrashUnsentDraft_OverThreshold_Consumes`; `TrashUnsentDraft_BelowThreshold_Refunds`.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Outline|FullyQualifiedName~FailureFinalizer|FullyQualifiedName~Trash"`.
- [ ] **Step 3: Cài đặt** theo Interfaces và spec mục 4.3, 4.4, 4.6. "Job dàn ý gần nhất" là job có `Operation` thuộc `{GenerateOutline, RegenerateOutline}` của truyện, sắp theo `Id` giảm dần. Đặt điều kiện hard block **trước** `StoryRegenerationLimits.EnsureAvailable` và trước khi giữ lượt.
- [ ] **Step 4: Chạy toàn bộ** `dotnet test tests/StoryPlatform.UnitTests`. Kỳ vọng: PASS. Mỗi test cũ đổi kỳ vọng phải thuộc 2 nhóm ở spec mục 8 và được liệt kê kèm lý do trong báo cáo. Test cũ khác hỏng thì dừng và báo.

---

### Task 6: API xem và mua thêm ngân sách

**Việc này làm gì (nói dễ hiểu):**
Mở 2 API cho ứng dụng. Một API để xem truyện đã dùng bao nhiêu phần trăm ngân sách, và nếu bỏ bây giờ thì có được trả lượt không. API còn lại để "dùng thêm 1 lượt" khi đã hết ngân sách. Chỉ chủ truyện mới gọi được.

**Cần thêm / còn thiếu:**
- Đã có: `GetStoryAiBudgetAsync`, `TopUpStoryAiBudgetAsync` (Task 4). Cách kiểm quyền truyện của luồng dàn ý (`GenerationStoryAccess`, `CreatorPublicationGuard`).
- Cần thêm: `StoryAiBudgetController` với `GET` và `POST top-up`, kiểm quyền, test API.
- Còn thiếu / ngoài phạm vi: giao diện (spec mục 9), file hướng dẫn test API HTML (Claude viết sau).

**Files:**
- Create: `src/Core/StoryPlatform.Api/Controllers/StoryAiBudgetController.cs`, `tests/StoryPlatform.IntegrationTests/Api/StoryAiBudgetApiTests.cs`
- Modify: nếu cần một service mỏng để kiểm quyền rồi gọi `ITokenQuotaService`, đặt cạnh `TokenQuotaService` (ví dụ `TokenQuotaService.StoryBudget.cs`, dạng partial). Không tạo layer mới.

**Interfaces:**
- Consumes: `ITokenQuotaService.GetStoryAiBudgetAsync / TopUpStoryAiBudgetAsync`, `StoryAiBudgetDto`.
- Produces: `GET api/v1/stories/{storyId:int}/ai-budget` → `ApiResponse<StoryAiBudgetDto>`. `POST api/v1/stories/{storyId:int}/ai-budget/top-up` → `ApiResponse<StoryAiBudgetDto>`. Cả hai có `[Authorize]`, theo cách viết của `OutlineController`.

- [ ] **Step 1: Viết test fail** trong `StoryAiBudgetApiTests` (dùng `ApiFactory` và tài khoản seed của test hiện có):
  - `Get_OwnerParent_ReturnsBudget`; `Get_CreatorAuthor_ReturnsBudget`; `Get_OtherParent_ReturnsForbiddenOrNotFound` (theo đúng convention mà `OutlineController` trả cho truyện của người khác); `Get_NoToken_Returns401`; `Get_ChildToken_IsRejected`.
  - `TopUp_Exhausted_Returns200WithFreshBudget`; `TopUp_NotApplicable_Returns409WithCode`.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StoryAiBudgetApiTests"`.
- [ ] **Step 3: Cài đặt** controller. Kiểm quyền giống `OutlineService.LoadAuthorizedStoryAsync`. Với truyện của Creator, gọi `CreatorPublicationGuard.EnsureActiveAndUnlocked` trước khi top-up.
- [ ] **Step 4: Chạy toàn bộ.** Lệnh: `dotnet build`, `dotnet test tests/StoryPlatform.UnitTests`, `dotnet test tests/StoryPlatform.AI.UnitTests`, `dotnet test tests/StoryPlatform.IntegrationTests`. Kỳ vọng: PASS hết.

---

## Ghi chú triển khai đợt 1 (2026-12-14)

Codex hết hạn mức. Người dùng cho phép Claude tự code Task 1 và Task 2. Các điểm khác với bản plan ban đầu:

- **Task 1, bộ đếm token:** dùng lớp tĩnh `LlmTokenUsage` (`BeginRequest()`, `Add(int, int)`, `Current`) cùng `LlmTokenUsageCounter` dựa trên `AsyncLocal`, đặt trong file `src/AI/StoryPlatform.AI.Application/Abstractions/LLM/LlmTokenUsage.cs`, thay cho interface `ILlmTokenUsageAccumulator` đăng ký `Scoped`. Lý do: `VertexAIGeminiClient` và `IGrayZoneLlmClient` là singleton nên không nhận được service `Scoped`.
  - Không phải sửa `DependencyInjection.cs` và `VertexGrayZoneLlmClient.cs`: client vùng xám gọi qua `VertexAIGeminiClient` nên đã được đếm.
- **Task 1, cách tính output:** output tính cả token suy nghĩ (`thoughtsTokenCount`), vì nhà cung cấp tính tiền token suy nghĩ như output.
- **Task 1, phạm vi header:** chỉ gửi 2 header cho path bắt đầu bằng `/api/ai`. Tên header là các hằng `AIExceptionHandlingMiddleware.InputTokensHeader` và `OutputTokensHeader`.
- **Task 2, request cập nhật:** `AiTokenBudgetPerCredit` và `AiCreditRefundMaxUsedPercent` trong `UpdatePlanSettingsRequestDto` là `int?`. Bỏ trống thì giữ giá trị hiện tại, theo cách các trường mới khác đang làm.
- **Task 2, ràng buộc DB:** thêm check constraint `CK_plan_settings_ai_token_budget`.
- **Task 2, file ngoài plan:** thêm `Database/Seed/102_story_ai_token_usages.sql`, vì `SeedDataAlignmentTests` bắt mọi bảng phải có file seed.
- **Task 2, FK tới truyện:** FK `StoryId` của bảng mới là `Cascade`, khác các bảng con khác của `stories` vốn dùng `Restrict`. Lý do: sổ token không được chặn việc xoá hẳn truyện.

## Ghi chú triển khai đợt 2 (2026-12-14)

Người dùng cho phép Claude tự code Task 3 và Task 4. Các điểm khác với plan, hoặc plan chưa chốt:

- **Task 3, nơi mở ngữ cảnh:** chỉ mở ở `OutlineService.ProcessNextAsync` (bao `GenerateAndPersistAsync`) và `ContentGenerationService.ProcessNextAsync` (bao cả `switch`). Đã rà các nơi khác gọi `IAIStoryGenerationClient` / `IModelModerationProvider`:
  - Đã nằm trong ngữ cảnh worker: `LearningBatchProcessor`/`LearningBatchRunner` (`Parallel.ForEachAsync` mang theo `AsyncLocal`), `ListeningInteractionGenerator`, `GrayZoneEvaluator` (gọi từ worker dàn ý).
  - Ngoài phạm vi, vì không thuộc vòng giữ lượt của Luồng 2 hoặc lượt đã trừ lúc vào `ContentReview`: `StoryReviewService`, `LearningArtifactService`, `ExistingStoryService`, `ParentStoryPackageProcessor`, `CreatorManualLearningService`, `ModerationRubricService`. Các nơi này không mở ngữ cảnh nên không ghi token.
- **Task 3, test rollback:** `StoryAiTokenRecorderTests.PersistsInOwnScope_EvenWhenCallerTransactionRollsBack` kiểm bằng hai unit of work trong bộ nhớ: recorder ghi vào unit of work của scope mới, không phải của nơi gọi. Không dựng được transaction thật trên SQLite, vì `BEGIN IMMEDIATE` khoá ghi từ kết nối thứ hai. Trên PostgreSQL, scope mới dùng `DbContext` và kết nối riêng nên commit độc lập.
- **Task 3, xử lý lỗi:** recorder tự bắt lỗi và log `AI_TOKEN_RECORD_FAILED`. Handler cũng bắt lỗi thêm một lớp.
- **Task 4, truyện viết tay:** lượt giữ cho truyện `Source = Manual` (qua `HoldStoryCreditOnceAsync`) có `TokenBudget = null`. Truyện này không gọi LLM theo luồng tạo truyện AI nên giữ hành vi cũ.
- **Task 4, vị trí code:** code mới đặt trong file partial `TokenQuotaService.AiBudget.cs`. `StoryCreditSettlement` nằm cùng file với `StoryAiBudgetDto` (namespace `...TokenQuota.DTOs`).
- **Task 4, tách hàm trả lượt:** `ReleaseStoryCreditAsync` tách phần trả lượt thành `RefundUsagesAsync` để `SettleStoryCreditAsync` dùng lại. Hành vi cũ không đổi: không có lượt đang giữ thì không lưu.
- **Task 4, audit khi dọn lượt bỏ dở:** lượt được trả giữ tên audit cũ `StoryCreditHoldReleased` và vẫn gửi thông báo. Lượt bị trừ ghi `StoryCreditHoldSettled` (`refunded = false`) và không gửi thông báo.
- **Task 4, thứ tự top-up:** giữ lượt mới trước, rồi mới trừ lượt cũ. Hết lượt thì 409 trước khi đổi gì.
- **Task 4, job đang chạy:** điều kiện "job đang chạy" của top-up xét các thao tác `GenerateOutline`, `RegenerateOutline`, `GenerateContent`, `GenerateVocabulary`, `GenerateQuiz`, `GenerateListeningInteraction`.

## Ghi chú triển khai đợt 3 (2026-12-14)

Claude code thay Codex (người dùng cho phép: "Claude code đợt 3"). Lệch so với plan:

- **Finalizer:** thêm helper `TokenQuotaService.HasBudgetedHoldAsync`. Chỉ `GenerateOutline` bị `MODERATION_HARD_BLOCK` mới chốt lượt ngay. `RegenerateOutline` bị hard block vẫn giữ lượt, vì dàn ý cũ vẫn dùng được và người dùng phải sửa yêu cầu (khoá ở `RegenerateAsync`).
- **Chặn thử lại sau hard block:** `EnsureLatestOutlineNotHardBlockedAsync` xét job dàn ý mới nhất (Generate hoặc Regenerate, Id giảm dần), bất kể trạng thái của nó. Hard block cũ, sau đó có job khác (thành công hoặc huỷ), thì không chặn.
- **Thùng rác:** thêm `ITokenQuotaService.SettleStoryCreditAsync(storyId)`, đọc phần trăm từ `SettingsAsync`. Nhánh fallback tĩnh (không có service) dùng mặc định `new PlanSettings()`.
- **API:** quyền nằm trong `TokenQuotaService.AiBudget.cs` (`GetStoryAiBudgetForUserAsync`, `TopUpStoryAiBudgetForUserAsync`), cùng luật với `OutlineService.LoadAuthorizedStoryAsync`. Không tạo file partial `StoryBudget.cs` riêng.
- **Sửa lỗi đợt 2 phát hiện qua test HTTP:** truy vấn job bận trong top-up dùng `BudgetedOperations.Contains(...)` trên mảng enum. EF/SQLite không dịch được câu này, nên trả 500. Đã thay bằng các điều kiện `==` viết tường minh và bỏ mảng.
- **Snapshot quyền:** `endpoint-authorization.snapshot.json` được cập nhật bằng `UPDATE_AUTHZ_SNAPSHOT=1`. Diff chỉ thêm 2 endpoint mới, theo cùng mẫu với `OutlineController`.
- **Test cũ:** không có test cũ nào phải đổi kỳ vọng. Các test cũ đều seed lượt legacy (`TokenBudget = null`), nên vẫn được trả lượt.

## Sau khi Codex làm xong (Claude)

- Review diff từng Task so với spec, đặc biệt kiểm tra không có nhánh nào làm guardrail hay bước người duyệt bị bỏ qua.
- Tự chạy 4 lệnh test ở Task 6, Step 4.
- Viết tài liệu theo spec mục 12: Luồng 2 mục 2d, và hướng dẫn test API dựng từ `docs/api/_template-api-test-guide.html`.
