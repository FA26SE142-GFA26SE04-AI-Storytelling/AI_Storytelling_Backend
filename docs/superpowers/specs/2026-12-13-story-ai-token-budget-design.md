# Ngân sách token cho mỗi lượt tạo truyện AI

> **Cập nhật 2026-12-15:** quyết định Q3 (trả lượt khi dùng dưới 30% ngân sách) đã được thay bằng quy tắc theo nguồn lỗi. Xem `2026-12-15-credit-settlement-by-failure-source-design.md`.

Ngày: 2026-12-13. Trạng thái: chờ duyệt. Các quyết định nghiệp vụ ở mục 3 đã được người dùng chốt trong cuộc trao đổi ngày 2026-12-13.

## 1. Lý do

Nền tảng bán gói theo **lượt**: mỗi truyện AI tốn 1 lượt. Lượt đi theo vòng **giữ → trừ → trả** (`TokenQuotaService`):
- Gửi yêu cầu: giữ 1 lượt (`HoldStoryCreditOnceAsync`).
- AI sinh xong nội dung (truyện vào `ContentReview`): trừ chính thức (`ConsumeStoryCreditAsync`).
- Lỗi, bị chặn, từ chối dàn ý hoặc bỏ dở: trả lượt (`ReleaseStoryCreditAsync`).

Mọi token AI tiêu trước mốc "sinh xong nội dung" mà cuối cùng không tới được mốc đó đều do nền tảng chịu. Phân tích code cho thấy 5 lỗ hổng:

| # | Lỗ hổng | Chỗ trong code |
|---|---|---|
| L1 | Từ chối dàn ý hoặc bỏ dở thì được trả **toàn bộ** lượt. Một lượt dùng thử có thể đổi lấy vô số dàn ý bằng cách tạo truyện mới liên tục. | `OutlineService.RejectAsync` (dòng ~349), `TokenQuotaService.ReleaseStaleHoldsAsync` |
| L2 | Lỗi xong thì trả lượt, bấm "Thử lại" thì giữ lại lượt mới. Vòng này lặp vô hạn, chỉ cần tài khoản còn ≥ 1 lượt. | `OutlineJobFailureFinalizer` (dòng 92-93), `ContentGenerationJobFailureFinalizer` (dòng 88), `HoldStoryCreditForRetryAsync` |
| L3 | Đầu ra bị kiểm duyệt chặn (`MODERATION_HARD_BLOCK`) được xử lý như lỗi kỹ thuật. Thử lại dùng **đúng đầu vào cũ** (`AcceptedInputJson`) nên gần như chắc bị chặn lại. | `OutlineService.GenerateAndPersistAsync` (dòng ~509) |
| L4 | Sinh lại dàn ý bị lỗi không tính vào giới hạn sinh lại. | `StoryRegenerationLimits.GetUsageAsync` (bỏ qua job `Failed`) |
| L5 | Không giới hạn tần suất theo tài khoản. `AdmitStoryAsync` chỉ giới hạn số truyện chạy cùng lúc. | `AccountAiActivityService` |

Chi phí một lần bấm "Thử lại" dàn ý: AI API tự thử tối đa 3 lần (`GenerateOutlineHandler`, dòng 48). Nếu kiểm duyệt báo vùng xám, Backend sinh lại thêm 1 lần (`OutlineService`, dòng 501-525). Tổng cộng tới khoảng **6 lần gọi LLM sinh nội dung cộng 2 lần gọi LLM kiểm duyệt**.

Khi đếm theo **số lần bấm**, hệ thống không phân biệt được hai loại lỗi:
- **Lỗi rẻ:** nhà cung cấp AI sập, trả 5xx hoặc timeout trước khi trả kết quả. Lỗi này gần như không phát sinh token.
- **Lỗi đắt:** LLM đã trả kết quả nhưng bị kiểm duyệt hoặc kiểm tra chất lượng loại. Lỗi này tốn token thật.

Vì vậy chọn đếm theo **token thực tế đã dùng**.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Mỗi lượt có một **ngân sách token** người dùng không nhìn thấy. Mọi lần gọi LLM cho truyện đó, **kể cả lần lỗi**, đều trừ vào ngân sách.
- Hết ngân sách thì chặn thử lại miễn phí. Người dùng có thể chủ động dùng thêm 1 lượt để có ngân sách mới.
- Từ chối dàn ý, bỏ dở hoặc xoá truyện: chỉ trả lượt khi truyện đã dùng ít token.
- Dàn ý bị `MODERATION_HARD_BLOCK` thì không cho thử lại với đầu vào cũ.
- Ghi lại số token của từng lần gọi AI theo truyện, để thống kê và chỉnh cỡ ngân sách sau này.

**Không làm**
- Không đổi cách bán gói: người dùng vẫn thấy "1 truyện = 1 lượt". Không đổi `CreditLot`, giá gói hay thanh toán.
- Không tính token media (ảnh, TTS). Media đã có giới hạn sinh lại riêng và chạy sau khi đã trừ lượt.
- Không áp ngân sách cho các lần gọi AI **sau khi lượt đã được trừ**, ví dụ sinh lại từ vựng, quiz hay tương tác nghe ở màn duyệt (`ReviewController .../ai/regenerate`).
- Không áp cho các luồng AI khác ngoài luồng tạo truyện AI (Luồng 2): `CreatorAssistanceAiClient`, `OutlineExpansionAiClient`, `GeminiDirectClient`, truyện viết tay của Creator và gói truyện của phụ huynh viết tay.
- Không làm trần theo tài khoản mỗi ngày (L5) và circuit breaker. Đây là việc để sau (mục 11).
- Không đổi trường hợp moderator chặn ở vùng xám (`GrayZoneWorkflowService`, dòng 279): vẫn trả toàn bộ lượt, vì đây là quyết định của nền tảng chứ không phải của người dùng.
- Không làm giao diện Frontend và Mobile. Mục 9 liệt kê việc giao diện cần làm, sẽ có spec riêng.

**Phản mục tiêu**
- Trừ lượt của người dùng khi lỗi do hệ thống mà chưa tốn token đáng kể.
- Làm sai lượt của các truyện đang giữ lượt từ trước khi triển khai (gọi là truyện "legacy").
- Chặn hoặc làm chậm guardrail an toàn trẻ em. Ngân sách chỉ quyết định **ai trả tiền** và **có được thử tiếp hay không**. Ngân sách không bao giờ được dùng để bỏ qua kiểm duyệt, rút ngắn kiểm duyệt, hay cho nội dung đi tiếp khi chưa có người duyệt.

## 3. Quyết định nghiệp vụ đã chốt

| # | Quyết định |
|---|---|
| Q1 | Ngân sách token gắn với từng lượt đang giữ. Mọi lần gọi LLM cho truyện (thành công hay lỗi) đều cộng vào. |
| Q1a | Hết ngân sách mà chưa sinh xong nội dung: chặn thử lại. Người dùng chọn **dùng thêm 1 lượt**: lượt cũ bị trừ hẳn, lượt mới có ngân sách mới. Hoặc người dùng bỏ truyện. |
| Q1b | Cỡ ngân sách là **một con số Admin cấu hình** trong `PlanSettings`. |
| Q2 | `MODERATION_HARD_BLOCK` ở dàn ý: không cho thử lại hay sinh lại với đầu vào cũ, người dùng phải sửa đầu vào. Vùng xám chưa giải quyết được (`OUTLINE_GRAY_ZONE_UNRESOLVED`) vẫn cho thử lại, ngân sách sẽ tự chặn khi tốn quá nhiều. |
| Q3 | Từ chối dàn ý, bỏ dở hoặc xoá truyện: **chỉ trả lượt khi token đã dùng dưới X% ngân sách** (X do Admin cấu hình). Nếu dùng từ X% trở lên thì lượt bị trừ. |
| Q4 | Chưa làm trần theo tài khoản mỗi ngày. |
| Q5 | Áp dụng cho cả Phụ huynh và Creator. |
| Q6 | Token được tính: LLM sinh văn bản (dàn ý, sinh lại dàn ý, nội dung và các vòng sửa, từ vựng, quiz, tương tác nghe, đánh giá an toàn nội dung) và LLM kiểm duyệt vùng xám. **Không** tính media. |

Hệ quả cần biết: một truyện bị lỗi đắt nhiều lần, sau đó người dùng bỏ dở, sẽ **bị trừ lượt** (theo Q3). Điều này khác với nguyên tắc cũ "chỉ trừ khi thành công". Khác biệt này được chấp nhận, vì lỗi rẻ (nhà cung cấp AI sập) gần như không tốn token, nên lượt vẫn được trả.

## 4. Phương án đã chọn

### 4.1 Đo token, kể cả khi lỗi

**AI API** (`src/AI`):
- Thêm một bộ đếm **theo từng HTTP request** (đăng ký `Scoped`), ví dụ `ILlmTokenUsageAccumulator` với `Add(int input, int output)` và `Total`.
- Mọi implementation của `ILlmClient` (`VertexAIGeminiClient`, `GeminiLlmClient`) và `IGrayZoneLlmClient` (`VertexGrayZoneLlmClient`) cộng token vào bộ đếm **ngay khi nhận được phản hồi của nhà cung cấp có usage metadata**. Việc này phải xảy ra **trước** khi parse JSON, validate schema hay chạy guardrail, để lần gọi về sau bị loại vẫn được tính. Nhánh lỗi có usage, như `FinishReason=MAX_TOKENS` trong `VertexAIGeminiClient` (dòng ~150), cũng phải cộng.
- Mỗi lần thử bên trong handler (vòng `for attempt` của `GenerateOutlineHandler` và `StoryContentGenerationExecutor`) đều cộng dồn vào cùng bộ đếm của request đó.
- Thêm middleware (hoặc mở rộng `AIExceptionHandlingMiddleware`) dùng `HttpResponse.OnStarting` để ghi 2 header vào **mọi** phản hồi của `/api/ai/*`, cả thành công lẫn lỗi:
  - `X-AI-Input-Tokens: <int>`
  - `X-AI-Output-Tokens: <int>`
- Không đổi body hay DTO của AI API.

**Core** (`src/Core`):
- Thêm `AiTokenUsageHandler : DelegatingHandler` trong `StoryPlatform.Infrastructure/AI`. Gắn handler này vào 2 HttpClient trong `Infrastructure/DependencyInjection.cs`: `IAIStoryGenerationClient` (dòng 115) và `IModelModerationProvider` (dòng 116).
  - Sau mỗi phản hồi, kể cả status lỗi, handler đọc 2 header trên. Header thiếu hoặc không parse được thì coi là 0.
  - Nếu tổng > 0 **và** đang có ngữ cảnh truyện (xem dưới) thì gọi `IStoryAiTokenRecorder.RecordAsync(...)`.
  - Handler không ném lỗi mới. Ghi token thất bại thì chỉ log cảnh báo, gồm mã cố định và các id, không log nội dung.
- **Ngữ cảnh truyện** dùng `AsyncLocal`, ví dụ `AiUsageContext.Begin(storyId, generationJobId)` trả về `IDisposable`. Mở ngữ cảnh ở mọi điểm vào worker xử lý job có `StoryId` và gọi 2 client trên:
  - `OutlineService.ProcessNextAsync`: bao `GenerateAndPersistAsync`.
  - `ContentGenerationService.ProcessNextAsync`: bao toàn bộ `switch` theo `job.Operation`.
  - Mọi worker hoặc processor khác của Luồng 2 gọi `IAIStoryGenerationClient` hay `IModelModerationProvider` theo một job có `StoryId`, ví dụ batch học liệu (`_learningBatches`). Codex dùng `grep` để liệt kê đủ và báo lại danh sách.
- `IStoryAiTokenRecorder` (Application) và implementation (Infrastructure) ghi một dòng `StoryAiTokenUsage` trong **scope DI riêng** (`IServiceScopeFactory`), commit ngay. Lý do: token vẫn được lưu khi transaction của job bị rollback.

**Giới hạn đã biết:** nếu Core tự huỷ HTTP request trước khi có phản hồi (hết ngân sách thời gian của job), header không về tới Core và token của lần gọi đó không được ghi. Chấp nhận giới hạn này: AI API vẫn log token, và các lần thử tự động của job đã có trần.

### 4.2 Dữ liệu

**Bảng mới `story_ai_token_usages`** (entity `StoryAiTokenUsage : BaseEntity`):

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `StoryId` | int, FK `stories` | bắt buộc |
| `GenerationJobId` | int?, FK `story_generation_jobs` | `SetNull` khi xoá |
| `CreditUsageId` | int?, FK `credit_usages` | Lượt đang giữ **tại thời điểm ghi**. Null nếu truyện không giữ lượt nào (lượt đã trừ, hoặc truyện legacy chưa giữ lượt). |
| `Endpoint` | string(100) | path AI API, ví dụ `api/ai/outline` |
| `HttpStatus` | int | |
| `InputTokens` | int | |
| `OutputTokens` | int | |
| `CreatedAt` | (BaseEntity) | |

Index: `(CreditUsageId)` và `(StoryId, CreatedAt)`.

`CreditUsageId` được tìm khi ghi: đó là dòng `CreditUsage` có `StoryId` đó, `Reason = StoryRequest`, `ConsumedAt == null`, `RefundedAt == null`, lấy `Id` lớn nhất.

**`CreditUsage`** thêm cột `TokenBudget int?`:
- Ghi khi giữ lượt, lấy từ `PlanSettings.AiTokenBudgetPerCredit` tại thời điểm đó (snapshot). Admin đổi cấu hình sau đó không ảnh hưởng lượt đang giữ.
- `null` nghĩa là lượt legacy hoặc lượt không thuộc Luồng 2. Mọi quy tắc mới **bỏ qua** lượt có `TokenBudget == null` và giữ hành vi cũ.

**`PlanSettings`** thêm 2 cột:
- `AiTokenBudgetPerCredit int`, mặc định **250000** (giá trị tạm, xem mục 10). Hợp lệ trong khoảng 10000–5000000.
- `AiCreditRefundMaxUsedPercent int`, mặc định **30**. Hợp lệ trong khoảng 0–100.

Thêm 2 trường này vào `PlanSettingsDto`, request cập nhật của Admin (`PlanSettingsDtos.cs`), `PlanSettingsService` (gán, validate, audit, map) và seed `Database/Seed/68_plan_settings.sql`.

**Token đã dùng của một lượt** = `SUM(InputTokens + OutputTokens)` của các dòng `StoryAiTokenUsage` có `CreditUsageId` bằng lượt đó. Lấy tổng thô, không nhân hệ số theo giá. Hai cột vẫn được lưu riêng để sau này có thể đổi cách tính.

### 4.3 Vòng đời lượt mới (chỉ áp cho lượt có `TokenBudget != null`)

| Sự kiện | Hành vi cũ | Hành vi mới |
|---|---|---|
| Giữ lượt (`HoldOneCreditAsync`, cho cả `HoldStoryCreditOnceAsync` lẫn `HoldStoryCreditForRetryAsync`) | Giữ | Giữ, ghi thêm `TokenBudget` |
| Job dàn ý ban đầu lỗi (`OutlineJobFailureFinalizer`) | Trả lượt | **Giữ lượt.** Riêng `ErrorCode == MODERATION_HARD_BLOCK` thì **chốt lượt** (mục 4.4). |
| Job nội dung, từ vựng, quiz hay tương tác nghe lỗi (`ContentGenerationJobFailureFinalizer`) | Trả lượt | **Giữ lượt** |
| Thử lại, sinh lại dàn ý, duyệt dàn ý, thử lại kiểm tra đầu vào (mọi chỗ gọi `HoldStoryCreditForRetryAsync`) | Đã giữ thì không giữ thêm | Đã giữ thì **kiểm tra ngân sách**: dùng ≥ ngân sách thì ném `409 AI_TOKEN_BUDGET_EXHAUSTED`. Đã trừ thì giữ nguyên hành vi cũ (`return false`). |
| Từ chối dàn ý (`OutlineService.RejectAsync`) | Trả lượt | **Chốt lượt** |
| Bỏ dở (`ReleaseStaleHoldsAsync`) | Trả lượt và thông báo | **Chốt lượt**. Chỉ gửi thông báo `StoryCreditReleased` khi lượt được trả. |
| Đưa truyện nháp chưa gửi vào thùng rác (`CreatorStoryTrashService`, dòng 139-149) | Trả lượt | **Chốt lượt** |
| AI sinh xong nội dung (`ConsumeStoryCreditAsync`) | Trừ | Không đổi |
| Kiểm tra đầu vào bị chặn hoặc hết lượt thử (`AIStoryInputService.SaveRequestUpdateAsync`) | Trả lượt | Không đổi. Bước này dùng luật, không gọi LLM, nên token = 0 và chốt lượt cũng cho kết quả trả lượt. |
| Moderator chặn ở vùng xám (`GrayZoneWorkflowService`) | Trả lượt | Không đổi |
| Truyện viết tay hoặc media (`ReleaseStoryCreditIfIdleAsync`, `CreatorManual*`) | Trả lượt | Không đổi |

Lượt có `TokenBudget == null` giữ **đúng** hành vi cũ ở mọi dòng trên.

### 4.4 Chốt lượt (`SettleStoryCreditAsync`)

Thêm hàm static `TokenQuotaService.SettleStoryCreditAsync(IUnitOfWork, int storyId, CancellationToken)`, có cùng yêu cầu transaction như `ReleaseStoryCreditAsync`. Hàm xét từng lượt đang giữ của truyện:
- `TokenBudget == null`: trả lượt (gọi đúng logic `ReleaseStoryCreditAsync` hiện tại).
- `used * 100 < TokenBudget * AiCreditRefundMaxUsedPercent`: trả lượt. So sánh bằng số nguyên `long` để tránh lỗi làm tròn.
- Ngược lại: **trừ** lượt (`ConsumedAt = now`).

Hàm trả kết quả cho biết đã trả hay đã trừ bao nhiêu lượt, để nơi gọi ghi audit và thông báo đúng.

`AiCreditRefundMaxUsedPercent` được đọc khi chốt, không snapshot. Tham số phần trăm (lấy từ `IPlanSettingsProvider`) được truyền vào hàm static. Nếu nơi gọi không có provider thì dùng `new PlanSettings()`, giống `StoryRegenerationLimits`.

### 4.5 Mua thêm ngân sách (dùng thêm 1 lượt)

Thêm 2 endpoint trong controller mới `StoryAiBudgetController`, `[Authorize]`, route `api/v1/stories/{storyId:int}/ai-budget`:

**`GET`**: trả `StoryAiBudgetDto`:
```json
{ "hasBudget": true, "budgetTokens": 250000, "usedTokens": 251200, "usedPercent": 100,
  "exhausted": true, "refundOnAbandon": false }
```
- `hasBudget = false` khi truyện không có lượt đang giữ có `TokenBudget`. Khi đó các trường còn lại = 0 hoặc false.
- `usedPercent` là số nguyên, chặn trên ở 100.
- `refundOnAbandon` cho biết nếu bỏ hoặc từ chối ngay bây giờ thì có được trả lượt không. Giao diện dùng trường này để cảnh báo người dùng trước khi họ từ chối dàn ý.

**`POST .../top-up`**, không có body:
1. Khoá theo tài khoản trả lượt (`PayerOfAsync` rồi `AcquireTransactionLockAsync`) và theo truyện, giống `HoldStoryCreditForRetryAsync`. *(Cập nhật 2026-12-27: khoá truyện trước, tài khoản sau. Xem `2026-12-27-credit-refund-stale-lot-and-lock-order-design.md`.)*
2. Không có lượt đang giữ có ngân sách: `409 AI_TOKEN_BUDGET_NOT_APPLICABLE`.
3. Ngân sách **chưa** hết: trả `200` kèm trạng thái hiện tại, không làm gì. Nhờ vậy gọi lại nhiều lần vẫn an toàn.
4. Ngân sách đã hết: trong **một transaction**, đặt `ConsumedAt = now` cho lượt cũ, rồi giữ lượt mới qua đúng đường chọn lô của `HoldStoryCreditForRetryAsync` (Creator dùng hạn mức tháng rồi Gói Creator; phụ huynh dùng lượt sự kiện qua `StoryGenerationEventAsync` với `fallbackWhenEventClosed: true`). Hết lượt thì trả `409` với message hết lượt hiện có, rollback toàn bộ, lượt cũ vẫn đang giữ.
5. Trả `200` với `StoryAiBudgetDto` mới.
6. Ghi audit `StoryAiBudgetToppedUp` gồm `storyId`, id lượt cũ, id lượt mới, `usedTokens`.

Quyền truy cập dùng chung cách kiểm quyền của luồng dàn ý: phụ huynh sở hữu hồ sơ trẻ của truyện, hoặc Creator tác giả (`GenerationStoryAccess`). Token của tài khoản trẻ bị từ chối. Truyện của Creator phải qua `CreatorPublicationGuard.EnsureActiveAndUnlocked`.

### 4.6 Chặn thử lại khi dàn ý bị hard block

Trong `OutlineService.RetryInitialAsync` và `RegenerateOutlineAsync`: nếu **job dàn ý gần nhất** của truyện (`GenerateOutline` hoặc `RegenerateOutline`, sắp theo `Id` giảm dần) có `Status == Failed` và `ErrorCode == "MODERATION_HARD_BLOCK"`, thì ném `409 OUTLINE_INPUT_CHANGE_REQUIRED` với message tiếng Việt, ví dụ: "Nội dung dàn ý bị chặn vì không phù hợp với trẻ. Hãy sửa yêu cầu (chủ đề, nhân vật, bối cảnh) và tạo yêu cầu mới."
- Với dàn ý ban đầu: truyện nháp đã có generation job nên không gửi lại yêu cầu trên chính truyện đó được (`OUTPUT_MODE_LOCKED` trong `AIStoryInputService`). Người dùng phải **tạo yêu cầu mới** (truyện mới). Lượt của truyện cũ đã được chốt ngay lúc job bị hard block (mục 4.3).
- Với sinh lại dàn ý: dàn ý hiện tại vẫn còn. Người dùng vẫn duyệt hoặc từ chối được. Chỉ việc sinh lại bị chặn.

## 5. Quy tắc nghiệp vụ, tóm tắt để kiểm

1. Token chỉ tính vào lượt **đang giữ** của truyện. Lượt đã trừ thì không có ngân sách.
2. Hết ngân sách nghĩa là `used >= TokenBudget`. Job đang chạy dở **không** bị cắt giữa chừng. Chỉ chặn ở thời điểm bắt đầu một thao tác mới do người dùng bấm. Các lần thử tự động (AI API thử 3 lần, xếp lại job khi timeout) vẫn chạy như cũ và có thể vượt ngân sách một chút.
3. Thông báo lỗi của job thất bại (`FallbackMessage`) giữ nguyên. Ngân sách được báo qua `409` lúc người dùng bấm thử lại, và qua `GET ai-budget`.
4. Lượt bị trừ do mua thêm ngân sách tính là một lượt đã dùng trong thống kê, giống mọi lượt có `ConsumedAt`.
5. Không có nhánh nào ở đây làm nội dung đi tiếp mà bỏ qua guardrail, kiểm duyệt hay bước người duyệt.

## 6. File cần sửa

**AI API**
- CREATE `src/AI/StoryPlatform.AI.Application/Abstractions/LLM/ILlmTokenUsageAccumulator.cs` (interface và implementation đơn giản; Codex chọn vị trí implementation theo kiến trúc hiện có)
- MODIFY `src/AI/StoryPlatform.AI.Infrastructure/LLM/VertexAI/VertexAIGeminiClient.cs`
- MODIFY `src/AI/StoryPlatform.AI.Infrastructure/LLM/Gemini/GeminiLlmClient.cs`
- MODIFY `src/AI/StoryPlatform.AI.Infrastructure/LLM/VertexAI/VertexGrayZoneLlmClient.cs`
- MODIFY `src/AI/StoryPlatform.AI.Infrastructure/DependencyInjection.cs`
- MODIFY `src/AI/StoryPlatform.AI.Api/Middleware/AIExceptionHandlingMiddleware.cs`, hoặc CREATE một middleware riêng và đăng ký trong `Program.cs`

**Core**
- CREATE `src/Core/StoryPlatform.Domain/Entities/StoryAiTokenUsage.cs`
- MODIFY `src/Core/StoryPlatform.Domain/Entities/CreditUsage.cs` (`TokenBudget`)
- MODIFY `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` (2 cột)
- CREATE `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/StoryAiTokenUsageConfiguration.cs`, MODIFY `ApplicationDbContext` (DbSet)
- CREATE migration `AddStoryAiTokenBudget` (kèm `.Designer.cs` và snapshot, tạo bằng `dotnet ef migrations add`)
- CREATE `src/Core/StoryPlatform.Application/Abstractions/AI/AiUsageContext.cs` và `IStoryAiTokenRecorder.cs`
- CREATE `src/Core/StoryPlatform.Infrastructure/AI/AiTokenUsageHandler.cs` và `StoryAiTokenRecorder.cs`
- MODIFY `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`
- MODIFY `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs` (+ `ITokenQuotaService.cs`): snapshot ngân sách, kiểm tra ngân sách, `SettleStoryCreditAsync`, tính token đã dùng, top-up, `GetStoryAiBudgetAsync`, `ReleaseStaleHoldsAsync` chuyển sang chốt lượt
- CREATE DTO `StoryAiBudgetDto` trong `Features/TokenQuota/DTOs/`
- CREATE `src/Core/StoryPlatform.Api/Controllers/StoryAiBudgetController.cs`
- MODIFY `src/Core/StoryPlatform.Application/Features/Outline/Services/OutlineService.cs` (ngữ cảnh token, chặn hard block, chốt lượt khi từ chối)
- MODIFY `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.cs` (ngữ cảnh token), cùng các processor Luồng 2 khác mà Codex tìm thấy theo mục 4.1
- MODIFY `src/Core/StoryPlatform.Infrastructure/BackgroundServices/OutlineJobFailureFinalizer.cs`
- MODIFY `src/Core/StoryPlatform.Infrastructure/BackgroundServices/ContentGenerationJobFailureFinalizer.cs`
- MODIFY `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs`
- MODIFY `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`, `Services/PlanSettingsService.cs`
- MODIFY `Database/Seed/68_plan_settings.sql`

**Test**: xem mục 8.

## 7. Trường hợp biên

- **Lượt legacy** (`TokenBudget == null`, giữ trước khi triển khai): mọi hành vi cũ giữ nguyên, kể cả việc job lỗi thì trả lượt. Token vẫn được ghi (gắn `CreditUsageId` của lượt đó), nhưng không dùng để chặn.
- **Truyện legacy đã được trả lượt** rồi người dùng bấm thử lại: `HoldStoryCreditForRetryAsync` giữ lượt mới như cũ. Lượt mới này có `TokenBudget`, nên từ đây truyện theo quy tắc mới.
- **Ghi token khi không có ngữ cảnh truyện** (lần gọi ngoài worker Luồng 2): không ghi gì.
- **Ghi token khi truyện không giữ lượt** (lượt đã trừ): ghi với `CreditUsageId = null`.
- **Hai lần bấm top-up cùng lúc**: khoá theo tài khoản và truyện. Lần sau thấy ngân sách mới chưa hết nên trả `200` không làm gì, không trừ 2 lượt.
- **Top-up khi hết lượt**: `409`, lượt cũ vẫn đang giữ, ngân sách vẫn hết.
- **Admin giảm `AiTokenBudgetPerCredit`**: không ảnh hưởng lượt đang giữ (đã snapshot).
- **Admin đổi `AiCreditRefundMaxUsedPercent`**: áp ngay cho lần chốt lượt kế tiếp.
- **`AiCreditRefundMaxUsedPercent = 0`**: không bao giờ trả lượt có ngân sách (vì `used*100 < 0` luôn sai). **`= 100`**: trả mọi lượt chưa hết ngân sách.
- **Từ chối dàn ý ngay sau lần sinh đầu tiên**: token dùng thường thấp, nên được trả lượt.
- **Job lỗi, người dùng không làm gì**: lượt giữ nguyên tới khi `ReleaseStaleHoldsAsync` chốt lượt sau `StaleCreditHoldDays`.
- **Job đang chạy khi người dùng top-up**: chỉ cho top-up khi không có job dàn ý hoặc nội dung ở trạng thái `Pending` hay `Processing`. Ngược lại trả `409 AI_GENERATION_IN_PROGRESS`. Điều này tránh trường hợp token của job đang chạy rơi sang lượt mới.
- **Phản hồi AI API thiếu header** (AI API cũ hoặc proxy cắt header): coi là 0 token. Hệ thống vẫn chạy, chỉ là không chặn được.
- **Hard block ở sinh lại dàn ý**: không chốt lượt (dàn ý cũ vẫn dùng được), chỉ chặn sinh lại.

## 8. Test cần viết

Đặt theo cấu trúc test hiện có. Test mới phải fail trước khi sửa code.

**`tests/StoryPlatform.AI.UnitTests`**
- Bộ đếm cộng token của nhiều lần thử trong một request. Lần thử bị parse lỗi vẫn được cộng.
- Middleware ghi `X-AI-Input-Tokens` và `X-AI-Output-Tokens` vào cả phản hồi 200 và phản hồi lỗi (mở rộng `AIExceptionHandlingMiddlewareTests`).
- `VertexAIGeminiClient` cộng token ở nhánh `MAX_TOKENS` (mở rộng `VertexAIGeminiFailureTests`).

**`tests/StoryPlatform.IntegrationTests`**
- `AiTokenUsageHandler`: có ngữ cảnh và header thì ghi 1 dòng đúng `StoryId`, `GenerationJobId`, `CreditUsageId`, token. Phản hồi 500 có header thì vẫn ghi. Không có ngữ cảnh thì không ghi. Header hỏng thì không ném lỗi.
- API `GET/POST ai-budget`: đúng quyền (phụ huynh chủ, Creator tác giả). Sai chủ trả 403 hoặc 404 theo convention hiện có. Không có token trả 401. Token trẻ bị từ chối.
- `PlanBenefitsApiTests`: Admin cập nhật và đọc được 2 trường mới. Giá trị ngoài khoảng trả 400.

**`tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceTests.cs`**
- Giữ lượt thì ghi `TokenBudget` từ `PlanSettings`.
- `HoldStoryCreditForRetryAsync`: lượt giữ có ngân sách, `used < budget` thì `false`. `used >= budget` thì `409 AI_TOKEN_BUDGET_EXHAUSTED`. Lượt `TokenBudget == null` thì không kiểm tra.
- `SettleStoryCreditAsync`: dưới ngưỡng thì trả lượt (lô được cộng lại). Bằng ngưỡng hoặc hơn thì trừ (`ConsumedAt` có giá trị, lô không cộng lại). Legacy thì trả lượt. Biên 0% và 100%.
- `ReleaseStaleHoldsAsync`: lượt dùng ít thì trả và gửi thông báo. Lượt dùng nhiều thì trừ, không gửi thông báo `StoryCreditReleased`, có audit.
- Top-up: ngân sách hết thì lượt cũ bị trừ, lượt mới được giữ với ngân sách mới. Chưa hết thì không làm gì. Hết lượt thì `409` và rollback. Có job đang chạy thì `409 AI_GENERATION_IN_PROGRESS`. Hai lượt trong cùng truyện thì token mới gắn vào lượt mới.

**Outline và Content** (`OutlineServiceTests`, `Features/Outline/*`, cùng test của finalizer)
- Job dàn ý ban đầu lỗi kỹ thuật, lượt có ngân sách: lượt **vẫn giữ**.
- Job dàn ý ban đầu lỗi `MODERATION_HARD_BLOCK`: lượt được chốt. Sau đó `RetryInitialAsync` trả `409 OUTLINE_INPUT_CHANGE_REQUIRED`.
- `RegenerateOutlineAsync` sau một lần sinh lại bị hard block trả `409 OUTLINE_INPUT_CHANGE_REQUIRED`.
- `OUTLINE_GRAY_ZONE_UNRESOLVED` vẫn cho thử lại.
- `RejectAsync`: dưới ngưỡng thì trả lượt, từ ngưỡng trở lên thì trừ lượt.
- Job nội dung lỗi, lượt có ngân sách: lượt vẫn giữ. Lượt legacy: vẫn trả như cũ.
- `CreatorStoryTrashService`: nháp chưa gửi, dùng nhiều token thì trừ lượt, dùng ít thì trả.

**Test cũ sẽ đổi kỳ vọng vì thiết kế mới.** Đây là thay đổi có chủ đích, đã được duyệt trong spec này:
- Test khẳng định "job dàn ý hoặc nội dung lỗi thì trả lượt", **khi lượt được giữ bằng code mới** (tức là có `TokenBudget`). Kỳ vọng mới là lượt vẫn giữ.
- Test khẳng định "từ chối dàn ý, bỏ dở hoặc xoá nháp thì luôn trả lượt" **khi token đã dùng ≥ ngưỡng**.

Ngoài 2 nhóm trên, Codex **không** được sửa kỳ vọng của test cũ nào. Nếu test khác hỏng thì dừng và báo. Với mỗi test thuộc 2 nhóm trên, Codex liệt kê tên test và lý do trong báo cáo.

**Lệnh chạy**
```
dotnet build
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.AI.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
```

## 9. Việc cho Frontend và Mobile (spec riêng, không làm trong task này)

- Khi các nút Thử lại, Sinh lại hoặc Duyệt dàn ý nhận `409 AI_TOKEN_BUDGET_EXHAUSTED`: hiện hộp thoại "Truyện này đã dùng hết lượt thử. Dùng thêm 1 lượt để tiếp tục?". Nút xác nhận gọi `POST ai-budget/top-up`, sau đó gọi lại thao tác vừa bấm.
- Khi nhận `409 OUTLINE_INPUT_CHANGE_REQUIRED`: dẫn người dùng tới form tạo yêu cầu mới, điền sẵn đầu vào cũ để họ sửa.
- Trước khi từ chối dàn ý: gọi `GET ai-budget`. Nếu `refundOnAbandon = false` thì cảnh báo "Từ chối bây giờ sẽ không được trả lượt".
- Admin: thêm 2 ô cấu hình mới vào màn cấu hình gói.

## 10. Cỡ ngân sách mặc định

Giá trị 250000 token là **tạm**, ước lượng khoảng 3 lần chi phí của một truyện trung bình. Trước khi đưa lên prod, chạy truy vấn sau trên dữ liệu thật để lấy trung vị và p90 token của các job hoàn thành, rồi đặt lại giá trị mặc định trong seed hoặc migration:

```sql
SELECT "Operation",
       percentile_cont(0.5) WITHIN GROUP (ORDER BY (("GenerationMetadataJson"::jsonb->>'inputTokens')::int
                                                   + ("GenerationMetadataJson"::jsonb->>'outputTokens')::int)) AS p50,
       percentile_cont(0.9) WITHIN GROUP (ORDER BY (("GenerationMetadataJson"::jsonb->>'inputTokens')::int
                                                   + ("GenerationMetadataJson"::jsonb->>'outputTokens')::int)) AS p90
FROM story_generation_jobs
WHERE "Status" = 'Completed' AND "GenerationMetadataJson" IS NOT NULL
GROUP BY "Operation";
```

Tên khoá JSON và cách lưu enum `Status`/`Operation` cần đối chiếu với dữ liệu thật trước khi chạy (có thể là chữ hoa đầu hoặc số). Lưu ý: metadata hiện chỉ có token của lần thử thành công, nên kết quả truy vấn này thấp hơn chi phí thật. Sau khi triển khai, dùng bảng `story_ai_token_usages` để đo lại chính xác.

## 11. Ràng buộc và việc để sau

- Theo `CLAUDE.md`: Codex viết code, Claude review. Không commit, không push.
- Ràng buộc an toàn trẻ em giữ nguyên (mục 2, phản mục tiêu).
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.
- **Việc để sau:**
  - Trần token lỗi theo tài khoản mỗi ngày, và circuit breaker khi nhà cung cấp AI lỗi diện rộng (L5).
  - Ngân sách cho các lần sinh lại sau khi đã trừ lượt.
  - Ghi token cho request bị Core huỷ giữa chừng.
  - Thông báo riêng cho trường hợp bỏ dở bị trừ lượt.

## 12. Tài liệu cần cập nhật

- `docs/` mô tả Luồng 2, mục 2d (giữ, trừ, trả lượt): thêm ngân sách token và quy tắc chốt lượt. Claude cập nhật sau khi code được duyệt.
- Hướng dẫn test API (`docs/api/`, theo template ở mục 13 của `CLAUDE.md`) cho `GET/POST ai-budget` và 2 mã `409` mới: làm sau khi code xong.
